import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

public enum PreviewError: LocalizedError {
    case unreadable(String)
    case unwritable(String)
    case operationFailed(String)

    public var errorDescription: String? {
        switch self {
        case .unreadable(let s), .unwritable(let s), .operationFailed(let s): return s
        }
    }
}

/// One decoded image frame plus its ImageIO metadata.
public struct DecodedFrame {
    public var image: CGImage
    public var properties: [String: Any]

    public init(image: CGImage, properties: [String: Any]) {
        self.image = image
        self.properties = properties
    }
}

/// Format the user can export to.
public struct ExportFormat: Hashable, Sendable {
    public let type: UTType
    public let name: String
    public let supportsQuality: Bool
    public let supportsAlpha: Bool
    public let supportsMultipleFrames: Bool

    public var identifier: String { type.identifier }
}

public enum ImageCodec {
    /// Reads every frame, baking EXIF orientation into the pixels so frames display upright.
    public static func decode(_ data: Data) throws -> (frames: [DecodedFrame], type: String?, container: [String: Any]) {
        guard let src = CGImageSourceCreateWithData(data as CFData, nil) else {
            throw PreviewError.unreadable("The file is not an image that can be opened.")
        }
        let count = CGImageSourceGetCount(src)
        var frames: [DecodedFrame] = []
        for i in 0..<count {
            let opts = [kCGImageSourceShouldCacheImmediately: true] as CFDictionary
            guard let img = CGImageSourceCreateImageAtIndex(src, i, opts) else { continue }
            var props = (CGImageSourceCopyPropertiesAtIndex(src, i, nil) as? [String: Any]) ?? [:]
            let orientation = (props[kCGImagePropertyOrientation as String] as? Int) ?? 1
            let upright = ImageOps.applyingOrientation(img, orientation)
            props[kCGImagePropertyOrientation as String] = 1
            if var tiff = props[kCGImagePropertyTIFFDictionary as String] as? [String: Any] {
                tiff[kCGImagePropertyTIFFOrientation as String] = 1
                props[kCGImagePropertyTIFFDictionary as String] = tiff
            }
            props[kCGImagePropertyPixelWidth as String] = upright.width
            props[kCGImagePropertyPixelHeight as String] = upright.height
            frames.append(DecodedFrame(image: upright, properties: props))
        }
        guard !frames.isEmpty else { throw PreviewError.unreadable("The image contains no readable frames.") }
        let type = CGImageSourceGetType(src) as String?
        let container = (CGImageSourceCopyProperties(src, nil) as? [String: Any]) ?? [:]
        return (frames, type, container)
    }

    /// Formats offered in Export, filtered by what ImageIO can actually write on this system.
    public static let exportFormats: [ExportFormat] = {
        let writable = Set((CGImageDestinationCopyTypeIdentifiers() as? [String]) ?? [])
        let candidates: [(String, String, Bool, Bool, Bool)] = [
            ("public.heic", "HEIC", true, true, false),
            ("public.jpeg", "JPEG", true, false, false),
            ("public.jpeg-2000", "JPEG-2000", true, true, false),
            ("com.ilm.openexr-image", "OpenEXR", false, true, false),
            ("com.adobe.pdf", "PDF", false, true, true),
            ("public.png", "PNG", false, true, false),
            ("public.tiff", "TIFF", false, true, true),
            ("com.compuserve.gif", "GIF", false, true, true),
            ("com.microsoft.bmp", "BMP", false, true, false),
            ("com.truevision.tga-image", "TGA", false, true, false),
            ("com.adobe.photoshop-image", "Photoshop", false, true, false),
            ("com.apple.icns", "ICNS", false, true, true),
        ]
        return candidates.compactMap { id, name, q, a, m in
            guard id == "com.adobe.pdf" || writable.contains(id), let t = UTType(id) else { return nil }
            return ExportFormat(type: t, name: name, supportsQuality: q, supportsAlpha: a, supportsMultipleFrames: m)
        }
    }()

    public static func format(for type: UTType) -> ExportFormat? {
        exportFormats.first { type.conforms(to: $0.type) || $0.type.conforms(to: type) }
    }

    public static func canWrite(_ type: UTType) -> Bool {
        let writable = (CGImageDestinationCopyTypeIdentifiers() as? [String]) ?? []
        return writable.contains { type.conforms(to: UTType($0) ?? .data) }
    }

    /// Encodes frames with their metadata. `quality` is 0...1 for lossy formats.
    public static func encode(_ frames: [DecodedFrame], as type: UTType, quality: Double? = nil,
                              container: [String: Any] = [:]) throws -> Data {
        guard !frames.isEmpty else { throw PreviewError.unwritable("Nothing to save.") }
        let fmt = format(for: type)
        let multi = fmt?.supportsMultipleFrames ?? false
        let list = multi ? frames : [frames[0]]
        let data = NSMutableData()
        guard let dst = CGImageDestinationCreateWithData(data, type.identifier as CFString, list.count, nil) else {
            throw PreviewError.unwritable("This format can't be written.")
        }
        if !container.isEmpty, multi { CGImageDestinationSetProperties(dst, container as CFDictionary) }
        for f in list {
            var props = f.properties
            for k in [kCGImagePropertyPixelWidth, kCGImagePropertyPixelHeight, kCGImagePropertyDepth,
                      kCGImagePropertyColorModel, kCGImagePropertyProfileName, kCGImagePropertyHasAlpha] {
                props.removeValue(forKey: k as String)
            }
            props[kCGImagePropertyOrientation as String] = 1
            if let q = quality, fmt?.supportsQuality ?? false {
                props[kCGImageDestinationLossyCompressionQuality as String] = q
            }
            var img = f.image
            if !(fmt?.supportsAlpha ?? true) {
                img = ImageOps.flattened(img, on: CGColor(red: 1, green: 1, blue: 1, alpha: 1))
            }
            CGImageDestinationAddImage(dst, img, props as CFDictionary)
        }
        guard CGImageDestinationFinalize(dst) else {
            throw PreviewError.unwritable("The image couldn't be saved in this format.")
        }
        return data as Data
    }

