import CoreGraphics
import Foundation

/// 8-bit coverage mask, row 0 at the top, same size as the image it was computed from.
public struct SelectionMask: Equatable {
    public let width: Int
    public let height: Int
    public var bits: [UInt8]   // 0 or 255

    public init(width: Int, height: Int, bits: [UInt8]) {
        self.width = width; self.height = height; self.bits = bits
    }

    public var isEmpty: Bool { !bits.contains(255) }
    public var count: Int { bits.reduce(0) { $0 + ($1 > 0 ? 1 : 0) } }

    /// Bounding box in image coordinates (origin bottom-left).
    public var bounds: CGRect {
        var minX = width, minY = height, maxX = -1, maxY = -1
        for row in 0..<height {
            let base = row * width
            for x in 0..<width where bits[base + x] != 0 {
                minX = min(minX, x); maxX = max(maxX, x)
                minY = min(minY, row); maxY = max(maxY, row)
            }
        }
        guard maxX >= 0 else { return .null }
        return CGRect(x: minX, y: height - 1 - maxY, width: maxX - minX + 1, height: maxY - minY + 1)
    }

    public func inverted() -> SelectionMask {
        SelectionMask(width: width, height: height, bits: bits.map { $0 == 0 ? 255 : 0 })
    }

    /// Grey image (white = selected) usable as a CG mask or overlay.
    public func makeImage() -> CGImage? {
        guard let provider = CGDataProvider(data: Data(bits) as CFData) else { return nil }
        return CGImage(width: width, height: height, bitsPerComponent: 8, bitsPerPixel: 8, bytesPerRow: width,
                       space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGBitmapInfo(rawValue: 0),
                       provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent)
    }

    /// Mask moved by whole pixels (`dx` right, `dy` up in image coordinates); pixels shifted out are dropped.
    public func shifted(dx: Int, dy: Int) -> SelectionMask {
        var out = [UInt8](repeating: 0, count: width * height)
        for row in 0..<height {
            let nr = row - dy
            guard nr >= 0, nr < height else { continue }
            for x in 0..<width where bits[row * width + x] != 0 {
                let nx = x + dx
                if nx >= 0, nx < width { out[nr * width + nx] = 255 }
            }
        }
        return SelectionMask(width: width, height: height, bits: out)
    }

    /// Boundary between selected and unselected pixels as pixel-edge segments (image coordinates, origin bottom-left),
    /// for drawing marching ants around the actual region instead of its bounding box.
    public func outlinePath() -> CGPath {
        let path = CGMutablePath()
        @inline(__always) func on(_ x: Int, _ row: Int) -> Bool {
            x >= 0 && x < width && row >= 0 && row < height && bits[row * width + x] != 0
        }
        for row in 0..<height {
            let yTop = CGFloat(height - row), yBottom = yTop - 1
            var x = 0
            while x < width {
                if !on(x, row) { x += 1; continue }
                var e = x
                while on(e + 1, row) { e += 1 }
                // Horizontal edges are merged per run only when the neighbour row is uniformly different; keep it simple per pixel run.
                var s = x
                while s <= e {
                    if !on(s, row - 1) {
                        var t = s; while t + 1 <= e, !on(t + 1, row - 1) { t += 1 }
                        path.move(to: CGPoint(x: CGFloat(s), y: yTop)); path.addLine(to: CGPoint(x: CGFloat(t + 1), y: yTop)); s = t + 1
                    } else { s += 1 }
                }
                s = x
                while s <= e {
                    if !on(s, row + 1) {
                        var t = s; while t + 1 <= e, !on(t + 1, row + 1) { t += 1 }
                        path.move(to: CGPoint(x: CGFloat(s), y: yBottom)); path.addLine(to: CGPoint(x: CGFloat(t + 1), y: yBottom)); s = t + 1
                    } else { s += 1 }
                }
                path.move(to: CGPoint(x: CGFloat(x), y: yBottom)); path.addLine(to: CGPoint(x: CGFloat(x), y: yTop))
                path.move(to: CGPoint(x: CGFloat(e + 1), y: yBottom)); path.addLine(to: CGPoint(x: CGFloat(e + 1), y: yTop))
                x = e + 1
            }
        }
        return path
    }

    /// Mask image where selected pixels are transparent: use with `CGContext.clip(to:mask:)` to keep the rest.
    public func makeKeepImage() -> CGImage? { inverted().makeImage() }

    public static func rectangle(_ r: CGRect, width: Int, height: Int, elliptical: Bool) -> SelectionMask {
        var bits = [UInt8](repeating: 0, count: width * height)
        let cx = r.midX, cy = r.midY, rx = r.width / 2, ry = r.height / 2
        for row in 0..<height {
            let y = CGFloat(height - 1 - row) + 0.5
            guard y >= r.minY, y <= r.maxY else { continue }
            for x in 0..<width {
                let px = CGFloat(x) + 0.5
                guard px >= r.minX, px <= r.maxX else { continue }
                if elliptical {
                    let dx = (px - cx) / max(rx, 0.5), dy = (y - cy) / max(ry, 0.5)
                    if dx * dx + dy * dy > 1 { continue }
                }
                bits[row * width + x] = 255
            }
        }
        return SelectionMask(width: width, height: height, bits: bits)
    }
}

