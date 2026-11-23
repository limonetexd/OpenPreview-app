import CoreGraphics
import CoreText
import ImageIO
import PDFKit
import UniformTypeIdentifiers
import XCTest
@testable import PreviewCore

/// Solid-colour test image with optional coloured blocks (image coordinates, origin bottom-left).
func makeImage(_ w: Int, _ h: Int, fill: RGBAColor, blocks: [(CGRect, RGBAColor)] = []) -> CGImage {
    let ctx = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0,
                        space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    ctx.setFillColor(fill.cgColor); ctx.fill(CGRect(x: 0, y: 0, width: w, height: h))
    for (r, c) in blocks { ctx.setFillColor(c.cgColor); ctx.fill(r) }
    return ctx.makeImage()!
}

func pixel(_ img: CGImage, _ x: Int, _ y: Int) -> [UInt8] {
    let b = RGBABuffer(image: img)!
    let i = ((img.height - 1 - y) * img.width + x) * 4
    return Array(b.pixels[i..<i + 4])
}

final class InstantAlphaTests: XCTestCase {
    func testPerChannelToleranceMatchesPreview() {
        // Seed colour 100; neighbour block differs by 20 in red only.
        let img = makeImage(20, 20, fill: RGBAColor(100 / 255, 100 / 255, 100 / 255),
                            blocks: [(CGRect(x: 10, y: 0, width: 10, height: 20), RGBAColor(120 / 255, 100 / 255, 100 / 255))])
        let tight = InstantAlpha.mask(in: img, seed: CGPoint(x: 2, y: 2), tolerance: 19.0 / 255 + 0.0001)!
        XCTAssertEqual(tight.count, 200, "t = 19 must exclude a 20-level red difference")
        let loose = InstantAlpha.mask(in: img, seed: CGPoint(x: 2, y: 2), tolerance: 20.0 / 255 + 0.0001)!
        XCTAssertEqual(loose.count, 400)
    }

    func testFourConnectedOnly() {
        // Two same-colour squares touching only at a corner must not join.
        let img = makeImage(10, 10, fill: .white, blocks: [
            (CGRect(x: 0, y: 0, width: 5, height: 5), .black), (CGRect(x: 5, y: 5, width: 5, height: 5), .black),
        ])
        let m = InstantAlpha.mask(in: img, seed: CGPoint(x: 1, y: 1), tolerance: 0)!
        XCTAssertEqual(m.count, 25)
        XCTAssertEqual(m.bounds, CGRect(x: 0, y: 0, width: 5, height: 5))
    }

    func testDragDistanceMapping() {
        XCTAssertEqual(InstantAlpha.tolerance(forDragDistance: 75), 0.5, accuracy: 1e-9)
        XCTAssertEqual(InstantAlpha.tolerance(forDragDistance: 400), 1)
    }

    func testClearWithMaskMakesTransparent() {
        let img = makeImage(10, 10, fill: .white, blocks: [(CGRect(x: 0, y: 0, width: 5, height: 10), .black)])
        let m = InstantAlpha.mask(in: img, seed: CGPoint(x: 8, y: 5), tolerance: 0)!
        let out = ImageOps.clear(img, selection: .mask(m), inverted: false)!
        XCTAssertEqual(pixel(out, 8, 5)[3], 0)
        XCTAssertEqual(pixel(out, 2, 5)[3], 255)
    }
}

final class AdjustColorTests: XCTestCase {
    func testRangeTransformerMatchesObservedConstants() {
        let c = RangeTransformer.contrast
        XCTAssertEqual(c.toModel(0), 1, accuracy: 1e-9)
        XCTAssertEqual(c.toModel(1), 4, accuracy: 1e-9)
        XCTAssertEqual(c.toModel(-1), 0.3, accuracy: 1e-9)
        XCTAssertEqual(c.toUI(c.toModel(0.37)), 0.37, accuracy: 1e-9)
        XCTAssertEqual(c.exponent, 3.4, accuracy: 1e-12)
        XCTAssertEqual(RangeTransformer.gamma.toModel(0.5), 1, accuracy: 1e-9)
    }

