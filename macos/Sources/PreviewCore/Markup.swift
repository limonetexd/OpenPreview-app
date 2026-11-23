import CoreGraphics
import CoreText
import Foundation
import ImageIO

/// Kinds of vector markup that can be placed on an image (Preview's Annotate menu).
public enum MarkupKind: String, Codable, CaseIterable, Sendable {
    case rectangle, roundedRectangle, oval, line, arrow, star, speechBubble, text, sketch, mask, loupe

    public var title: String {
        switch self {
        case .rectangle: return "Rectangle"
        case .roundedRectangle: return "Rounded Rectangle"
        case .oval: return "Oval"
        case .line: return "Line"
        case .arrow: return "Arrow"
        case .star: return "Star"
        case .speechBubble: return "Speech Bubble"
        case .text: return "Text"
        case .sketch: return "Sketch"
        case .mask: return "Mask"
        case .loupe: return "Loupe"
        }
    }

    /// Shapes defined by two end points rather than a box.
    public var isLinear: Bool { self == .line || self == .arrow }
    public var hasText: Bool { self == .text || self == .speechBubble }
}

/// One editable markup object, stored in image pixel coordinates (origin bottom-left).
public struct MarkupShape: Codable, Equatable, Identifiable, Sendable {
    public var id = UUID()
    public var kind: MarkupKind
    public var bounds: CGRect
    public var start: CGPoint = .zero
    public var end: CGPoint = .zero
    public var strokes: [[CGPoint]] = []
    public var strokeColor: RGBAColor = .red
    public var fillColor: RGBAColor = .clear
    public var lineWidth: CGFloat = 3
    public var text: String = ""
    public var fontName: String = "Helvetica"
    public var fontSize: CGFloat = 18
    public var textColor: RGBAColor = .black
    public var magnification: CGFloat = 2
    /// Encoded PNG: a `.rectangle` carrying image data is a pasted picture (Preview's image annotation).
    public var imageData: Data?

    public init(kind: MarkupKind, bounds: CGRect) {
        self.kind = kind
        self.bounds = bounds
        start = CGPoint(x: bounds.minX, y: bounds.minY)
        end = CGPoint(x: bounds.maxX, y: bounds.maxY)
    }

    public init(line kind: MarkupKind, from a: CGPoint, to b: CGPoint) {
        self.kind = kind
        bounds = CGRect(corner: a, b)
        start = a
        end = b
    }

    public init(sketch strokes: [[CGPoint]]) {
        kind = .sketch
        self.strokes = strokes
        bounds = MarkupShape.boundingBox(of: strokes)
    }

    static func boundingBox(of strokes: [[CGPoint]]) -> CGRect {
        let pts = strokes.flatMap { $0 }
        guard let first = pts.first else { return .zero }
        var r = CGRect(origin: first, size: .zero)
        for p in pts.dropFirst() { r = r.union(CGRect(origin: p, size: .zero)) }
        return r
    }

    /// Box used for selection handles and hit testing.
    public var frame: CGRect {
        let base = kind.isLinear ? CGRect(corner: start, end) : bounds
        return base.insetBy(dx: -lineWidth / 2, dy: -lineWidth / 2)
    }

    public func hitTest(_ p: CGPoint, tolerance: CGFloat) -> Bool {
        let slack = tolerance + lineWidth / 2
        switch kind {
        case .line, .arrow:
            return p.distance(toSegment: start, end) <= slack
        case .sketch:
            for s in strokes {
                if s.count == 1, p.distance(to: s[0]) <= slack { return true }
                for (a, b) in zip(s, s.dropFirst()) where p.distance(toSegment: a, b) <= slack { return true }
            }
            return false
        default:
            return bounds.insetBy(dx: -slack, dy: -slack).contains(p)
        }
    }

    /// Returns the shape mapped through `t` (used for rotate, flip, crop and resize).
    public func applying(_ t: CGAffineTransform) -> MarkupShape {
        var s = self
        s.bounds = bounds.applying(t)
        s.start = start.applying(t)
        s.end = end.applying(t)
        s.strokes = strokes.map { $0.map { $0.applying(t) } }
        let k = t.lengthScale
        s.lineWidth = lineWidth * k
        s.fontSize = fontSize * k
        return s
    }

