import CoreGraphics
import CoreImage
import Foundation

/// Preview's model<->slider mapping (PVCIRangeTransformer): piecewise power curve around a neutral value.
/// Observed: exponent = 1 + 4 * smoothing.
public struct RangeTransformer: Sendable {
    public let modelMin, modelNeutral, modelMax: Double
    public let uiMin, uiNeutral, uiMax: Double
    public let exponent: Double

    public init(model: (Double, Double, Double), ui: (Double, Double, Double), smoothing: Double) {
        (modelMin, modelNeutral, modelMax) = model
        (uiMin, uiNeutral, uiMax) = ui
        exponent = 1 + 4 * smoothing
    }

    public func toUI(_ m: Double) -> Double {
        if m < modelNeutral {
            return uiNeutral - (uiNeutral - uiMin) * pow(abs((modelNeutral - m) / (modelNeutral - modelMin)), 1 / exponent)
        }
        return uiNeutral + (uiMax - uiNeutral) * pow((m - modelNeutral) / (modelMax - modelNeutral), 1 / exponent)
    }

    public func toModel(_ u: Double) -> Double {
        if u < uiNeutral {
            return modelNeutral - (modelNeutral - modelMin) * pow(abs((uiNeutral - u) / (uiNeutral - uiMin)), exponent)
        }
        return modelNeutral + (modelMax - modelNeutral) * pow((u - uiNeutral) / (uiMax - uiNeutral), exponent)
    }

    /// Values registered by -[PVAdjustColor init].
    public static let contrast = RangeTransformer(model: (0.3, 1, 4), ui: (-1, 0, 1), smoothing: 0.6)
    public static let gamma = RangeTransformer(model: (0.1, 1, 3), ui: (0, 0.5, 1), smoothing: 0)
    public static let smoothScalar = RangeTransformer(model: (-1, 0, 1), ui: (-1, 0, 1), smoothing: 0.6)
}

/// Non-destructive colour settings of one image (PVCIFilterStack). Values are Core Image model values.
public struct ColorAdjustments: Codable, Equatable, Sendable {
    public var exposure: Double = 0          // CIExposureAdjust.inputEV, slider -2...2
    public var contrast: Double = 1          // CIColorControls.inputContrast, model 0.3...4
    public var saturation: Double = 1        // CIColorControls.inputSaturation, 0...2
    public var highlights: Double = 1        // CIHighlightShadowAdjust.inputHighlightAmount, 0.3...1
    public var shadows: Double = 0           // CIHighlightShadowAdjust.inputShadowAmount, 0...1
    public var temperature: Double = 5000    // Kelvin, slider 3500...6500, neutral 5000
    public var tint: Double = 0              // -150...150
    public var sepia: Double = 0             // CISepiaTone.inputIntensity, 0...1
    public var sharpness: Double = 0         // model -1...1 (negative softens)
    public var levelsLow: Double = 0         // black point 0...1
    public var levelsHigh: Double = 1        // white point 0...1
    public var gamma: Double = 1             // CIGammaAdjust.inputPower, 0.1...3

    public init() {}

    public static let neutral = ColorAdjustments()
    public var isNeutral: Bool { self == .neutral }

