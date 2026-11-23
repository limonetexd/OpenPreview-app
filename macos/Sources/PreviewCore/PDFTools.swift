import CoreGraphics
import Foundation
import PDFKit

/// PDF page operations shared by the app and tests.
public enum PDFTools {
    /// Legacy marker for redaction squares created before real /Redact annotations were used.
    public static let redactionKey = PDFAnnotationKey(rawValue: "/OPRedact")
    public static let redactSubtype = PDFAnnotationSubtype(rawValue: "Redact")

    /// Same test as -[PDFAnnotation isRedaction] (observed in PDFKit): a /Subtype /Redact annotation.
    public static func isRedaction(_ a: PDFAnnotation) -> Bool {
        a.type == "Redact" || a.value(forAnnotationKey: redactionKey) != nil
    }

    /// A redaction mark. PDFKit's -[PDFDocument writeToConsumer:withOptions:] (observed) builds each page's
    /// redaction path from these (-[PDFPage createRedactionPath]) and calls CGPDFContextSetRedactionPath while
    /// re-encoding the page, so every save removes the covered text, vectors and images and keeps the rest.
    public static func makeRedaction(bounds: CGRect) -> PDFAnnotation {
        let a = RedactionAnnotation(bounds: bounds, forType: redactSubtype, withProperties: nil)
        a.color = .black
        a.interiorColor = .black
        a.userName = nil   // PDFKit defaults this to the account's full name
        return a
    }

    /// Replaces plain /Redact annotations (from a loaded file) and legacy marker squares with
    /// RedactionAnnotation so they draw as solid black marks. Returns the number of redactions on all pages.
    @discardableResult
    public static func adoptRedactions(in document: PDFDocument) -> Int {
        var count = 0
        for i in 0..<document.pageCount {
            guard let page = document.page(at: i) else { continue }
            for a in page.annotations where isRedaction(a) {
                count += 1
                guard !(a is RedactionAnnotation) else { continue }
                page.removeAnnotation(a)
                page.addAnnotation(makeRedaction(bounds: a.bounds))
            }
        }
        return count
    }

    /// Blank page the size of `reference` (or US Letter).
    public static func blankPage(like reference: PDFPage?) -> PDFPage {
        let box = reference?.bounds(for: .mediaBox) ?? CGRect(x: 0, y: 0, width: 612, height: 792)
        let data = NSMutableData()
        var media = CGRect(origin: .zero, size: box.size)
        if let consumer = CGDataConsumer(data: data as CFMutableData),
           let ctx = CGContext(consumer: consumer, mediaBox: &media, nil) {
            ctx.beginPDFPage(nil)
            ctx.endPDFPage()
            ctx.closePDF()
        }
        if let doc = PDFDocument(data: data as Data), let page = doc.page(at: 0) { return page }
        let page = PDFPage()
        page.setBounds(media, for: .mediaBox)
        return page
    }

    /// One page per image, sized by the image resolution (72 dpi = 1 pt per pixel).
    public static func pdfData(from images: [(image: CGImage, dpi: CGFloat)]) -> Data? {
        let data = NSMutableData()
        guard let consumer = CGDataConsumer(data: data as CFMutableData),
              let ctx = CGContext(consumer: consumer, mediaBox: nil, nil) else { return nil }
        for (img, dpi) in images {
            let scale = 72 / max(dpi, 1)
            var box = CGRect(x: 0, y: 0, width: CGFloat(img.width) * scale, height: CGFloat(img.height) * scale)
            let info = [kCGPDFContextMediaBox as String: NSData(bytes: &box, length: MemoryLayout<CGRect>.size)] as CFDictionary
            ctx.beginPDFPage(info)
            ctx.interpolationQuality = .high
            ctx.draw(img, in: box)
            ctx.endPDFPage()
        }
        ctx.closePDF()
        return data as Data
    }

    /// Renders a page (with its annotations) to a bitmap at `scale` pixels per point.
    public static func render(_ page: PDFPage, scale: CGFloat, box: PDFDisplayBox = .cropBox,
                              skip: ((PDFAnnotation) -> Bool)? = nil) -> CGImage? {
        let bounds = page.bounds(for: box)
        let rotated = page.rotation % 180 != 0
        let size = rotated ? CGSize(width: bounds.height, height: bounds.width) : bounds.size
        let w = max(1, Int(size.width * scale)), h = max(1, Int(size.height * scale))
        guard let ctx = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        ctx.setFillColor(CGColor(gray: 1, alpha: 1))
        ctx.fill(CGRect(x: 0, y: 0, width: w, height: h))
        ctx.scaleBy(x: scale, y: scale)
        var hidden: [PDFAnnotation] = []
        if let skip {
            for a in page.annotations where skip(a) && a.shouldDisplay { a.shouldDisplay = false; hidden.append(a) }
        }
        page.draw(with: box, to: ctx)
        hidden.forEach { $0.shouldDisplay = true }
        return ctx.makeImage()
    }

    /// Plain text of the whole document (used for search and copy).
    public static func text(of document: PDFDocument) -> String { document.string ?? "" }
}

/// Redaction mark drawn on screen as a solid black box, like AnnotationKit's mark in Preview. When saved, PDFKit's
/// writer removes the covered content and writes its own appearance for /Redact (grey fill, 1 pt stroke, an X),
/// exactly as Preview's files get; annotations intersecting the redaction are dropped by the writer.
public final class RedactionAnnotation: PDFAnnotation {
    public override func draw(with box: PDFDisplayBox, in context: CGContext) {
        context.saveGState()
        context.setFillColor(CGColor(gray: 0, alpha: 1))
        context.fill(bounds)
        context.restoreGState()
    }
}