    /// Moves or resizes the shape so that its box becomes `newBounds`.
    public func fitted(to newBounds: CGRect) -> MarkupShape {
        let old = kind.isLinear ? CGRect(corner: start, end) : bounds
        guard old.width > 0.0001 || old.height > 0.0001 else {
            var s = self; s.bounds = newBounds; return s
        }
        let sx = old.width > 0.0001 ? newBounds.width / old.width : 1
        let sy = old.height > 0.0001 ? newBounds.height / old.height : 1
        let t = CGAffineTransform(translationX: newBounds.minX, y: newBounds.minY)
            .scaledBy(x: sx, y: sy)
            .translatedBy(x: -old.minX, y: -old.minY)
        var s = self
        s.bounds = bounds.applying(t)
        s.start = start.applying(t)
        s.end = end.applying(t)
        s.strokes = strokes.map { $0.map { $0.applying(t) } }
        return s
    }
}

/// Draws markup with Core Graphics; shared by the on-screen canvas and file export.
public enum MarkupRenderer {
    /// - Parameters:
    ///   - canvas: full drawing area in shape coordinates (needed by masks).
    ///   - source: image under the markup (needed by loupes).
    public static func draw(_ shape: MarkupShape, in ctx: CGContext, canvas: CGRect, source: CGImage?) {
        ctx.saveGState()
        defer { ctx.restoreGState() }
        ctx.setLineWidth(shape.lineWidth)
        ctx.setStrokeColor(shape.strokeColor.cgColor)
        ctx.setFillColor(shape.fillColor.cgColor)
        ctx.setLineJoin(.round)
        ctx.setLineCap(.round)
        let r = shape.bounds
        switch shape.kind {
        case .rectangle:
            if shape.imageData != nil {   // pasted picture (image annotation)
                if let img = decodedImage(for: shape) { ctx.interpolationQuality = .high; ctx.draw(img, in: r) }
                break
            }
            fillAndStroke(CGPath(rect: r, transform: nil), shape, ctx)
        case .roundedRectangle:
            let radius = min(r.width, r.height) * 0.18
            fillAndStroke(CGPath(roundedRect: r, cornerWidth: radius, cornerHeight: radius, transform: nil), shape, ctx)
        case .oval:
            fillAndStroke(CGPath(ellipseIn: r, transform: nil), shape, ctx)
        case .star:
            fillAndStroke(starPath(in: r), shape, ctx)
        case .speechBubble:
            fillAndStroke(bubblePath(in: r), shape, ctx)
            drawText(shape, in: r.insetBy(dx: r.width * 0.1, dy: r.height * 0.12).offsetBy(dx: 0, dy: r.height * 0.08), ctx)
        case .line, .arrow:
            ctx.move(to: shape.start)
            ctx.addLine(to: shape.end)
            ctx.strokePath()
            if shape.kind == .arrow { drawArrowHead(shape, ctx) }
        case .sketch:
            for stroke in shape.strokes where !stroke.isEmpty {
                if stroke.count == 1 {
                    let d = shape.lineWidth
                    ctx.setFillColor(shape.strokeColor.cgColor)
                    ctx.fillEllipse(in: CGRect(x: stroke[0].x - d / 2, y: stroke[0].y - d / 2, width: d, height: d))
                    continue
                }
                ctx.addLines(between: stroke)
                ctx.strokePath()
            }
        case .text:
            if shape.fillColor.isVisible { ctx.fill(r) }
            drawText(shape, in: r.insetBy(dx: 3, dy: 3), ctx)
        case .mask:
            let path = CGMutablePath()
            path.addRect(canvas)
            path.addEllipse(in: r)
            ctx.addPath(path)
            ctx.setFillColor(CGColor(gray: 0, alpha: 0.55))
            ctx.fillPath(using: .evenOdd)
        case .loupe:
            drawLoupe(shape, ctx, canvas: canvas, source: source)
        }
    }

    private static let imageCache = NSCache<NSUUID, CGImage>()

    private static func decodedImage(for shape: MarkupShape) -> CGImage? {
        let key = shape.id as NSUUID
        if let hit = imageCache.object(forKey: key) { return hit }
        guard let data = shape.imageData, let src = CGImageSourceCreateWithData(data as CFData, nil),
              let img = CGImageSourceCreateImageAtIndex(src, 0, nil) else { return nil }
        imageCache.setObject(img, forKey: key)
        return img
    }

    public static func draw(_ shapes: [MarkupShape], in ctx: CGContext, canvas: CGRect, source: CGImage?) {
        for s in shapes { draw(s, in: ctx, canvas: canvas, source: source) }
    }

    /// Image with all markup burned in, same pixel size as `image`.
    public static func flatten(_ shapes: [MarkupShape], onto image: CGImage) -> CGImage {
        guard !shapes.isEmpty, let ctx = ImageOps.makeContext(width: image.width, height: image.height, like: image) else { return image }
        let canvas = CGRect(x: 0, y: 0, width: image.width, height: image.height)
        ctx.draw(image, in: canvas)
        draw(shapes, in: ctx, canvas: canvas, source: image)
        return ctx.makeImage() ?? image
    }