    /// Applies the stack in Preview's order: colour controls, levels, then the remaining filters.
    public func apply(to input: CIImage) -> CIImage {
        guard !isNeutral else { return input }
        var img = input
        if contrast != 1 || saturation != 1 {
            img = img.applyingFilter("CIColorControls", parameters: [
                kCIInputContrastKey: contrast, kCIInputSaturationKey: saturation, kCIInputBrightnessKey: 0,
            ])
        }
        if levelsLow != 0 || levelsHigh != 1 {
            let span = max(levelsHigh - levelsLow, 0.001)
            let s = CGFloat(1 / span), b = CGFloat(-levelsLow / span)
            img = img.unpremultiplyingAlpha().applyingFilter("CIColorMatrix", parameters: [
                "inputRVector": CIVector(x: s, y: 0, z: 0, w: 0),
                "inputGVector": CIVector(x: 0, y: s, z: 0, w: 0),
                "inputBVector": CIVector(x: 0, y: 0, z: s, w: 0),
                "inputAVector": CIVector(x: 0, y: 0, z: 0, w: 1),
                "inputBiasVector": CIVector(x: b, y: b, z: b, w: 0),
            ]).premultiplyingAlpha()
        }
        if exposure != 0 {
            img = img.applyingFilter("CIExposureAdjust", parameters: [kCIInputEVKey: exposure])
        }
        if temperature != 5000 || tint != 0 {
            let m = WhiteBalance.matrix(temperature: temperature, tint: tint)
            img = img.applyingFilter("CIColorMatrix", parameters: [
                "inputRVector": CIVector(x: m[0], y: m[1], z: m[2], w: 0),
                "inputGVector": CIVector(x: m[3], y: m[4], z: m[5], w: 0),
                "inputBVector": CIVector(x: m[6], y: m[7], z: m[8], w: 0),
                "inputAVector": CIVector(x: 0, y: 0, z: 0, w: 1),
                "inputBiasVector": CIVector(x: 0, y: 0, z: 0, w: 0),
            ])
        }
        if highlights != 1 || shadows != 0 {
            img = img.applyingFilter("CIHighlightShadowAdjust", parameters: [
                "inputHighlightAmount": highlights, "inputShadowAmount": shadows,
            ])
        }
        if gamma != 1 {
            img = img.applyingFilter("CIGammaAdjust", parameters: ["inputPower": gamma])
        }
        if sepia != 0 {
            img = img.applyingFilter("CISepiaTone", parameters: [kCIInputIntensityKey: sepia])
        }
        if sharpness > 0 {
            img = img.applyingFilter("CISharpenLuminance", parameters: [kCIInputSharpnessKey: sharpness * 2])
        } else if sharpness < 0 {
            // Design choice: negative sharpness softens (Preview's exact softening filter is not established).
            img = img.clampedToExtent().applyingGaussianBlur(sigma: -sharpness * 2).cropped(to: input.extent)
        }
        return img.cropped(to: input.extent)
    }

    public func apply(to image: CGImage) -> CGImage {
        guard !isNeutral else { return image }
        let out = apply(to: CIImage(cgImage: image))
        return CoreImageRenderer.shared.render(out, like: image) ?? image
    }

    /// Auto Levels: 256-bin luminance histogram, clipping 0.7% at each end (AutoLevels*Threshold = 0.007).
    public static func autoLevels(for image: CGImage, threshold: Double = 0.007) -> (low: Double, high: Double) {
        let side = 256
        let scale = min(1, CGFloat(side) / CGFloat(max(image.width, image.height)))
        let w = max(1, Int(CGFloat(image.width) * scale)), h = max(1, Int(CGFloat(image.height) * scale))
        var px = [UInt8](repeating: 0, count: w * h * 4)
        px.withUnsafeMutableBytes { raw in
            if let ctx = CGContext(data: raw.baseAddress, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4,
                                   space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                   bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) {
                ctx.interpolationQuality = .medium
                ctx.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
            }
        }
        var hist = [Int](repeating: 0, count: 256)
        var total = 0
        for i in stride(from: 0, to: px.count, by: 4) where px[i + 3] > 0 {
            for c in 0..<3 { hist[Int(px[i + c])] += 1 }
            total += 3
        }
        guard total > 0 else { return (0, 1) }
        let limit = Double(total) * threshold
        var acc = 0, lo = 0
        while lo < 255 { acc += hist[lo]; if Double(acc) >= limit { break }; lo += 1 }
        acc = 0
        var hi = 255
        while hi > 0 { acc += hist[hi]; if Double(acc) >= limit { break }; hi -= 1 }
        if hi <= lo { return (0, 1) }
        return (Double(lo) / 255, Double(hi) / 255)
    }
}

