// Generates sample documents for manual and snapshot testing. Usage: swift scripts/make_fixtures.swift <outdir>
import AppKit
import PDFKit
import ImageIO
import UniformTypeIdentifiers

let out = URL(fileURLWithPath: CommandLine.arguments[1])

// 4-page PDF with text and an outline.
let data = NSMutableData()
var box = CGRect(x: 0, y: 0, width: 612, height: 792)
let ctx = CGContext(consumer: CGDataConsumer(data: data as CFMutableData)!, mediaBox: &box, nil)!
for i in 1...4 {
    ctx.beginPDFPage(nil)
    NSGraphicsContext.current = NSGraphicsContext(cgContext: ctx, flipped: false)
    NSColor(calibratedHue: CGFloat(i) / 5, saturation: 0.25, brightness: 1, alpha: 1).setFill()
    NSRect(x: 50, y: 640, width: 512, height: 100).fill()
    ("Chapter \(i)" as NSString).draw(at: NSPoint(x: 72, y: 680), withAttributes: [.font: NSFont(name: "Helvetica-Bold", size: 36)!])
    let body = String(repeating: "The quick brown fox jumps over the lazy dog. Preview clone page \(i). ", count: 30)
    (body as NSString).draw(in: NSRect(x: 72, y: 120, width: 468, height: 480), withAttributes: [.font: NSFont(name: "Helvetica", size: 14)!])
    ctx.endPDFPage()
}
ctx.closePDF()
let doc = PDFDocument(data: data as Data)!
let root = PDFOutline()
for i in 0..<4 {
    let o = PDFOutline(); o.label = "Chapter \(i + 1)"
    o.destination = PDFDestination(page: doc.page(at: i)!, at: CGPoint(x: 0, y: 792))
    root.insertChild(o, at: i)
}
doc.outlineRoot = root
doc.documentAttributes = [PDFDocumentAttribute.titleAttribute: "Sample Book", PDFDocumentAttribute.authorAttribute: "OpenPreview"]
doc.write(to: out.appendingPathComponent("sample.pdf"))

func image(_ w: Int, _ h: Int, _ draw: (CGContext) -> Void) -> CGImage {
    let c = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpace(name: CGColorSpace.sRGB)!,
                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    draw(c); return c.makeImage()!
}
func write(_ imgs: [CGImage], _ name: String, _ type: UTType, _ props: [String: Any] = [:]) {
    let d = CGImageDestinationCreateWithURL(out.appendingPathComponent(name) as CFURL, type.identifier as CFString, imgs.count, nil)!
    for i in imgs { CGImageDestinationAddImage(d, i, props as CFDictionary) }
    CGImageDestinationFinalize(d)
}
// Transparent PNG: blue disc on clear background with a red square.
write([image(800, 600) { c in
    c.setFillColor(CGColor(srgbRed: 0.1, green: 0.4, blue: 0.9, alpha: 1)); c.fillEllipse(in: CGRect(x: 150, y: 100, width: 400, height: 400))
    c.setFillColor(CGColor(srgbRed: 0.9, green: 0.2, blue: 0.2, alpha: 1)); c.fill(CGRect(x: 500, y: 350, width: 200, height: 150))
}], "transparent.png", .png)
// JPEG stored sideways with EXIF orientation 6 and GPS.
let photo = image(1200, 800) { c in
    let g = CGGradient(colorsSpace: CGColorSpace(name: CGColorSpace.sRGB)!, colors: [CGColor(srgbRed: 1, green: 0.6, blue: 0.2, alpha: 1), CGColor(srgbRed: 0.2, green: 0.3, blue: 0.8, alpha: 1)] as CFArray, locations: nil)!
    c.drawLinearGradient(g, start: .zero, end: CGPoint(x: 1200, y: 800), options: [])
    c.setFillColor(CGColor(gray: 1, alpha: 1)); c.fill(CGRect(x: 20, y: 700, width: 120, height: 80))
}
write([photo], "photo.jpg", .jpeg, [kCGImagePropertyOrientation as String: 6,
    kCGImagePropertyGPSDictionary as String: [kCGImagePropertyGPSLatitude as String: 37.33, kCGImagePropertyGPSLatitudeRef as String: "N",
                                              kCGImagePropertyGPSLongitude as String: 122.03, kCGImagePropertyGPSLongitudeRef as String: "W"],
    kCGImagePropertyExifDictionary as String: [kCGImagePropertyExifLensModel as String: "Fixture Lens"]])
// 3-frame TIFF.
write((0..<3).map { i in image(400, 300) { c in
    c.setFillColor(CGColor(srgbRed: CGFloat(i) / 2, green: 0.5, blue: 1 - CGFloat(i) / 2, alpha: 1)); c.fill(CGRect(x: 0, y: 0, width: 400, height: 300))
} }, "frames.tiff", .tiff)
print("fixtures written to", out.path)