    func testWhiteBalanceNeutralIsIdentity() {
        let m = WhiteBalance.matrix(temperature: 5000, tint: 0)
        let id: [CGFloat] = [1, 0, 0, 0, 1, 0, 0, 0, 1]
        for (a, b) in zip(m, id) { XCTAssertEqual(a, b, accuracy: 1e-9) }
    }

    func testHigherTemperatureWarms() {
        let m = WhiteBalance.matrix(temperature: 6500, tint: 0)
        // Grey (1,1,1) should gain red and lose blue.
        let r = m[0] + m[1] + m[2], b = m[6] + m[7] + m[8]
        XCTAssertGreaterThan(r, 1)
        XCTAssertLessThan(b, 1)
    }

    func testPositiveTintIsMagenta() {
        let m = WhiteBalance.matrix(temperature: 5000, tint: 100)
        let g = m[3] + m[4] + m[5]
        XCTAssertLessThan(g, 1)
    }

    func testLocusMatchesDaylightFormula() {
        let p = WhiteBalance.locusXY(temperature: 5000)
        XCTAssertEqual(p.x, 0.3456, accuracy: 0.001)
        XCTAssertEqual(p.y, 0.3585, accuracy: 0.001)
    }

    func testAutoLevelsFindsRange() {
        let img = makeImage(64, 64, fill: RGBAColor(0.2, 0.2, 0.2), blocks: [(CGRect(x: 0, y: 0, width: 32, height: 64), RGBAColor(0.8, 0.8, 0.8))])
        let (lo, hi) = ColorAdjustments.autoLevels(for: img)
        XCTAssertEqual(lo, 0.2, accuracy: 0.01)
        XCTAssertEqual(hi, 0.8, accuracy: 0.01)
    }

    func testExposureBrightens() {
        var a = ColorAdjustments(); a.exposure = 1
        let img = makeImage(8, 8, fill: RGBAColor(0.25, 0.25, 0.25))
        XCTAssertGreaterThan(pixel(a.apply(to: img), 4, 4)[0], pixel(img, 4, 4)[0])
    }
}

final class GeometryTests: XCTestCase {
    func testRotateMovesMarkupWithPixels() {
        // Red pixel at top-left; after clockwise rotation it must be at top-right.
        let img = makeImage(4, 2, fill: .white, blocks: [(CGRect(x: 0, y: 1, width: 1, height: 1), .red)])
        var f = ImageFrame(base: img)
        f.markup = [MarkupShape(kind: .rectangle, bounds: CGRect(x: 0, y: 1, width: 1, height: 1))]
        f.rotate(clockwise: true)
        XCTAssertEqual(f.pixelSize, CGSize(width: 2, height: 4))
        XCTAssertGreaterThan(pixel(f.base, 1, 3)[0], 200)
        XCTAssertLessThan(pixel(f.base, 1, 3)[1], 120)
        XCTAssertEqual(f.markup[0].bounds, CGRect(x: 1, y: 3, width: 1, height: 1))
    }

    func testFlipAndCrop() {
        let img = makeImage(10, 10, fill: .white, blocks: [(CGRect(x: 0, y: 0, width: 2, height: 2), .black)])
        var f = ImageFrame(base: img)
        f.flip(horizontal: true)
        XCTAssertEqual(pixel(f.base, 9, 0)[0], 0)
        f.crop(to: .rectangle(CGRect(x: 5, y: 0, width: 5, height: 5)))
        XCTAssertEqual(f.pixelSize, CGSize(width: 5, height: 5))
        XCTAssertEqual(pixel(f.base, 4, 0)[0], 0)
    }

    func testOrientationSixRotatesClockwise() {
        let img = makeImage(4, 2, fill: .white, blocks: [(CGRect(x: 0, y: 1, width: 1, height: 1), .black)])
        let up = ImageOps.applyingOrientation(img, 6)
        XCTAssertEqual(up.width, 2); XCTAssertEqual(up.height, 4)
        XCTAssertEqual(pixel(up, 1, 3)[0], 0)
    }

    func testZoomSteps() {
        XCTAssertEqual(ZoomSteps.zoomIn(from: 1), 1.5)
        XCTAssertEqual(ZoomSteps.zoomIn(from: 0.998), 1.5)
        XCTAssertEqual(ZoomSteps.zoomOut(from: 1), 0.75)
        XCTAssertEqual(ZoomSteps.zoomIn(from: 0.33), 0.4)
        XCTAssertEqual(ZoomSteps.zoomIn(from: 20), 20)
    }
}