/// White balance matrix reconstructed from Preview's sub_100101754 and helpers.
public enum WhiteBalance {
    /// CIE xy of the white for a colour temperature (Kelvin) as computed by Preview.
    public static func locusXY(temperature: Double) -> (x: Double, y: Double) {
        let t = min(max(temperature, 2000), 50000)
        let w = 1000 / (t * 1.4388 / 1.438)
        let x: Double
        if t < 4500 {
            x = -0.6734 * w * w + 1.0874 * w + 0.15259
        } else if t < 7000 {
            x = -4.607 * w * w * w + 2.9678 * w * w + 0.09911 * w + 0.244063
        } else {
            x = -2.0064 * w * w * w + 1.9018 * w * w + 0.24748 * w + 0.23704
        }
        let y = x > 0.35
            ? -1.3295 * x * x * x - 1.05 * x * x + 2 * x - 0.15247
            : -3 * x * x + 2.87 * x - 0.2751
        return (x, y)
    }

    /// White point including tint: offset perpendicular to the locus in CIE 1960 uv (DNG scale -3000).
    public static func whiteXY(temperature: Double, tint: Double) -> (x: Double, y: Double) {
        let p = locusXY(temperature: temperature)
        let tn = min(max(tint, -150), 150)
        guard tn != 0 else { return p }
        func uv(_ xy: (x: Double, y: Double)) -> (Double, Double) {
            let d = -2 * xy.x + 12 * xy.y + 3
            return (4 * xy.x / d, 6 * xy.y / d)
        }
        let (u, v) = uv(p)
        let (u2, v2) = uv(locusXY(temperature: temperature * 1.01))
        var du = u2 - u, dv = v2 - v
        let len = max(hypot(du, dv), 1e-12)
        du /= len; dv /= len
        // Normal oriented towards green (+v side) for positive offsets; offset = tint / -3000 like DNG.
        var nu = -dv, nv = du
        if nv < 0 { nu = -nu; nv = -nv }
        let k = tn / -3000
        let uu = u - k * nu, vv = v - k * nv
        let d = 2 * uu - 8 * vv + 4
        return (3 * uu / d, 2 * vv / d)
    }

    typealias M3 = [Double]

    static func mul(_ a: M3, _ b: M3) -> M3 {
        var r = M3(repeating: 0, count: 9)
        for i in 0..<3 { for j in 0..<3 { for k in 0..<3 { r[i * 3 + j] += a[i * 3 + k] * b[k * 3 + j] } } }
        return r
    }

    static func inv(_ m: M3) -> M3 {
        let a = m[0], b = m[1], c = m[2], d = m[3], e = m[4], f = m[5], g = m[6], h = m[7], i = m[8]
        let A = e * i - f * h, B = -(d * i - f * g), C = d * h - e * g
        let det = a * A + b * B + c * C
        let r0: M3 = [A, -(b * i - c * h), b * f - c * e]
        let r1: M3 = [B, a * i - c * g, -(a * f - c * d)]
        let r2: M3 = [C, -(a * h - b * g), a * e - b * d]
        return (r0 + r1 + r2).map { $0 / det }
    }

    static func apply(_ m: M3, _ v: [Double]) -> [Double] {
        (0..<3).map { (r: Int) -> Double in
            let a: Double = m[r * 3] * v[0]
            let b: Double = m[r * 3 + 1] * v[1]
            return a + b + m[r * 3 + 2] * v[2]
        }
    }

    static func xyz(_ xy: (x: Double, y: Double)) -> [Double] {
        let z: Double = (1 - xy.x - xy.y) / xy.y
        return [xy.x / xy.y, 1, z]
    }

    /// RGB->XYZ from Preview's primaries r(0.63,0.34) g(0.295,0.605) b(0.155,0.077), white D65.
    static let rgbToXYZ: M3 = {
        let prim = [(0.63, 0.34), (0.295, 0.605), (0.155, 0.077)]
        let cols = prim.map { xyz($0) }
        var p = M3(repeating: 0, count: 9)
        for row in 0..<3 { for col in 0..<3 { p[row * 3 + col] = cols[col][row] } }
        let s = apply(inv(p), xyz((0.3127, 0.329)))
        var out = M3(repeating: 0, count: 9)
        for row in 0..<3 { for col in 0..<3 { out[row * 3 + col] = p[row * 3 + col] * s[col] } }
        return out
    }()