    private static func fillAndStroke(_ path: CGPath, _ shape: MarkupShape, _ ctx: CGContext) {
        if shape.fillColor.isVisible { ctx.addPath(path); ctx.fillPath() }
        if shape.strokeColor.isVisible && shape.lineWidth > 0 { ctx.addPath(path); ctx.strokePath() }
    }

    public static func starPath(in r: CGRect) -> CGPath {
        let path = CGMutablePath()
        let c = r.center
        let outerX = r.width / 2, outerY = r.height / 2
        for i in 0..<10 {
            let k: CGFloat = i % 2 == 0 ? 1 : 0.42
            let angle = CGFloat.pi / 2 + CGFloat(i) * .pi / 5
            let p = CGPoint(x: c.x + cos(angle) * outerX * k, y: c.y + sin(angle) * outerY * k)
            if i == 0 { path.move(to: p) } else { path.addLine(to: p) }
        }
        path.closeSubpath()
        return path
    }

    public static func bubblePath(in r: CGRect) -> CGPath {
        let body = CGRect(x: r.minX, y: r.minY + r.height * 0.22, width: r.width, height: r.height * 0.78)
        let radius = min(body.width, body.height) * 0.25
        let path = CGMutablePath()
        path.addRoundedRect(in: body, cornerWidth: radius, cornerHeight: radius)
        path.move(to: CGPoint(x: body.minX + body.width * 0.2, y: body.minY + 1))
        path.addLine(to: CGPoint(x: r.minX + r.width * 0.1, y: r.minY))
        path.addLine(to: CGPoint(x: body.minX + body.width * 0.38, y: body.minY + 1))
        path.closeSubpath()
        return path
    }

    private static func drawArrowHead(_ shape: MarkupShape, _ ctx: CGContext) {
        let angle = atan2(shape.end.y - shape.start.y, shape.end.x - shape.start.x)
        let size = shape.lineWidth * 4 + 6
        let spread: CGFloat = .pi / 7
        let p1 = CGPoint(x: shape.end.x - size * cos(angle - spread), y: shape.end.y - size * sin(angle - spread))
        let p2 = CGPoint(x: shape.end.x - size * cos(angle + spread), y: shape.end.y - size * sin(angle + spread))
        ctx.setFillColor(shape.strokeColor.cgColor)
        ctx.move(to: shape.end)
        ctx.addLine(to: p1)
        ctx.addLine(to: p2)
        ctx.closePath()
        ctx.fillPath()
    }

    private static func drawText(_ shape: MarkupShape, in rect: CGRect, _ ctx: CGContext) {
        guard !shape.text.isEmpty, rect.width > 1, rect.height > 1 else { return }
        let font = CTFontCreateWithName(shape.fontName as CFString, shape.fontSize, nil)
        let attrs: [NSAttributedString.Key: Any] = [
            NSAttributedString.Key(kCTFontAttributeName as String): font,
            NSAttributedString.Key(kCTForegroundColorAttributeName as String): shape.textColor.cgColor,
        ]
        let str = NSAttributedString(string: shape.text, attributes: attrs)
        let setter = CTFramesetterCreateWithAttributedString(str)
        let frame = CTFramesetterCreateFrame(setter, CFRange(location: 0, length: 0), CGPath(rect: rect, transform: nil), nil)
        ctx.textMatrix = .identity
        CTFrameDraw(frame, ctx)
    }

    private static func drawLoupe(_ shape: MarkupShape, _ ctx: CGContext, canvas: CGRect, source: CGImage?) {
        let r = shape.bounds
        let circle = CGPath(ellipseIn: r, transform: nil)
        if let source {
            ctx.saveGState()
            ctx.addPath(circle)
            ctx.clip()
            let m = max(shape.magnification, 1)
            let c = r.center
            // Source covers `canvas`; magnify it by m around the loupe centre.
            let full = CGRect(x: c.x + (canvas.minX - c.x) * m, y: c.y + (canvas.minY - c.y) * m,
                              width: canvas.width * m, height: canvas.height * m)
            ctx.interpolationQuality = .high
            ctx.draw(source, in: full)
            ctx.restoreGState()
        }
        ctx.addPath(circle)
        ctx.setStrokeColor(shape.strokeColor.cgColor)
        ctx.setLineWidth(max(shape.lineWidth, 2))
        ctx.strokePath()
    }
}
