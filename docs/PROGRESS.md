# Windows port — progress

Plan: `docs/WINDOWS_PLAN.md`. Update this file at the end of every milestone, then commit `M<n>: <summary>`.

## Milestones
- [x] M0 — Environment and skeleton
- [x] M1 — PreviewCore port (algorithms + tests) — colour cross-check against macOS renders pending (needs the Mac)
- [x] M2 — Image codecs (WIC)
- [ ] M3 — Image window
- [ ] M4 — Panels
- [ ] M5 — PDF engine (MuPDF)
- [ ] M6 — PDF window
- [ ] M7 — Sidebar, documents, grouping, menus
- [ ] M8 — Spacebar preview (OpenPreview.Peek)
- [ ] M9 — Explorer integration
- [ ] M10 — Packaging
- [ ] M11 — Parity pass

## Next step
M3: image window (`macos/Sources/OpenPreview/ImageContent.swift`, `reference/compare/image-canvas.md`). Set
`ImageCodec.Default = WicImageCodec.Shared` at start-up; HEIC rotate/flip must fall back to re-encoding (see Known problems).

## Decisions
| Date | Decision | Why |
|---|---|---|
| 2026-11-23 | Target .NET 10 LTS (`net10.0`, `net10.0-windows10.0.22621.0`) instead of .NET 8 | .NET 8 left support on 2026-11-10; .NET 10 is supported until Nov 2028. Chosen by the user. TFMs live in `windows/Directory.Build.props`; `global.json` pins SDK 10.0.x. |
| 2026-11-23 | Dev builds of `OpenPreview.App` run unpackaged (`WindowsPackageType=None`) with the Windows App SDK self-contained | Runs with plain `dotnet build` + exe, no Windows App Runtime install and no Developer Mode. `EnableMsixTooling` is already on; MSIX is switched on in M9/M10 (needs Developer Mode or a signing certificate on the PC). |
| 2026-11-23 | Namespaces: `PreviewCore` (core), `OpenPreview` (app), `OpenPreview.Pdf`, `OpenPreview.Peek`, `OpenPreview.ShellExt` | Mirrors the Swift module names. |
| 2026-11-23 | New git repo created on the PC (no history came from the Mac). Repo-local identity is a generic placeholder | Privacy rule: no user names/emails in commits. `macos/build*/` and `reference/re/Preview-x86_64` (Apple binary) are git-ignored. |
| 2026-11-23 | PreviewCore keeps Core Graphics conventions: image coordinates in pixels, origin bottom-left; `RGBABuffer` stores straight RGBA8 sRGB, row 0 at the top | Ported code and tests stay 1:1 with Swift. Screen code (M3) flips y once. |
| 2026-11-23 | `RGBABuffer` replaces `CGImage` and is 8-bit sRGB only | Plan says plain byte[]. 16-bit and non-sRGB sources lose depth/gamut until M2/M4 decide otherwise (see Known problems). |
| 2026-11-23 | Own rasterizer in `PreviewCore/Drawing` (scanline, 16 sub-scanlines AA, exact horizontal coverage; aliased mode samples pixel centres like CG with AA off), round-cap/round-join stroker, `SoftwareCanvas` | Core Graphics did the elliptical crop/clear, lasso masks, Smart Lasso band and markup flattening on macOS. Markup always uses round caps/joins, so only those are implemented in software. |
| 2026-11-23 | `IDrawingContext` abstraction; `MarkupRenderer` draws through it. Software canvas skips text unless an `ITextRasterizer` is supplied | Plan M1.7. The app (M3) adds a Direct2D/Win2D context for screen and can use it for saving so text matches. |
| 2026-11-23 | Colour filters run in linear-light extended sRGB, clamped once at the end | That is what Core Image's default context does, so it matches the macOS port. Levels and contrast therefore act on linear values, as on macOS (consequence inherited from the reference). |
| 2026-11-23 | `ColorAdjustments`, `MarkupShape` are immutable records (`with` to edit); `ImageFrame` is a class with `Clone()` | Value semantics of the Swift structs for undo snapshots. |

