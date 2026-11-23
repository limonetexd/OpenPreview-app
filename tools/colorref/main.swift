// Colour-pipeline reference renders for the Windows port's cross-check (docs/PROGRESS.md, M1).
// Uses the macOS PreviewCore (Core Image) unchanged. Written on Windows and NOT run yet: needs a Mac.
//
// Build and run from the repository root on the Mac:
//   swiftc -swift-version 5 -O -o /tmp/colorref tools/colorref/main.swift macos/Sources/PreviewCore/*.swift
//   /tmp/colorref windows/tests/Fixtures/colorref
//
// Output, one file per case: "ORGB", UInt32 width, UInt32 height (little endian), then straight RGBA8 pixels,
// row 0 at the top. input.rgba is the synthetic source every case starts from. Commit the folder; the Windows
// test compares its own pipeline against these files.
import CoreGraphics
import Foundation

let outDir = URL(fileURLWithPath: CommandLine.arguments.count > 1 ? CommandLine.arguments[1] : "colorref")
try FileManager.default.createDirectory(at: outDir, withIntermediateDirectories: true)

// Deterministic 64x64 opaque source: RGB gradients plus four saturated patches and a grey ramp.
let w = 64, h = 64
var px = [UInt8](repeating: 255, count: w * h * 4)
for row in 0..<h {
    for x in 0..<w {
        let o = (row * w + x) * 4
        px[o] = UInt8(x * 4)
        px[o + 1] = UInt8(row * 4)
        px[o + 2] = UInt8((x + row) * 2)
    }
}
let patches: [(Int, Int, UInt8, UInt8, UInt8)] = [(4, 4, 230, 30, 30), (40, 4, 30, 200, 40), (4, 40, 40, 60, 220), (40, 40, 240, 220, 60)]
for (px0, row0, r, g, b) in patches {
    for row in row0..<(row0 + 12) {
        for x in px0..<(px0 + 12) {
            let o = (row * w + x) * 4
            (px[o], px[o + 1], px[o + 2]) = (r, g, b)
        }
    }
}
for x in 0..<w {
    for row in 28..<34 {
        let o = (row * w + x) * 4
        let v = UInt8(x * 4)
        (px[o], px[o + 1], px[o + 2]) = (v, v, v)
    }
}
guard let input = RGBABuffer(width: w, height: h, pixels: px).makeImage() else { fatalError("source image") }

func write(_ name: String, _ image: CGImage) throws {
    guard let b = RGBABuffer(image: image) else { fatalError("read back \(name)") }
    var data = Data("ORGB".utf8)
    var ww = UInt32(b.width).littleEndian, hh = UInt32(b.height).littleEndian
    data.append(Data(bytes: &ww, count: 4))
    data.append(Data(bytes: &hh, count: 4))
    data.append(contentsOf: b.pixels)
    try data.write(to: outDir.appendingPathComponent(name + ".rgba"))
    print("wrote", name)
}

try write("input", input)
let cases: [(String, (inout ColorAdjustments) -> Void)] = [
    ("exposure+1", { $0.exposure = 1 }),
    ("exposure-1", { $0.exposure = -1 }),
    ("contrast-ui+0.5", { $0.contrast = RangeTransformer.contrast.toModel(0.5) }),
    ("contrast-ui-0.5", { $0.contrast = RangeTransformer.contrast.toModel(-0.5) }),
    ("saturation0", { $0.saturation = 0 }),
    ("saturation1.6", { $0.saturation = 1.6 }),
    ("levels0.1-0.8", { $0.levelsLow = 0.1; $0.levelsHigh = 0.8 }),
    ("temperature6200", { $0.temperature = 6200 }),
    ("temperature3800", { $0.temperature = 3800 }),
    ("tint+60", { $0.tint = 60 }),
    ("highlights0.5", { $0.highlights = 0.5 }),
    ("shadows0.6", { $0.shadows = 0.6 }),
    ("gamma-ui0.3", { $0.gamma = RangeTransformer.gamma.toModel(0.3) }),
    ("sepia0.8", { $0.sepia = 0.8 }),
    ("sharpness+0.6", { $0.sharpness = 0.6 }),
    ("sharpness-0.6", { $0.sharpness = -0.6 }),
    ("combined", {
        $0.exposure = 0.4; $0.contrast = 1.3; $0.saturation = 1.2
        $0.temperature = 5600; $0.tint = -20; $0.sepia = 0.2
    }),
]
for (name, set) in cases {
    var a = ColorAdjustments()
    set(&a)
    try write(name, a.apply(to: input))
}
let (lo, hi) = ColorAdjustments.autoLevels(for: input)
print("autoLevels", lo, hi)
