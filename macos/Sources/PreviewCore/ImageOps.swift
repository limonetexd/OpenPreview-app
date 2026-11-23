import CoreGraphics
import Foundation
import ImageIO

/// Pixel geometry operations. Coordinates are image pixels with the origin at the bottom-left,
/// matching Core Graphics. Each operation reports the transform it applied so markup can follow.
public enum ImageOps {
    /// RGBA bitmap context matching the depth and RGB colour space of `image` where possible.
    public static func makeContext(width: Int, height: Int, like image: CGImage?) -> CGContext? {
        guard width > 0, height > 0 else { return nil }
        let wide = (image?.bitsPerComponent ?? 8) > 8
        var space = image?.colorSpace
        if space?.model != .rgb { space = CGColorSpace(name: CGColorSpace.sRGB) }
        let bpc = wide ? 16 : 8
        let info = CGImageAlphaInfo.premultipliedLast.rawValue | (wide ? CGBitmapInfo.byteOrder16Little.rawValue : 0)
        if let ctx = CGContext(data: nil, width: width, height: height, bitsPerComponent: bpc, bytesPerRow: 0,
                               space: space!, bitmapInfo: info) {
            ctx.interpolationQuality = .high
            return ctx
        }
        // Fall back to plain 8-bit sRGB for unusual colour spaces.
        let ctx = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
                            space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)
        ctx?.interpolationQuality = .high
        return ctx
    }

    /// Draws `image` through `transform` into a new canvas of `size`.
    public static func redraw(_ image: CGImage, size: CGSize, transform: CGAffineTransform) -> CGImage? {
        guard let ctx = makeContext(width: Int(size.width.rounded()), height: Int(size.height.rounded()), like: image) else { return nil }
        ctx.concatenate(transform)
        ctx.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        return ctx.makeImage()
    }

    public static func size(of image: CGImage) -> CGSize { CGSize(width: image.width, height: image.height) }

    // MARK: Transforms (old pixel coordinates -> new pixel coordinates)

    public static func rotationTransform(for size: CGSize, clockwise: Bool) -> CGAffineTransform {
        clockwise
            ? CGAffineTransform(a: 0, b: -1, c: 1, d: 0, tx: 0, ty: size.width)
            : CGAffineTransform(a: 0, b: 1, c: -1, d: 0, tx: size.height, ty: 0)
    }

    public static func flipTransform(for size: CGSize, horizontal: Bool) -> CGAffineTransform {
        horizontal
            ? CGAffineTransform(a: -1, b: 0, c: 0, d: 1, tx: size.width, ty: 0)
            : CGAffineTransform(a: 1, b: 0, c: 0, d: -1, tx: 0, ty: size.height)
    }

    // MARK: Operations

    public static func rotate(_ image: CGImage, clockwise: Bool) -> (CGImage, CGAffineTransform)? {
        let s = size(of: image)
        let t = rotationTransform(for: s, clockwise: clockwise)
        guard let out = redraw(image, size: CGSize(width: s.height, height: s.width), transform: t) else { return nil }
        return (out, t)
    }

    public static func flip(_ image: CGImage, horizontal: Bool) -> (CGImage, CGAffineTransform)? {
        let s = size(of: image)
        let t = flipTransform(for: s, horizontal: horizontal)
        guard let out = redraw(image, size: s, transform: t) else { return nil }
        return (out, t)
    }

    /// Crops to `rect`; with `elliptical` the area outside the inscribed ellipse becomes transparent.
    public static func crop(_ image: CGImage, to rect: CGRect, elliptical: Bool = false) -> (CGImage, CGAffineTransform)? {
        let bounds = CGRect(x: 0, y: 0, width: image.width, height: image.height)
        let r = rect.integral.intersection(bounds)
        guard !r.isNull, r.width >= 1, r.height >= 1 else { return nil }
        let t = CGAffineTransform(translationX: -r.minX, y: -r.minY)
        guard let ctx = makeContext(width: Int(r.width), height: Int(r.height), like: image) else { return nil }
        if elliptical {
            ctx.addEllipse(in: CGRect(origin: .zero, size: r.size))
            ctx.clip()
        }
        ctx.concatenate(t)
        ctx.draw(image, in: bounds)
        guard let out = ctx.makeImage() else { return nil }
        return (out, t)
    }

    public static func resize(_ image: CGImage, to newSize: CGSize) -> (CGImage, CGAffineTransform)? {
        let w = max(1, Int(newSize.width.rounded())), h = max(1, Int(newSize.height.rounded()))
        let t = CGAffineTransform(scaleX: CGFloat(w) / CGFloat(image.width), y: CGFloat(h) / CGFloat(image.height))
        guard let ctx = makeContext(width: w, height: h, like: image) else { return nil }
        ctx.interpolationQuality = .high
        ctx.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
        guard let out = ctx.makeImage() else { return nil }
        return (out, t)
    }

    /// Makes pixels inside (or, inverted, outside) the region transparent, like Delete with a selection.
    public static func clear(_ image: CGImage, region: CGRect, elliptical: Bool, inverted: Bool) -> CGImage? {
        let bounds = CGRect(x: 0, y: 0, width: image.width, height: image.height)
        guard let ctx = makeContext(width: image.width, height: image.height, like: image) else { return nil }
        ctx.draw(image, in: bounds)
        let path = CGMutablePath()
        if inverted { path.addRect(bounds) }
        if elliptical { path.addEllipse(in: region) } else { path.addRect(region) }
        ctx.addPath(path)
        ctx.clip(using: .evenOdd)
        ctx.clear(bounds)
        return ctx.makeImage()
    }

    /// Composites over an opaque colour (for formats without alpha such as JPEG).
    public static func flattened(_ image: CGImage, on background: CGColor) -> CGImage {
        guard hasAlpha(image), let ctx = makeContext(width: image.width, height: image.height, like: image) else { return image }
        let r = CGRect(x: 0, y: 0, width: image.width, height: image.height)
        ctx.setFillColor(background)
        ctx.fill(r)
        ctx.draw(image, in: r)
        return ctx.makeImage() ?? image
    }

    public static func hasAlpha(_ image: CGImage) -> Bool {
        switch image.alphaInfo {
        case .none, .noneSkipFirst, .noneSkipLast: return false
        default: return true
        }
    }

    /// Bakes an EXIF orientation (1...8) into the pixels so the image displays upright.
    public static func applyingOrientation(_ image: CGImage, _ orientation: Int) -> CGImage {
        guard (2...8).contains(orientation) else { return image }
        let w = CGFloat(image.width), h = CGFloat(image.height)
        let swap = orientation >= 5
        let out = swap ? CGSize(width: h, height: w) : CGSize(width: w, height: h)
        // Transforms below map stored pixels to displayed pixels in a y-up space.
        let t: CGAffineTransform
        switch orientation {
        case 2: t = CGAffineTransform(a: -1, b: 0, c: 0, d: 1, tx: w, ty: 0)          // mirrored
        case 3: t = CGAffineTransform(a: -1, b: 0, c: 0, d: -1, tx: w, ty: h)         // 180
        case 4: t = CGAffineTransform(a: 1, b: 0, c: 0, d: -1, tx: 0, ty: h)          // mirrored vertical
        case 5: t = CGAffineTransform(a: 0, b: -1, c: -1, d: 0, tx: h, ty: w)         // transpose
        case 6: t = CGAffineTransform(a: 0, b: -1, c: 1, d: 0, tx: 0, ty: w)          // 90 cw
        case 7: t = CGAffineTransform(a: 0, b: 1, c: 1, d: 0, tx: 0, ty: 0)           // transverse
        case 8: t = CGAffineTransform(a: 0, b: 1, c: -1, d: 0, tx: h, ty: 0)          // 90 ccw
        default: t = .identity
        }
        return redraw(image, size: out, transform: t) ?? image
    }
}