| 2026-11-23 | New projects `OpenPreview.Imaging` (WIC codec, `WicImageCodec : IImageCodec`) and `OpenPreview.Imaging.Tests` | PreviewCore stays platform-neutral. CsWin32 with `allowMarshaling: false` (raw COM pointers). |
| 2026-11-23 | Metadata is parsed and written by pure C# in `PreviewCore/Metadata` (EXIF/TIFF, JPEG segments, PNG chunks, IPTC, ICC, XMP, HEIF boxes); WIC does pixels and colour | WIC cannot read PNG eXIf and has no in-place edit for HEIF; byte-level edits keep GPS removal and orientation changes lossless and same-size. |
| 2026-11-23 | Written EXIF is Motorola byte order (as ImageIO writes it); output files are untagged sRGB | Pixels are sRGB RGBA8. ImageIO probably embeds an sRGB profile (not verified). |

## Toolchain (checked 2026-11-23)
| Item | State |
|---|---|
| .NET SDK | 10.0.404 (installed with `winget install Microsoft.DotNet.SDK.10`). Runtimes 8.0.x and 10.0.15 present |
| Windows App SDK | NuGet `Microsoft.WindowsAppSDK` 2.7.0, `Microsoft.Windows.SDK.BuildTools` 10.0.28000.2957 |
| Visual Studio / Windows SDK | Not installed, not needed so far (projections and build tools come from NuGet) |
| Developer Mode | Off. Needed later only to register the MSIX in M9/M10 — the user must switch it on |
| Git | 2.56 |
| Machine | Windows 11 Pro 10.0.26300, x64 |

## How to build, test and run
```powershell
cd windows
dotnet build OpenPreview.sln
dotnet test OpenPreview.sln
.\src\OpenPreview.App\bin\x64\Debug\net10.0-windows10.0.22621.0\OpenPreview.exe
```
ARM64: `dotnet build src\OpenPreview.App\OpenPreview.App.csproj -p:Platform=ARM64`.

## Layout
| Path | What |
|---|---|
| `windows/OpenPreview.sln` | Solution |
| `windows/src/PreviewCore` | Ported algorithms (net10.0, no UI) |
| `windows/src/OpenPreview.Pdf` | MuPDF wrapper (M5), empty |
| `windows/src/OpenPreview.App` | WinUI 3 app, exe name `OpenPreview.exe` |
| `windows/src/OpenPreview.Peek` | Spacebar helper (M8), empty WinExe |
| `windows/src/OpenPreview.ShellExt` | Preview handler + thumbnail provider (M9), empty |
| `windows/src/OpenPreview.Imaging` | WIC codec (`WicImageCodec`), formats/export list, lossless edits |
| `windows/tests/PreviewCore.Tests` | xUnit tests; fixtures are copied to the output dir under `Fixtures/` |
| `windows/tests/OpenPreview.Imaging.Tests` | Codec tests (WIC, needs Windows) |
| `windows/tests/Fixtures` | Copy of `macos/Tests/Fixtures` (same SHA-256), read-only attribute set. Tests copy before writing |

## Milestone log

### M0 — Environment and skeleton (done 2026-11-23)
Verified on the PC:
- `dotnet build OpenPreview.sln`: 6 projects, 0 warnings, 0 errors (x64 Debug).
- `dotnet build ... -p:Platform=ARM64` for the app: 0 warnings, 0 errors (built only; no ARM64 device to run it).
- `dotnet test OpenPreview.sln`: exit code 0, zero tests (expected for M0).
- App launch: started `OpenPreview.exe`; a window titled "OpenPreview" appeared, `Responding=True`, closed via
  `CloseMainWindow`, exit code 0. Not a click-through, just a launch check.
- Fixtures copied; SHA-256 identical to `macos/Tests/Fixtures`.

### M1 — PreviewCore port (done 2026-11-23, colour cross-check pending)
Ported to `windows/src/PreviewCore` (namespace `PreviewCore`, drawing in `PreviewCore.Drawing`):
Geometry (`PointD`, `SizeD`, `RectD` with CGRect semantics incl. null rect, `AffineTransform` with CGAffineTransform
semantics, `RGBAColor`), `RGBABuffer`, `ZoomSteps`, `ImageOps` (rotate, flip, crop rect/ellipse, resize, clear
rect/ellipse/mask, flatten on colour, EXIF orientation 1–8), `SelectionMask` (bounds, shift, invert, outline path),
`InstantAlpha`, `ImageSelection`, `Lasso`, `SmartLasso`, `RangeTransformer`, `ColorAdjustments` (+ Auto Levels),
`WhiteBalance` (locus, tint, Bradford matrix, white-point solve), `MarkupKind`/`MarkupShape`/`MarkupRenderer`,
`ImageCodec` (interface `IImageCodec`, orientation compose/detect, DPI helpers), `ImageProperties`, `ImageFrame`.