/// Preview's Instant Alpha: contiguous region of similar colour around a seed point.
public enum InstantAlpha {
    /// Preview maps drag distance to tolerance as `min(1, distance / 150)` (view points).
    public static func tolerance(forDragDistance d: CGFloat) -> Double { Double(min(1, max(0, d) / 150)) }

    /// - Parameters:
    ///   - seed: pixel in image coordinates (origin bottom-left).
    ///   - tolerance: 0...1, scaled to an integer per-channel threshold like Preview (`trunc(t * 255)`).
    public static func mask(in buffer: RGBABuffer, seed: CGPoint, tolerance: Double) -> SelectionMask {
        let w = buffer.width, h = buffer.height
        var out = SelectionMask(width: w, height: h, bits: [UInt8](repeating: 0, count: w * h))
        let sx = Int(seed.x.rounded(.down)), sy = h - 1 - Int(seed.y.rounded(.down))
        guard sx >= 0, sx < w, sy >= 0, sy < h else { return out }
        let t = Int(max(0, min(1, tolerance)) * 255)
        let px = buffer.pixels
        let s = (sy * w + sx) * 4
        let r0 = Int(px[s]), g0 = Int(px[s + 1]), b0 = Int(px[s + 2])

        @inline(__always) func matches(_ i: Int) -> Bool {
            let o = i * 4
            return abs(Int(px[o]) - r0) <= t && abs(Int(px[o + 1]) - g0) <= t && abs(Int(px[o + 2]) - b0) <= t
        }

        // Span fill: each stack entry is a seed pixel; fill its whole run, then queue runs above and below.
        var stack = [(sx, sy)]
        while let (x0, y) = stack.popLast() {
            let rowBase = y * w
            if out.bits[rowBase + x0] != 0 || !matches(rowBase + x0) { continue }
            var l = x0, r = x0
            while l > 0, out.bits[rowBase + l - 1] == 0, matches(rowBase + l - 1) { l -= 1 }
            while r < w - 1, out.bits[rowBase + r + 1] == 0, matches(rowBase + r + 1) { r += 1 }
            for x in l...r { out.bits[rowBase + x] = 255 }
            for ny in [y - 1, y + 1] where ny >= 0 && ny < h {
                let nb = ny * w
                var x = l
                while x <= r {
                    // Push one seed per contiguous matching run in the neighbouring row.
                    if out.bits[nb + x] == 0 && matches(nb + x) {
                        stack.append((x, ny))
                        while x <= r && out.bits[nb + x] == 0 && matches(nb + x) { x += 1 }
                    } else {
                        x += 1
                    }
                }
            }
        }
        return out
    }

    public static func mask(in image: CGImage, seed: CGPoint, tolerance: Double) -> SelectionMask? {
        guard let buf = RGBABuffer(image: image) else { return nil }
        return mask(in: buf, seed: seed, tolerance: tolerance)
    }
}

/// Region the user has selected on an image (rectangle, ellipse or Instant Alpha mask).
public enum ImageSelection: Equatable {
    case rectangle(CGRect)
    case ellipse(CGRect)
    case mask(SelectionMask)

    public var bounds: CGRect {
        switch self {
        case .rectangle(let r), .ellipse(let r): return r.standardized
        case .mask(let m): return m.bounds
        }
    }

    public func mask(width: Int, height: Int) -> SelectionMask {
        switch self {
        case .rectangle(let r): return .rectangle(r, width: width, height: height, elliptical: false)
        case .ellipse(let r): return .rectangle(r, width: width, height: height, elliptical: true)
        case .mask(let m): return m
        }
    }
}

public extension ImageOps {
    /// Delete key: makes the selected pixels (or with `inverted`, the rest) transparent.
    static func clear(_ image: CGImage, selection: ImageSelection, inverted: Bool) -> CGImage? {
        switch selection {
        case .rectangle(let r): return clear(image, region: r, elliptical: false, inverted: inverted)
        case .ellipse(let r): return clear(image, region: r, elliptical: true, inverted: inverted)
        case .mask(let m):
            guard var buf = RGBABuffer(image: image), m.width == buf.width, m.height == buf.height else { return nil }
            for i in 0..<(m.width * m.height) where (m.bits[i] != 0) != inverted {
                buf.pixels[i * 4 + 3] = 0
            }
            return buf.makeImage()
        }
    }

    /// Crop: to the selection's bounding box, with pixels outside an ellipse or mask made transparent.
    static func crop(_ image: CGImage, selection: ImageSelection) -> (CGImage, CGAffineTransform)? {
        switch selection {
        case .rectangle(let r): return crop(image, to: r)
        case .ellipse(let r): return crop(image, to: r, elliptical: true)
        case .mask(let m):
            guard let cleared = clear(image, selection: .mask(m), inverted: true) else { return nil }
            return crop(cleared, to: m.bounds)
        }
    }
}
