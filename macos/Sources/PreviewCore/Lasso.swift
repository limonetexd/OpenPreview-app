import CoreGraphics
import Foundation

/// Preview's Lasso (-[PVIKImageView2 _trackSelectLasso:]): the freehand path is closed and becomes the selection.
/// Preview keeps it as a path selection; we rasterise it into a `SelectionMask` (so it moves, clears and crops like Instant Alpha).
public enum Lasso {
    /// Points closer than this (image pixels) to the previous point are dropped while tracking.
    public static let minPointDistance: CGFloat = 1

    /// Fills `points` (image coordinates, origin bottom-left) as a closed even-odd polygon. Pixels whose centres lie inside are selected.
    public static func mask(points: [CGPoint], width: Int, height: Int) -> SelectionMask {
        guard points.count >= 3 else { return SelectionMask(width: width, height: height, bits: [UInt8](repeating: 0, count: width * height)) }
        let path = CGMutablePath()
        path.addLines(between: points)
        path.closeSubpath()
        return raster(width: width, height: height) { ctx in
            ctx.addPath(path)
            ctx.fillPath(using: .evenOdd)
        }
    }

    /// Renders drawing commands as white on black into a mask (no anti-aliasing, so bits are 0 or 255).
    static func raster(width: Int, height: Int, _ draw: (CGContext) -> Void) -> SelectionMask {
        var bits = [UInt8](repeating: 0, count: width * height)
        bits.withUnsafeMutableBytes { raw in
            guard let ctx = CGContext(data: raw.baseAddress, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width,
                                      space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue) else { return }
            ctx.setShouldAntialias(false)
            ctx.setAllowsAntialiasing(false)
            ctx.setFillColor(gray: 1, alpha: 1)
            ctx.setStrokeColor(gray: 1, alpha: 1)
            draw(ctx)
        }
        for i in bits.indices { bits[i] = bits[i] > 127 ? 255 : 0 }
        return SelectionMask(width: width, height: height, bits: bits)
    }
}

/// Preview's Smart Lasso (-[PVIKImageView2 _trackSelectSmartLasso:], TRPenOutline + TRExtraction).
///
/// Preview: the user drags a thick pen stroke (TRPenOutline, `penSize` 7...45 changed in steps of 2) along the object's edge.
/// TRExtraction (initWithSize:argbData:penOutline:numThreads:alphaData:, fillKnownAlphas, extract) runs on several threads and
/// writes an alpha per pixel; the alpha is thresholded (initWithCGImage:threshhold:lowValuesAreOn:flipped:) into the selection.
/// The exact matting solver is not reproduced. This is a documented approximation with the same inputs and outputs:
///  - the stroke (round caps and joins, width `penSize`) is the *unknown band*;
///  - the closed outline's interior minus the band is known foreground, everything outside minus the band is known background;
///  - each unknown pixel takes the class whose local mean colour (over known pixels in a window around it, grown until it holds
///    samples) is nearer; ties go to foreground;
///  - only the connected foreground region touching the known foreground is kept.
public enum SmartLasso {
    public static let penSizeRange: ClosedRange<CGFloat> = 7...45
    public static let penSizeStep: CGFloat = 2
    public static let defaultPenSize: CGFloat = 15