/// Non-premultiplied 8-bit RGBA pixels, row 0 at the top. Used by pixel algorithms.
public struct RGBABuffer {
    public let width: Int
    public let height: Int
    public var pixels: [UInt8]

    public init(width: Int, height: Int, pixels: [UInt8]) { self.width = width; self.height = height; self.pixels = pixels }

    public init?(image: CGImage) {
        width = image.width
        height = image.height
        pixels = [UInt8](repeating: 0, count: width * height * 4)
        let ok: Bool = pixels.withUnsafeMutableBytes { raw in
            guard let ctx = CGContext(data: raw.baseAddress, width: width, height: height, bitsPerComponent: 8,
                                      bytesPerRow: width * 4, space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return false }
            ctx.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
            return true
        }
        guard ok else { return nil }
        // Un-premultiply so colour comparisons are independent of alpha.
        for i in stride(from: 0, to: pixels.count, by: 4) {
            let a = Int(pixels[i + 3])
            if a > 0 && a < 255 {
                for c in 0..<3 { pixels[i + c] = UInt8(min(255, Int(pixels[i + c]) * 255 / a)) }
            }
        }
    }

    public func makeImage() -> CGImage? {
        var premul = pixels
        for i in stride(from: 0, to: premul.count, by: 4) {
            let a = Int(premul[i + 3])
            if a < 255 { for c in 0..<3 { premul[i + c] = UInt8(Int(premul[i + c]) * a / 255) } }
        }
        let data = Data(premul) as CFData
        guard let provider = CGDataProvider(data: data) else { return nil }
        return CGImage(width: width, height: height, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: width * 4,
                       space: CGColorSpace(name: CGColorSpace.sRGB)!,
                       bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue),
                       provider: provider, decode: nil, shouldInterpolate: true, intent: .defaultIntent)
    }
}
