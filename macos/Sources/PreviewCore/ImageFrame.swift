import CoreGraphics
import CoreImage
import Foundation
import ImageIO
import Vision

/// One page of an image document (PVImageElement): pixels, colour settings, markup and metadata.
/// Value type so undo can snapshot it cheaply (CGImage is shared, not copied).
public struct ImageFrame {
    public var base: CGImage
    public var adjustments = ColorAdjustments()
    public var markup: [MarkupShape] = []
    public var properties: [String: Any]

    public init(base: CGImage, properties: [String: Any] = [:]) {
        self.base = base
        self.properties = properties
    }

    public init(decoded: DecodedFrame) { self.init(base: decoded.image, properties: decoded.properties) }

    public var pixelSize: CGSize { CGSize(width: base.width, height: base.height) }
    public var bounds: CGRect { CGRect(origin: .zero, size: pixelSize) }
    public var dpi: CGFloat { ImageCodec.dpi(of: properties) }
    public var hasEdits: Bool { !adjustments.isNeutral || !markup.isEmpty }

    /// Pixels with colour adjustments applied (no markup).
    public func adjusted() -> CGImage { adjustments.apply(to: base) }

    /// Final pixels as written to disk: adjustments plus flattened markup.
    public func rendered() -> CGImage { MarkupRenderer.flatten(markup, onto: adjusted()) }

    public func decodedForExport() -> DecodedFrame { DecodedFrame(image: rendered(), properties: properties) }

    // MARK: Geometry

    private mutating func replaceBase(_ image: CGImage, transform: CGAffineTransform) {
        base = image
        markup = markup.map { $0.applying(transform) }
        properties[kCGImagePropertyPixelWidth as String] = image.width
        properties[kCGImagePropertyPixelHeight as String] = image.height
    }

    @discardableResult
    public mutating func rotate(clockwise: Bool) -> Bool {
        guard let (img, t) = ImageOps.rotate(base, clockwise: clockwise) else { return false }
        replaceBase(img, transform: t)
        return true
    }

    @discardableResult
    public mutating func flip(horizontal: Bool) -> Bool {
        guard let (img, t) = ImageOps.flip(base, horizontal: horizontal) else { return false }
        replaceBase(img, transform: t)
        return true
    }

    @discardableResult
    public mutating func crop(to selection: ImageSelection) -> Bool {
        guard let (img, t) = ImageOps.crop(base, selection: selection) else { return false }
        replaceBase(img, transform: t)
        let visible = bounds
        markup.removeAll { !$0.frame.intersects(visible) }
        return true
    }

    /// Adjust Size. Without resampling only the resolution changes, keeping the pixel count.
    @discardableResult
    public mutating func resize(to newPixels: CGSize, dpi newDPI: CGFloat, resample: Bool) -> Bool {
        if resample, newPixels != pixelSize {
            guard let (img, t) = ImageOps.resize(base, to: newPixels) else { return false }
            replaceBase(img, transform: t)
        }
        properties = ImageCodec.settingDPI(newDPI, in: properties)
        return true
    }

    @discardableResult
    public mutating func clear(_ selection: ImageSelection, inverted: Bool) -> Bool {
        guard let img = ImageOps.clear(base, selection: selection, inverted: inverted) else { return false }
        base = img
        return true
    }

    /// Assign Profile: reinterprets the pixel values in another colour space without converting them.
    @discardableResult
    public mutating func assign(colorSpace: CGColorSpace) -> Bool {
        if let img = base.copy(colorSpace: colorSpace) {
            base = img
        } else if let ctx = ImageOps.makeContext(width: base.width, height: base.height, like: nil),
                  let img = ctx.makeImageFromRaw(base), let tagged = img.copy(colorSpace: colorSpace) {
            base = tagged
        } else {
            return false
        }
        properties.removeValue(forKey: kCGImagePropertyProfileName as String)
        return true
    }

    /// Remove Background (Vision foreground instance mask, macOS 14+).
    public mutating func removeBackground() throws {
        let handler = VNImageRequestHandler(cgImage: base, options: [:])
        let request = VNGenerateForegroundInstanceMaskRequest()
        try handler.perform([request])
        guard let obs = request.results?.first, !obs.allInstances.isEmpty else {
            throw PreviewError.operationFailed("No subject was found to separate from the background.")
        }
        let buffer = try obs.generateMaskedImage(ofInstances: obs.allInstances, from: handler, croppedToInstancesExtent: false)
        let ci = CIImage(cvPixelBuffer: buffer)
        guard let img = CoreImageRenderer.shared.render(ci, like: base) else {
            throw PreviewError.operationFailed("The background couldn't be removed.")
        }
        base = img
    }
}

private extension CGContext {
    /// Draws an image into this (sRGB) context and returns the bitmap.
    func makeImageFromRaw(_ image: CGImage) -> CGImage? {
        draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        return makeImage()
    }
}

public extension CGColorSpace {
    /// Profiles offered by Assign Profile.
    static var assignableProfiles: [(name: String, space: CGColorSpace)] {
        let names: [(String, CFString)] = [
            ("sRGB IEC61966-2.1", CGColorSpace.sRGB),
            ("Display P3", CGColorSpace.displayP3),
            ("Adobe RGB (1998)", CGColorSpace.adobeRGB1998),
            ("Generic RGB", CGColorSpace.genericRGBLinear),
            ("ROMM RGB", CGColorSpace.rommrgb),
            ("Rec. ITU-R BT.709", CGColorSpace.itur_709),
            ("Rec. ITU-R BT.2020", CGColorSpace.itur_2020),
            ("Generic Gray Gamma 2.2", CGColorSpace.genericGrayGamma2_2),
        ]
        return names.compactMap { n, id in CGColorSpace(name: id).map { (n, $0) } }
    }
}