    public static func mask(in buffer: RGBABuffer, stroke: [CGPoint], penSize: CGFloat = defaultPenSize) -> SelectionMask {
        let w = buffer.width, h = buffer.height
        let empty = SelectionMask(width: w, height: h, bits: [UInt8](repeating: 0, count: w * h))
        guard stroke.count >= 3 else { return empty }
        let pen = min(max(penSize, penSizeRange.lowerBound), penSizeRange.upperBound)

        let path = CGMutablePath()
        path.addLines(between: stroke)
        let interior = Lasso.mask(points: stroke, width: w, height: h).bits
        let band = Lasso.raster(width: w, height: h) { ctx in
            ctx.addPath(path)
            ctx.closePath()
            ctx.setLineWidth(pen)
            ctx.setLineCap(.round)
            ctx.setLineJoin(.round)
            ctx.strokePath()
        }.bits

        // Work only inside the stroke's bounding box plus a margin for the sampling window.
        let margin = Int(pen * 3)
        let bb = path.boundingBoxOfPath
        let x0 = max(0, Int(bb.minX) - margin), x1 = min(w, Int(bb.maxX.rounded(.up)) + margin)
        let rowLo = max(0, h - Int(bb.maxY.rounded(.up)) - margin), rowHi = min(h, h - Int(bb.minY) + margin)
        guard x1 > x0, rowHi > rowLo else { return empty }
        let cw = x1 - x0, ch = rowHi - rowLo

        // Integral images (modular UInt32; window sums stay far below 2^32) of known-colour sums and counts.
        let stride = cw + 1
        var sums = [[UInt32]](repeating: [UInt32](repeating: 0, count: stride * (ch + 1)), count: 8)   // fg r g b n, bg r g b n
        for y in 0..<ch {
            var run = [UInt32](repeating: 0, count: 8)
            for x in 0..<cw {
                let i = (y + rowLo) * w + x + x0
                if band[i] == 0 {
                    let o = i * 4
                    let k = interior[i] != 0 ? 0 : 4
                    run[k] &+= UInt32(buffer.pixels[o]); run[k + 1] &+= UInt32(buffer.pixels[o + 1])
                    run[k + 2] &+= UInt32(buffer.pixels[o + 2]); run[k + 3] &+= 1
                }
                for c in 0..<8 { sums[c][(y + 1) * stride + x + 1] = sums[c][y * stride + x + 1] &+ run[c] }
            }
        }
        func window(_ cx: Int, _ cy: Int, _ r: Int, _ k: Int) -> (Double, Double, Double, Double) {
            let xa = max(0, cx - r), xb = min(cw, cx + r + 1), ya = max(0, cy - r), yb = min(ch, cy + r + 1)
            func s(_ c: Int) -> Double {
                Double(sums[c][yb * stride + xb] &- sums[c][ya * stride + xb] &- sums[c][yb * stride + xa] &+ sums[c][ya * stride + xa])
            }
            return (s(k), s(k + 1), s(k + 2), s(k + 3))
        }

        var fg = [Bool](repeating: false, count: cw * ch)
        for y in 0..<ch {
            for x in 0..<cw {
                let i = (y + rowLo) * w + x + x0
                if band[i] == 0 { fg[y * cw + x] = interior[i] != 0; continue }
                let o = i * 4
                let px = (Double(buffer.pixels[o]), Double(buffer.pixels[o + 1]), Double(buffer.pixels[o + 2]))
                var r = Int(pen)
                var f = window(x, y, r, 0), b = window(x, y, r, 4)
                while (f.3 == 0 || b.3 == 0) && r < Int(pen) * 4 { r *= 2; f = window(x, y, r, 0); b = window(x, y, r, 4) }
                if f.3 == 0 || b.3 == 0 { fg[y * cw + x] = f.3 > 0 || interior[i] != 0; continue }
                func d(_ m: (Double, Double, Double, Double)) -> Double {
                    let dr = px.0 - m.0 / m.3, dg = px.1 - m.1 / m.3, db = px.2 - m.2 / m.3
                    return dr * dr + dg * dg + db * db
                }
                fg[y * cw + x] = d(f) <= d(b)
            }
        }

        // Keep the foreground component(s) that contain known foreground (drops speckles across the band).
        var keep = [Bool](repeating: false, count: cw * ch)
        var stack: [Int] = []
        for y in 0..<ch { for x in 0..<cw {
            let i = (y + rowLo) * w + x + x0
            if fg[y * cw + x], band[i] == 0 { keep[y * cw + x] = true; stack.append(y * cw + x) }
        } }
        while let p = stack.popLast() {
            let x = p % cw, y = p / cw
            for (nx, ny) in [(x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)] where nx >= 0 && nx < cw && ny >= 0 && ny < ch {
                let q = ny * cw + nx
                if fg[q], !keep[q] { keep[q] = true; stack.append(q) }
            }
        }
        var out = empty
        for y in 0..<ch { for x in 0..<cw where keep[y * cw + x] { out.bits[(y + rowLo) * w + x + x0] = 255 } }
        return out
    }
}