Verified on the PC: `dotnet test tests/PreviewCore.Tests` → 68 passed, 0 failed, 0 skipped. `dotnet build OpenPreview.sln`
→ 0 warnings, 0 errors. Unit tests only; nothing visual yet.
- 24 tests are ports of the Swift tests (list below), 44 are new tests for code that Core Graphics/Core Image did on
  macOS (rasterizer, stroker, canvas, transforms, ops round trips, markup rendering, direction/neutrality of every filter).
- Two of the new tests first failed because of wrong expectations in the test (arrow-head width, interpolated loupe edge);
  the code was right and the tests were corrected.

Formula sources in `ColorAdjustments.cs` (each also noted in the code):
| Filter | Source |
|---|---|
| Exposure rgb·2^EV, Gamma pow(rgb, p), Color controls contrast (rgb−0.5)·k+0.5 and saturation mix with grey | Apple docs |
| Levels (rgb−lo)/(hi−lo), white balance matrix, range transformers, Auto Levels 0.7 % | behavior-spec.md (observed in Preview) |
| Grey weights for saturation (Rec. 709) | inferred |
| Highlights/Shadows: pointwise tone curve after GPUImage's HighlightShadow filter (same parameters and neutral values) | inferred |
| Sepia: luminance × (1.2, 1.0, 0.8) mixed by intensity | inferred |
| Sharpness > 0: unsharp mask on luminance, sigma 1.69 (CI default radius); < 0: Gaussian blur sigma −2·s, edges clamped | inferred / macOS port |
| Image interpolation in the software canvas (bilinear, Lanczos pre-reduction) and Adjust Size (Lanczos-3) | inferred |

Colour cross-check (plan M1 acceptance): pending. Generator for the Mac written at `tools/colorref/main.swift`
(not run: needs macOS). On the Mac, from the repo root:
`swiftc -swift-version 5 -O -o /tmp/colorref tools/colorref/main.swift macos/Sources/PreviewCore/*.swift`
then `/tmp/colorref windows/tests/Fixtures/colorref`, and copy the folder back. The comparison test is added when the
files exist (no placeholder test meanwhile).