final class CodecAndPDFTests: XCTestCase {
    func testPNGRoundTripKeepsAlphaAndJPEGFlattens() throws {
        let img = ImageOps.clear(makeImage(8, 8, fill: .red), region: CGRect(x: 0, y: 0, width: 4, height: 8), elliptical: false, inverted: false)!
        let frame = DecodedFrame(image: img, properties: [:])
        let png = try ImageCodec.encode([frame], as: .png)
        let back = try ImageCodec.decode(png)
        XCTAssertEqual(pixel(back.frames[0].image, 1, 1)[3], 0)
        let jpg = try ImageCodec.encode([frame], as: .jpeg, quality: 0.9)
        let j = try ImageCodec.decode(jpg)
        XCTAssertGreaterThan(pixel(j.frames[0].image, 1, 1)[1], 240, "transparent areas become white in JPEG")
    }

    func testMarkupFlattenDrawsPixels() {
        var f = ImageFrame(base: makeImage(40, 40, fill: .white))
        var s = MarkupShape(kind: .rectangle, bounds: CGRect(x: 5, y: 5, width: 30, height: 30))
        s.fillColor = .black
        f.markup = [s]
        XCTAssertLessThan(pixel(f.rendered(), 20, 20)[0], 10)
    }

    func testImagesToPDFUsesDPI() {
        let data = PDFTools.pdfData(from: [(makeImage(144, 72, fill: .red), 144)])!
        let doc = PDFDocument(data: data)!
        XCTAssertEqual(doc.page(at: 0)!.bounds(for: .mediaBox).size, CGSize(width: 72, height: 36))
    }

    func testRedactionRemovesOnlyCoveredText() throws {
        // Page with two text lines, the first one covered by a /Redact annotation.
        let data = NSMutableData()
        var box = CGRect(x: 0, y: 0, width: 612, height: 792)
        let ctx = CGContext(consumer: CGDataConsumer(data: data as CFMutableData)!, mediaBox: &box, nil)!
        ctx.beginPDFPage(nil)
        let font = CTFontCreateWithName("Helvetica" as CFString, 24, nil)
        for (text, y) in [("SECRETWORD", 700.0), ("PUBLICWORD", 600.0)] {
            let line = CTLineCreateWithAttributedString(NSAttributedString(string: text, attributes: [.init(kCTFontAttributeName as String): font]))
            ctx.textPosition = CGPoint(x: 72, y: y)
            CTLineDraw(line, ctx)
        }
        ctx.endPDFPage(); ctx.closePDF()
        let doc = PDFDocument(data: data as Data)!
        doc.page(at: 0)!.addAnnotation(PDFTools.makeRedaction(bounds: CGRect(x: 60, y: 690, width: 400, height: 40)))
        let saved = PDFDocument(data: doc.dataRepresentation()!)!
        let text = saved.page(at: 0)!.string ?? ""
        XCTAssertFalse(text.contains("SECRET"))
        XCTAssertTrue(text.contains("PUBLICWORD"), "text outside the redaction stays real text")
        XCTAssertEqual(PDFTools.adoptRedactions(in: saved), 1)
        XCTAssertTrue(saved.page(at: 0)!.annotations.contains { $0 is RedactionAnnotation })
    }
}

final class FixtureTests: XCTestCase {
    func testOrientedJPEGHasOpaqueEdges() throws {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent("Fixtures/photo.jpg")
        let d = try ImageCodec.decode(Data(contentsOf: url))
        let img = d.frames[0].image
        XCTAssertEqual(img.width, 800); XCTAssertEqual(img.height, 1200)
        for (x, y) in [(0, 0), (799, 0), (0, 1199), (799, 1199), (400, 1199), (799, 600)] {
            XCTAssertEqual(pixel(img, x, y)[3], 255, "alpha at \(x),\(y)")
        }
        // The white block drawn at stored (20...140, 700...780) must land near the top-right after orientation 6.
        XCTAssertGreaterThan(pixel(img, 760, 1150)[2], 240)
    }
}
