import CoreGraphics
import ImageIO
import UniformTypeIdentifiers
import XCTest
@testable import PreviewCore

final class ImageCanvasTests: XCTestCase {
    private func rectMask(_ r: CGRect, _ w: Int = 20, _ h: Int = 20) -> SelectionMask {
        .rectangle(r, width: w, height: h, elliptical: false)
    }

    func testMaskShiftMovesBoundsAndClips() {
        let m = rectMask(CGRect(x: 2, y: 3, width: 4, height: 5))
        XCTAssertEqual(m.shifted(dx: 3, dy: -1).bounds, CGRect(x: 5, y: 2, width: 4, height: 5))
        XCTAssertEqual(m.shifted(dx: 100, dy: 0).count, 0)
        XCTAssertEqual(m.shifted(dx: 0, dy: 0), m)
    }

    func testOutlineFollowsMaskEdgeNotBoundingBox() {
        // L-shaped region: the outline must include the inner corner, which a bounding box would not.
        var m = rectMask(CGRect(x: 2, y: 2, width: 6, height: 2))
        let top = rectMask(CGRect(x: 2, y: 4, width: 2, height: 4))
        for i in m.bits.indices where top.bits[i] != 0 { m.bits[i] = 255 }
        let path = m.outlinePath()
        XCTAssertEqual(path.boundingBoxOfPath, CGRect(x: 2, y: 2, width: 6, height: 6))
        XCTAssertTrue(path.boundingBoxOfPath.contains(CGPoint(x: 4, y: 4)))
        var corner = false
        path.applyWithBlock { e in
            if e.pointee.points[0] == CGPoint(x: 4, y: 4) { corner = true }
        }
        XCTAssertTrue(corner, "inner corner (4,4) lies on the outline")
    }

    func testPastedImageShapeRendersIntoFlattenedImage() throws {
        let base = makeImage(20, 20, fill: RGBAColor(1, 1, 1))
        let pic = makeImage(4, 4, fill: RGBAColor(0, 0, 1))
        let data = NSMutableData()
        let dest = CGImageDestinationCreateWithData(data, UTType.png.identifier as CFString, 1, nil)!
        CGImageDestinationAddImage(dest, pic, nil); CGImageDestinationFinalize(dest)
        var shape = MarkupShape(kind: .rectangle, bounds: CGRect(x: 5, y: 5, width: 8, height: 8))
        shape.imageData = data as Data
        shape.lineWidth = 0
        let out = MarkupRenderer.flatten([shape], onto: base)
        XCTAssertEqual(pixel(out, 8, 8), [0, 0, 255, 255])
        XCTAssertEqual(pixel(out, 1, 1), [255, 255, 255, 255])
    }

    func testClearWithMovedMaskOnlyAffectsNewArea() {
        let img = makeImage(20, 20, fill: RGBAColor(1, 0, 0))
        let sel = ImageSelection.mask(rectMask(CGRect(x: 0, y: 0, width: 5, height: 5)).shifted(dx: 10, dy: 10))
        let cleared = ImageOps.clear(img, selection: sel, inverted: false)!
        XCTAssertEqual(pixel(cleared, 12, 12)[3], 0)
        XCTAssertEqual(pixel(cleared, 2, 2)[3], 255)
    }
}

final class LassoWhitePointTests: XCTestCase {
    func testLassoRasterisesClosedPolygon() {
        let m = Lasso.mask(points: [CGPoint(x: 2, y: 2), CGPoint(x: 12, y: 2), CGPoint(x: 12, y: 12), CGPoint(x: 2, y: 12)], width: 20, height: 20)
        XCTAssertEqual(m.bounds, CGRect(x: 2, y: 2, width: 10, height: 10))
        XCTAssertEqual(m.count, 100)
        XCTAssertTrue(Lasso.mask(points: [CGPoint(x: 1, y: 1), CGPoint(x: 5, y: 5)], width: 10, height: 10).isEmpty)
    }

    func testSmartLassoExtractsObjectAlongStroke() {
        // 60x60 image: red square 20...40 on blue. Stroke is a loop drawn along the square's edge, off by up to 2 px.
        let w = 60, h = 60
        var px = [UInt8](repeating: 255, count: w * h * 4)
        for row in 0..<h { for x in 0..<w {
            let y = h - 1 - row
            let inside = x >= 20 && x < 40 && y >= 20 && y < 40
            let o = (row * w + x) * 4
            (px[o], px[o + 1], px[o + 2]) = inside ? (230, 20, 20) : (20, 20, 230)
        } }
        let buf = RGBABuffer(width: w, height: h, pixels: px)
        let loop = [CGPoint(x: 19, y: 19), CGPoint(x: 41, y: 19), CGPoint(x: 41, y: 41), CGPoint(x: 19, y: 41)]
        let m = SmartLasso.mask(in: buf, stroke: loop, penSize: 8)
        XCTAssertEqual(m.bounds, CGRect(x: 20, y: 20, width: 20, height: 20))
        XCTAssertEqual(m.count, 400)
    }

    func testWhitePointSolveNeutralisesSample() {
        for (t0, n0) in [(4200.0, 30.0), (6000.0, -60.0), (5000.0, 0.0)] {
            // A pixel that the (t0, n0) balance maps to grey.
            let m = WhiteBalance.matrix(temperature: t0, tint: n0).map(Double.init)
            let inv = WhiteBalance.inv(m)
            let c = WhiteBalance.apply(inv, [0.4, 0.4, 0.4])
            let (t, n) = WhiteBalance.solve(linearRGB: (c[0], c[1], c[2]))
            XCTAssertEqual(t, t0, accuracy: 30)
            XCTAssertEqual(n, n0, accuracy: 8)
        }
        let (t, n) = WhiteBalance.solve(linearRGB: (0.5, 0.5, 0.5))
        XCTAssertEqual(t, 5000, accuracy: 30); XCTAssertEqual(n, 0, accuracy: 8)
    }
}