Swift tests ported in M1 (C# name in brackets when different): InstantAlphaTests ×4; AdjustColorTests ×7;
GeometryTests ×4 [ZoomStepsTable]; testMarkupFlattenDrawsPixels; ImageCanvasTests ×4 (pasted picture decoded by a
raw in-memory test codec instead of ImageIO PNG); LassoWhitePointTests ×3; testOrientationDetectionAndComposition
(orientation detect/compose part).

Swift tests not ported yet:
| Swift test | Milestone |
|---|---|
| testPNGRoundTripKeepsAlphaAndJPEGFlattens, testOrientedJPEGHasOpaqueEdges, testCopyLosslesslyDropsGPSAndKeepsPixels, the copyLosslessly half of testOrientationDetectionAndComposition, testPastedImageShapeRendersIntoFlattenedImage with real PNG data | M2 |
| testImagesToPDFUsesDPI, testRedactionRemovesOnlyCoveredText | M5 |

### M2 — Image codecs (done 2026-11-23)
Verified on the PC: `dotnet test OpenPreview.sln` → PreviewCore.Tests 83 passed, OpenPreview.Imaging.Tests 47 passed,
0 failed, 0 skipped. `dotnet build OpenPreview.sln` → 0 warnings, 0 errors. App launch check (unchanged app): window
"OpenPreview", Responding=True, closed with exit code 0. The app does not use the codec yet (M3).
- Swift ports: testPNGRoundTripKeepsAlphaAndJPEGFlattens, testOrientedJPEGHasOpaqueEdges,
  testCopyLosslesslyDropsGPSAndKeepsPixels, copyLosslessly half of testOrientationDetectionAndComposition,
  testPastedImageShapeRendersIntoFlattenedImage (real PNG).
- Acceptance: exact round trip PNG/TIFF/BMP (alpha incl.), GIF for few colours, JPEG close; JPEG flattens on white;
  GPS removal keeps pixels bit-identical (JPEG, PNG, TIFF, HEIC, fixture) and same size where in place; JPEG rotation
  changes only the tag (size within 300 bytes, pixels = rotation of the original); multi-page TIFF round trip.
- Also: metadata write+read (TIFF/EXIF/GPS/IPTC keywords, DPI) for JPEG/PNG/TIFF, HEIC EXIF, animated GIF (delays,
  loop count, transparency), GIF compositing with offsets/disposal 2/3, ICC profiles converted to sRGB (JPEG/PNG),
  WebP EXIF/XMP in-place edits, missing-codec messages, export list order.
- Codecs on this PC: BMP, GIF, ICO, JPEG, PNG, TIFF, DNG, JPEG XR, DDS, HEIF/AVIF, WebP, Raw, JPEG XL decoders;
  BMP, GIF, JPEG, PNG, TIFF, JPEG XR, DDS, HEIF, JPEG XL encoders. Export list: HEIC, JPEG, PNG, TIFF, GIF, BMP
  (Preview's order; JPEG XL not offered because Preview can't write it; PDF comes with M5).

Observed WIC facts (Windows 11, this PC): PNG eXIf not exposed (shows as unknown block); GIF graphic control
extension must be set before WriteSource; HEIF encoder stores /heifProps/Orientation as an irot box and drops EXIF 274;
HEIF decoder applies irot itself and reports orientation 1 (so no EXIF orientation is applied to HEIF); HEIF fast
metadata encoder fails with 0x88982F81; HEIF decodes to a 10-bit format (Depth taken from the pixi box).

Inferred (not verified against Preview/ImageIO): DPI rounding of metric values (within 0.05 → integer), JFIF density
before EXIF resolution, TIFF written uncompressed unless {TIFF} Compression says otherwise, GIF frames returned
composited (disposal 2 clears to transparent), GIF delay clamp (≤ 10 ms → 100 ms), GIF encode (median-cut palette,
error diffusion, alpha < 50 % transparent, disposal 2 for animations), EXIF orientation applied for WebP, IPTC without
charset read as UTF-8 else Latin-1, ProfileName "sRGB IEC61966-2.1" for EXIF colour space 1 without a profile.

## Known problems / open items
- HEIC/HEIF rotate/flip is not lossless (rewriting irot/imir not implemented): `CopyLosslessly` throws; the app must
  re-encode. Preview rewrites the orientation losslessly. Needs a real iPhone HEIC to check irot + EXIF handling.
- PNG/TIFF/BMP/GIF orientation changes re-encode at 8 bits (lossless only for 8-bit sRGB sources).
- PNG keywords are not written (PNG has no IPTC block; what ImageIO does is unknown). HEIC IPTC not written.
- Re-encoding drops XMP, maker notes and other unmodelled metadata (only the property dictionary is written).
- CMYK without a profile is converted naively by WIC; PNG gAMA/cHRM ignored; APNG shows the first frame only.
- WIC JPEG quality scale differs from ImageIO's, so the same slider value gives other file sizes.
- MSIX packaging not exercised yet (see Decisions).
- Colour cross-check against macOS renders pending (needs the Mac, see M1).
- `RGBABuffer` is 8-bit sRGB: 16-bit and wide-gamut images lose precision/gamut; Assign Profile not ported (needs a
  colour-managed buffer). Decide in M2 (WIC can decode to 16-bit and convert profiles) / M4.
- Remove Background not ported (Vision has no Windows equivalent): decide in M3 (ONNX only if the user agrees).
- Software canvas draws no text (markup text/speech bubbles render without text when flattened in PreviewCore);
  the M3 Direct2D context must provide it.
- Loupe and other clipped image draws in the software canvas sample the whole canvas (correct but slow on large images);
  optimise with clip bounds if it shows in M3.
- Colour filters use per-pixel delegates; fine for proxies, may need vectorising for full-resolution export (M4).