    /// Rewrites `data` without recompressing pixels (CGImageDestinationCopyImageSource), optionally dropping
    /// GPS metadata. Auxiliary data such as HDR gain maps and depth is carried over untouched. Preview avoids
    /// re-encoding unchanged images the same way (-[PVImageContainer writeElementsAtIndexes:...] checks
    /// hasVisibleChangesComparedToSource before rendering).
    public static func copyLosslessly(_ data: Data, removingGPS: Bool, orientation: Int? = nil) throws -> Data {
        guard let src = CGImageSourceCreateWithData(data as CFData, nil), let type = CGImageSourceGetType(src) else {
            throw PreviewError.unwritable("The image couldn't be read for saving.")
        }
        let out = NSMutableData()
        guard let dst = CGImageDestinationCreateWithData(out, type, CGImageSourceGetCount(src), nil) else {
            throw PreviewError.unwritable("This format can't be written.")
        }
        var opts: [CFString: Any] = [kCGImageMetadataShouldExcludeGPS: removingGPS]
        if let orientation { opts[kCGImageDestinationOrientation] = orientation }
        var err: Unmanaged<CFError>?
        guard CGImageDestinationCopyImageSource(dst, src, opts as CFDictionary, &err) else {
            throw err?.takeRetainedValue() ?? PreviewError.unwritable("The image couldn't be saved.")
        }
        return out as Data
    }

    // MARK: Lossless rotation (Preview compares EXIFOrientation with sourceEXIFOrientation before re-encoding)

    /// Linear part of each EXIF orientation (same transforms as ImageOps.applyingOrientation).
    static let orientationMatrices: [Int: (CGFloat, CGFloat, CGFloat, CGFloat)] = [
        1: (1, 0, 0, 1), 2: (-1, 0, 0, 1), 3: (-1, 0, 0, -1), 4: (1, 0, 0, -1),
        5: (0, -1, -1, 0), 6: (0, -1, 1, 0), 7: (0, 1, 1, 0), 8: (0, 1, -1, 0),
    ]

    /// EXIF orientation equivalent to applying `first`, then `then`.
    public static func composeOrientation(_ first: Int, then: Int) -> Int {
        guard let m1 = orientationMatrices[first], let m2 = orientationMatrices[then] else { return first }
        let t1 = CGAffineTransform(a: m1.0, b: m1.1, c: m1.2, d: m1.3, tx: 0, ty: 0)
        let t2 = CGAffineTransform(a: m2.0, b: m2.1, c: m2.2, d: m2.3, tx: 0, ty: 0)
        let r = t1.concatenating(t2)
        return orientationMatrices.first { $0.value == (r.a, r.b, r.c, r.d) }?.key ?? first
    }

    /// Which orientation (1...8) turns `original` into `current` pixel for pixel, if any.
    public static func orientation(from original: CGImage, to current: CGImage) -> Int? {
        if original === current { return 1 }
        guard let cur = RGBABuffer(image: current) else { return nil }
        for o in 1...8 {
            let swapped = o >= 5
            let w = swapped ? original.height : original.width, h = swapped ? original.width : original.height
            guard w == current.width, h == current.height else { continue }
            let candidate = ImageOps.applyingOrientation(original, o)
            if let buf = RGBABuffer(image: candidate), buf.pixels == cur.pixels { return o }
        }
        return nil
    }

    /// Resolution in pixels per inch stored in metadata (72 when absent).
    public static func dpi(of properties: [String: Any]) -> CGFloat {
        let v = (properties[kCGImagePropertyDPIWidth as String] as? NSNumber)?.doubleValue ?? 72
        return v > 0 ? CGFloat(v) : 72
    }

    public static func settingDPI(_ dpi: CGFloat, in properties: [String: Any]) -> [String: Any] {
        var p = properties
        p[kCGImagePropertyDPIWidth as String] = dpi
        p[kCGImagePropertyDPIHeight as String] = dpi
        if var tiff = p[kCGImagePropertyTIFFDictionary as String] as? [String: Any] {
            tiff[kCGImagePropertyTIFFXResolution as String] = dpi
            tiff[kCGImagePropertyTIFFYResolution as String] = dpi
            p[kCGImagePropertyTIFFDictionary as String] = tiff
        }
        return p
    }

    /// Estimated encoded size, used by the Export and Adjust Size panels.
    public static func estimatedSize(of frame: DecodedFrame, as type: UTType, quality: Double?) -> Int? {
        try? encode([frame], as: type, quality: quality).count
    }
}