    static let bradford: M3 = [0.8951, 0.2664, -0.1614, -0.7502, 1.7135, 0.0367, 0.0389, -0.0685, 1.0296]
    static let d50: [Double] = [0.9642, 1.0, 0.8249]

    /// Row-major 3x3 RGB matrix: RGB->XYZ, Bradford adaptation from the chosen white to D50, XYZ->RGB.
    public static func matrix(temperature: Double, tint: Double) -> [CGFloat] {
        let src = xyz(whiteXY(temperature: temperature, tint: tint))
        let s = apply(bradford, src), d = apply(bradford, d50)
        let diag: M3 = [d[0] / s[0], 0, 0, 0, d[1] / s[1], 0, 0, 0, d[2] / s[2]]
        let adapt = mul(inv(bradford), mul(diag, bradford))
        // Normalise against the neutral (5000 K) so the neutral setting is exactly identity.
        let n = xyz(whiteXY(temperature: 5000, tint: 0))
        let ns = apply(bradford, n)
        let ndiag: M3 = [d[0] / ns[0], 0, 0, 0, d[1] / ns[1], 0, 0, 0, d[2] / ns[2]]
        let neutral = mul(inv(bradford), mul(ndiag, bradford))
        let full = mul(inv(rgbToXYZ), mul(mul(inv(neutral), adapt), rgbToXYZ))
        return full.map { CGFloat($0) }
    }
}

/// Shared Core Image context; renders back to a CGImage that matches the source's depth.
public final class CoreImageRenderer: @unchecked Sendable {
    public static let shared = CoreImageRenderer()
    public let context = CIContext(options: [.cacheIntermediates: false])

    public func render(_ image: CIImage, like source: CGImage?) -> CGImage? {
        let wide = (source?.bitsPerComponent ?? 8) > 8
        var space = source?.colorSpace
        if space?.model != .rgb { space = CGColorSpace(name: CGColorSpace.sRGB) }
        return context.createCGImage(image, from: image.extent, format: wide ? .RGBA16 : .RGBA8, colorSpace: space)
    }
}

extension WhiteBalance {
    /// Preview's -[PVImageElement setWhiteBalanceFromPoint:] samples a small neighbourhood (5x5) around the click and picks the
    /// temperature/tint whose white balance makes that colour neutral. Input is linear RGB (the working space the matrix runs in).
    /// Search stays inside the slider ranges (3500...6500 K, tint -150...150).
    public static func solve(linearRGB c: (r: Double, g: Double, b: Double)) -> (temperature: Double, tint: Double) {
        func error(_ t: Double, _ n: Double) -> Double {
            let m = matrix(temperature: t, tint: n).map(Double.init)
            let r = m[0] * c.r + m[1] * c.g + m[2] * c.b
            let g = m[3] * c.r + m[4] * c.g + m[5] * c.b
            let b = m[6] * c.r + m[7] * c.g + m[8] * c.b
            let mean = max((r + g + b) / 3, 1e-6)
            return ((r - mean) * (r - mean) + (g - mean) * (g - mean) + (b - mean) * (b - mean)) / (mean * mean)
        }
        var best = (t: 5000.0, n: 0.0), bestE = error(5000, 0)
        for t in stride(from: 3500.0, through: 6500, by: 100) {
            for n in stride(from: -150.0, through: 150, by: 10) {
                let e = error(t, n)
                if e < bestE { bestE = e; best = (t, n) }
            }
        }
        var st = 100.0, sn = 10.0
        for _ in 0..<24 {
            var moved = false
            for (dt, dn) in [(st, 0), (-st, 0), (0, sn), (0, -sn)] {
                let t = min(max(best.t + dt, 3500), 6500), n = min(max(best.n + dn, -150), 150)
                let e = error(t, n)
                if e < bestE { bestE = e; best = (t, n); moved = true }
            }
            if !moved { st /= 2; sn /= 2 }
        }
        return (best.t, best.n)
    }

    /// sRGB-encoded 0...1 to linear.
    public static func linear(_ v: Double) -> Double { v <= 0.04045 ? v / 12.92 : pow((v + 0.055) / 1.055, 2.4) }
}
