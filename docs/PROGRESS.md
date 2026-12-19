# Windows port — progress

Plan: `docs/WINDOWS_PLAN.md`. Update this file at the end of every milestone, then commit `M<n>: <summary>`.

## Milestones
- [x] M0 — Environment and skeleton
- [x] M1 — PreviewCore port (algorithms + tests) — colour cross-check against macOS renders pending (needs the Mac)
- [x] M2 — Image codecs (WIC)
- [x] M3 — Image window — checks for the user pending (signature pad, display scaling, touchpad)
- [x] M4 — Panels — live mouse/keyboard click-through pending (the PC was locked; see the M4 log)
- [x] M5 — PDF engine (MuPDF) — checks for the user pending (see the M5 log)
- [x] M6 — PDF window — live mouse/keyboard checks for the user pending (see the M6 log)
- [x] M7 — Sidebar, documents, grouping, menus — live mouse/keyboard checks for the user pending (see the M7 log)
- [x] M8 — Spacebar preview (OpenPreview.Peek) — checks for the user pending (see the M8 log)
- [-] M9 — Explorer integration — skipped at the user's request (2026-11-29, see Decisions)
- [x] M10 — Packaging — per-user installer; checks for the user pending (see the M10 log)
- [ ] M11 — Parity pass

## Next step
1. M11: parity pass (`docs/WINDOWS_PLAN.md`).
2. Open user checks in the M3–M10 logs ("Checks for the user"), and the Remove Background decision (ONNX model or leave it
   hidden).
3. Android port: planned in `docs/ANDROID_PLAN.md` (2026-12-19, not started). Its "Open decisions" come before A0.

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
| 2026-11-25 | New projects `OpenPreview.Editing` (net10.0, no UI: `ImageDocument`, `UndoManager`, `ImageEditor`, `Viewport`, `ToolState`, `Prefs`, `SignatureStore`) and `OpenPreview.Editing.Tests` | Ports `ImageDocument.swift` and the logic of the image canvas view so editing behaviour is unit-tested without UI. The app only draws and forwards input (`ICanvasHost`). |
| 2026-11-25 | Canvas drawn with Win2D (`Microsoft.Graphics.Win2D` 1.4.0, nuget.org) `CanvasControl`; works unpackaged | Plan allows it. Images larger than the GPU's maximum bitmap are split into tiles composed 1:1 in a command list and scaled once (no seams). Text on screen and in saved files comes from `Win2DTextRasterizer`. |
| 2026-11-25 | Own viewport with scroll bars instead of `ScrollViewer` | Zoom table, sticky fit, zoom about the cursor and image/view mapping are ported 1:1 from the macOS view. |
| 2026-11-25 | Settings in `%LOCALAPPDATA%\OpenPreview\settings.json` (atomic write, corrupt file gives defaults), behind `ISettingsStore`; signatures stored there | The unpackaged app has no ApplicationData. Key names follow the macOS port. |
| 2026-11-25 | Window: WinUI `TitleBar` (name as title, "W × H" as subtitle, toolbar in the title bar), menu bar below it | Windows has no global menu bar; the title-bar toolbar mirrors Preview's unified toolbar. |
| 2026-11-25 | `IImageCodec.FileOrientation` (default member) added to PreviewCore | `ImageDocument` needs the stored EXIF orientation to rotate JPEGs losslessly, as on macOS. |
| 2026-11-25 | Interim until M7: unsaved-changes prompt on close (Save / Don't Save / Cancel), Save As dialog, PageUp/PageDown/Home/End switch frames | Preview autosaves (versions) and has a Go menu; both come with M7. |
| 2026-11-25 | Remove Background hidden | Windows has no Vision foreground-mask API; the plan allows an ONNX model only with the user's OK (not given yet). |
| 2026-11-25 | Snapshot harness: `OpenPreview.exe --snapshot <dir> <file>... [--do <action>]... [--size w,h]` | Drives the real window and editor (commands, drags, clicks, keys, typing, wheel, tools, save), captures window and canvas PNGs and a state log `snapshot.txt`. In-memory settings. Test aid only. |
| 2026-11-27 | Panel logic in `OpenPreview.Editing` (`AdjustSizeModel`, `AdjustColorModel` + `AdjustmentSession`, `InspectorModel`, `ByteSize`) and `PreviewCore.ColorProfiles`; the WinUI panels only show and forward | Same split as M3: the behaviour is unit-tested without UI. |
| 2026-11-27 | Adjust Color and Inspector are floating tool windows (`PanelWindow`): kept above the app's windows, hidden while another app is in front and shown again when it returns, closing only hides; both follow the active image window | NSPanel isFloatingPanel + hidesOnDeactivate in the macOS port. Settings is a normal window. |
| 2026-11-27 | Live colour preview: images over 2 MP show an adjusted copy at screen size (long side a power of two, 512–2048) while the full image is adjusted in the background | Core Image renders on the GPU on macOS; our filters are CPU. Threshold and sizes inferred. |
| 2026-11-27 | Export As…: an options sheet (format, quality for lossy formats) and then the Windows save dialog | The system save dialog cannot host ImageKit-like controls. Default quality: the file's stored quality, else 0.85 (inferred, as Save). Export as PDF… waits for M5. |
| 2026-11-27 | Assign Profile offers the macOS port's fixed list; the values are reinterpreted in that space and converted into the sRGB buffer; labels say "Color Profile" | Windows has no ColorSync; the buffer is 8-bit sRGB (see Known problems). |
| 2026-11-27 | Show Location Info opens OpenStreetMap in the browser | Preview opens Maps; Windows has no maps app any more (inferred substitute). |
| 2026-11-27 | Settings in the File menu (Ctrl+,), panes General and Images; PDF pane with M6 | Windows has no app menu. |
| 2026-11-27 | Clipboard: Copy puts "PNG" (with alpha) and CF_DIB (32-bit, on white). Paste reads PNG, then the DIB variant the source placed first (CF_DIB or CF_DIBV5), then copied image files (CF_HDROP). DIB conversion lives in `OpenPreview.Imaging.ClipboardImage` (unit-tested) | PNG is what Preview puts on the pasteboard; CF_DIB is what most Windows apps read. A CF_DIBV5 synthesized by Windows can lose the alpha of the source's own CF_DIB, so the listed-first variant wins. |
| 2026-11-29 | MuPDF 1.28.6, built from the official source with Visual Studio 2022 Build Tools; static libraries linked with a small C shim (`windows/native/shim/opdf.c`) into `openpreview_mupdf.dll` (static C runtime, no OCR or barcodes) | User's choice. MuPDF reports errors with longjmp, which must not cross into .NET; the static runtime avoids the VC++ redistributable. AGPL accepted (WINDOWS_PORT.md). |
| 2026-11-29 | One MuPDF thread; documents are read fully into memory; coordinates are PDF user space as in PDFKit; annotations are addressed by object number | An fz_context is not thread-safe; the file can be replaced while open; ported code stays 1:1. |
| 2026-11-29 | Every save writes a copy and applies redactions to it; the open document keeps content and marks | PDFKit's writer does this on every save in the macOS port (the plan said "on close and on export"). Marks stay reversible until the document closes. |
| 2026-11-29 | Saving keeps a file's existing encryption unchanged | The macOS port re-encrypts with the typed password as both user and owner password; keeping the original loses nothing. |
| 2026-11-29 | Undo of pages and annotations is app-level: removed objects stay in memory and are put back; no MuPDF journal | Mirrors `PDFContainer`'s undo methods. |
| 2026-11-29 | PDF export of images is `OpenPreview.Pdf.PdfExportCodec`, wrapping the WIC codec; pixels are stored losslessly | ImageIO writes PDF on macOS, WIC cannot. Photo PDFs may be larger than Preview's (not compared). |
| 2026-11-29 | PDF view logic is in `OpenPreview.Editing/Pdf` (document model, editor, viewport, text index, detectors); `PdfView` only draws and forwards input | Same split as M3. |
| 2026-11-29 | Data detectors are regular expressions (links, mail, phone, dates); printing is `PrintDlgW` + GDI bitmaps | Windows has no NSDataDetector; the classic print dialog works unpackaged. |
| 2026-11-29 | Files opened together share one window (one view per document, kept while in the group); logic in `DocumentGroup`, `SidebarRows`, `VersionStore` (`OpenPreview.Editing`) | As Preview and the macOS port; testable without UI. |
| 2026-11-29 | Autosave into the file (15 s after the last change and on close), with a copy kept for Revert to Saved…; Settings › General "Ask to keep changes when closing documents" turns it off | The plan: follow Preview. The setting mirrors macOS and gives Windows users the usual prompt. |
| 2026-11-29 | Spacebar helper logic in `OpenPreview.Editing/Peek` (tested); `OpenPreview.Peek` is an unpackaged WinUI 3 exe with the watcher (hotkey, WinEvents, tray) on its own thread | A slow preview can never delay releasing Space. |
| 2026-11-29 | "File list has focus" = DirectUIHWND or SysListView32 directly in SHELLDLL_DefView, no caret, no menu (observed on 26300); UI Automation is checked again at the press | Cheaper and stricter than UIA alone; unknown focus means the key is not taken. |
| 2026-11-29 | Type-to-select: while the file list has focus, raw input (not a hook) records only the time of the last character key; a Space within 1 s goes to Explorer | RegisterHotKey alone would eat the space in "my file". Goes beyond the plan's design: the user can ask to drop it. |
| 2026-11-29 | No open or close animation: the preview window is cloaked until drawn and disappears on close | Resizing the WinUI window every frame showed black areas (the user's recording); the user allowed removing it. |
| 2026-11-29 | No own preview handler or thumbnail provider (M9 skipped, user's decision); the installer brings PowerToys and the HEIF/HEVC extensions instead | On this PC PowerToys already gives PDF preview and thumbnails and Windows gives HEIC thumbnails. Our HEIC decoding is the same Windows codec, so M9 would add nothing without it. |
| 2026-11-29 | Packaging is a per-user installer in PowerShell (`windows/installer`), not an MSIX | An MSIX needs a certificate trusted machine-wide (administrator) or Developer Mode; this needs neither, and the helper's Run entry and the file associations work as they are. |
| 2026-12-19 | The project lives in a private GitHub repository (remote `origin`, branch `main`); every commit is pushed | The user's request. Keep it private: `reference/` holds Apple-derived listings (disassembly, class-dump headers), and two of them contain a temp path with a user name. Clean that up before ever making the repository public. |
| 2026-12-19 | Tabs: a tab is one member of the window's `DocumentGroup` (one document), not a window. The strip (`TabView`) is a row of its own under the menu bar and appears with the second document | Reuses M7 (one view per document, sidebar, autosave of every member, Go menu, `PrepareCloseAsync`). Preview's own tabs are whole windows (AppKit), but how they behave is not in `reference/`: inferred. A strip inside the TitleBar control would need hand-made drag regions and would push the title and subtitle out; a row below the toolbar is where macOS puts its tab bar, leaves `TitleBarFit` untouched and costs 40 px only while two or more documents are open. |
| 2026-12-19 | Keys: Ctrl+W = Close Tab (the old Close Selected), Close Window moves to Ctrl+Shift+W; Ctrl+T = New Tab…, Ctrl+Tab / Ctrl+Shift+Tab, Ctrl+F4 = Close Tab | Edge/Notepad/Terminal habits. With one document Close Tab closes the window. The TabView's own Ctrl+Tab, Ctrl+Shift+Tab and Ctrl+F4 accelerators are removed so every key has one handler. |
| 2026-12-19 | Settings › General "Open documents in tabs", on by default. Open (dialog, Recent, Open with) adds tabs to the window it is used in; a second launch of OpenPreview (Explorer, the spacebar helper) hands its files to the running one (`SingleInstance`: named mutex, current-user named pipe) which adds them to the window used last. Off: windows as before. "Open each file in its own window" (Images) still wins. A file that is already open is shown, not opened twice | Tabs were asked for and it is what Notepad, Terminal and Edge do; one click turns it off. Two copies of one file would autosave over each other. |
| 2026-12-19 | Version numbers: `OpenPreviewVersion` (1.1.0, `windows/Directory.Build.props`) plus a build number (the git commit count) and the commit. File version `1.1.0.18`, product version `1.1.0+18.16a136b`, `.modified` added when files under `windows/src` differ from that commit. Shown in Settings › About (reached from Help › About OpenPreview), the exe's Details tab, Settings › Apps and the installer's text | The user opened the installed copy (without tabs) instead of the new build and nothing told them apart: every build said 1.0.0, the SDK default. The middle number goes up for a feature, the last for a fix; build and commit follow on their own. An About pane in Settings and a Help menu are Windows conventions (macOS keeps About in the application menu): inferred, not Preview behaviour. |

## Toolchain (checked 2026-11-23; C++ added 2026-11-29)
| Item | State |
|---|---|
| .NET SDK | 10.0.404 (installed with `winget install Microsoft.DotNet.SDK.10`). Runtimes 8.0.x and 10.0.15 present |
| Windows App SDK | NuGet `Microsoft.WindowsAppSDK` 2.7.0, `Microsoft.Windows.SDK.BuildTools` 10.0.28000.2957 |
| Win2D | NuGet `Microsoft.Graphics.Win2D` 1.4.0 (M3) |
| Visual Studio | 2022 Build Tools 17.14 (winget `Microsoft.VisualStudio.2022.BuildTools`: C++ workload + ARM64 tools): MSVC 14.44, Windows SDK 10.0.26100 |
| MuPDF | 1.28.6 source, downloaded by `native\build.ps1` (SHA-256 checked) into `windows/native/build/` (git-ignored) |
| Developer Mode | Off. Not needed: the installer is not an MSIX |
| Git | 2.56 |
| Machine | Windows 11 Pro 10.0.26300, x64 |

## How to build, test and run
```powershell
cd windows
powershell -ExecutionPolicy Bypass -File native\build.ps1 -Arch x64,ARM64  # once, and after changing native\shim
dotnet build OpenPreview.sln
dotnet test OpenPreview.sln
.\src\OpenPreview.App\bin\x64\Debug\net10.0-windows10.0.22621.0\OpenPreview.exe
```
ARM64: `dotnet build src\OpenPreview.App\OpenPreview.App.csproj -p:Platform=ARM64`.
Installer: `powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1 -Deps <folder with the HEIF/HEVC
packages>` writes `dist\OpenPreview-Setup` (git-ignored); double-click its `Setup.cmd`. Quit the development helper first.
The build script ends with the version it packed, `Setup.cmd` says which version it replaces; the installed one is under
Settings › Apps and in Help › About OpenPreview. Build the installer from a clean, committed tree: it then has no `.modified`.
Spacebar helper: `.\src\OpenPreview.Peek\bin\x64\Debug\net10.0-windows10.0.22621.0\OpenPreview.Peek.exe` (tray icon);
`--quit` ends it, `--log <file>` records its decisions, `--snapshot <dir> <file>... [--do key:Right] [--do cmd:ZoomIn]`
shows the preview window for files without Explorer and captures it.
Snapshot run (test aid): `OpenPreview.exe --snapshot <out-dir> <file> --do drag:10,10,200,150 --do cropToSelection`;
actions are listed in `SnapshotRun.cs`. Writes `<n>-<file>-window.png`, `<n>-<file>-canvas.png` and `snapshot.txt`.
Panels and dialogs (M4): `--do adjust:Exposure=0.8`, `--do inspector:Keywords`, `--do settings:Images`, `--do command:showAdjustSize`
(runs a command without waiting), then `--do ui:set:combo:0=640 × 480`, `--do ui:set:text:2=300@inspector`, `--do ui:press:PrimaryButton`
(controls of the open dialog, or of a panel with `@color`/`@inspector`/`@settings`, set through the visual tree and UI
Automation) and `--do ui:capture:<file>.png` (the dialog or panel rendered with RenderTargetBitmap; window captures of the
Mica panels come out black). Each action line also gives its time and the time of the last display image.
PDF actions (coordinates in page points, origin bottom-left): `pdfdrag`, `pdfclick`, `pdfhover`, `pdfwheel`, `pdfpage`,
`pdfmode`, `pdfzoom`, `pdfkey`, `pdfsearch`, `pdfmarkup`, `pdfendtext`, `pdfsave`.
Tabs: `--group` opens the files as tabs of one window; `tabs` (strip, selection, Window menu, setting), `tab:<n>`, `closetab:<n>`,
`newtab:<path>[|<path>]`, `open:<path>` (as the Open dialog: goes by the settings), `dragtab:<from>,<to>`, `forward:<path>`
(what a second launch does), `wait:<seconds>`, and the commands `showNextTab`, `showPreviousTab`, `moveTabToNewWindow`,
`mergeAllWindows`, `closeSelected`; `titlebar` as before. `--instance <name>` gives a run a private single-instance name: start the
run with it and a `wait:` action, then start `OpenPreview.exe --instance <name> <files>` meanwhile to see a second launch hand over.
Use Windows-style paths (`C:/...`) inside `--do` values; bash only converts whole arguments.

## Layout
| Path | What |
|---|---|
| `windows/OpenPreview.sln` | Solution |
| `windows/src/PreviewCore` | Ported algorithms (net10.0, no UI) |
| `windows/src/OpenPreview.Pdf` | MuPDF wrapper: `PdfDocument` (pages, text, search, annotations, save, redaction), `PdfTools`, `PdfExportCodec` |
| `windows/native` | `build.ps1` (MuPDF + shim into `build/out/<arch>/openpreview_mupdf.dll`), `shim/opdf.c`, MSBuild targets that copy the DLL |
| `windows/src/OpenPreview.App` | WinUI 3 app, exe name `OpenPreview.exe`: `DocumentWindow` (toolbar, menus, commands; `.Group.cs` documents, `.Tabs.cs` tabs, `.TitleBar.cs` title-bar fitting), `Views/` (ImageView canvas, MarkupBar, dialogs, icons; panels `PanelWindow`, `AdjustColorPanel`, `InspectorPanel`, `SettingsWindow`, `PanelDialogs` for Adjust Size, Assign Profile, Export), `Rendering/` (Win2D drawing context, tiles, text), `Services/` (clipboard, share), `SnapshotRun` |
| `windows/src/OpenPreview.Editing` | Editor model (document, undo, selection and markup editing, viewport, settings, signatures; net10.0, no UI) |
| `windows/src/OpenPreview.Peek` | Spacebar helper (M8): `Host/` (watcher, hotkey, tray), `Shell/` (Explorer selection, UIA, Open with, preview handlers), `Views/` (preview window and content views) |
| `windows/src/OpenPreview.ShellExt` | Empty (M9 skipped) |
| `windows/installer` | `build-installer.ps1`, `Setup.cmd`, `install.ps1`, `uninstall.ps1`, `common.ps1` |
| `windows/Directory.Build.props`, `windows/StampVersion.targets` | Settings shared by every project, including the version number; the targets stamp build number and commit into the app and the helper (`AppVersion` in `OpenPreview.Editing` reads them back) |
| `windows/assets` | App icon and the script that draws it |
| `windows/src/OpenPreview.Imaging` | WIC codec (`WicImageCodec`), formats/export list, lossless edits, clipboard DIB conversion (`ClipboardImage`) |
| `windows/tests/PreviewCore.Tests` | xUnit tests; fixtures are copied to the output dir under `Fixtures/` |
| `windows/tests/OpenPreview.Imaging.Tests` | Codec tests (WIC, needs Windows) |
| `windows/tests/OpenPreview.Editing.Tests` | Editor tests (document tests use the WIC codec, so Windows TFM) |
| `windows/tests/OpenPreview.Pdf.Tests` | PDF engine tests (need the native DLL) |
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

### M3 — Image window (done 2026-11-25, checks for the user pending)
Verified on the PC:
- `dotnet test OpenPreview.sln -p:Platform=x64` → PreviewCore.Tests 83, OpenPreview.Imaging.Tests 47,
  OpenPreview.Editing.Tests 108 passed; 0 failed, 0 skipped. `dotnet build OpenPreview.sln -p:Platform=x64` → 0 warnings,
  0 errors. App for ARM64: built, 0 warnings (not run, no device).
- Unit tests: every Swift test is already ported (M1/M2) except the two PDF tests (M5); none covers the window. The 108
  tests are new, written before the code from `ImageContent.swift`/`ImageDocument.swift`: selection gestures (rect,
  ellipse, Shift, pixel alignment, clamping, handles, move, nudge 1/10 px), Instant Alpha, lasso/Smart Lasso, markup
  create/select/move/resize/restyle/inline text/sketch/signature/paste, crop/delete/invert/rotate/flip, undo/redo and
  undo names, viewport (fit never enlarges, zoom table, sticky fit, zoom about a point, scroll limits), save/save
  as/export, lossless JPEG rotation, change count, settings and signature persistence.
- Snapshot harness (real window, Win2D drawing, captured with PrintWindow) on the fixtures and generated images: fit and
  centring, checkerboard, all shapes and text, selection move/ants/handles/"W × H" label, Instant Alpha overlay, lasso
  mask, loupe, multi-page TIFF subtitle "i of n · W × H", rotate/crop/undo/redo/zoom, signature/sketch/paste, saved PNG
  with flattened markup, JPEG rotation saved losslessly (size unchanged), 9000 × 6000 image (tiles, no seam, zoom to
  selection).
- Live input on the running app (mouse and keyboard): drag selection, Delete, Edit menu states and titles ("Undo
  Delete"), undo/redo from the menu and Ctrl+Z/Ctrl+Y, Markup toolbar toggle (canvas refits), Shapes menu → Arrow drag,
  Text tool inline editing + Escape, Zoom In button, wheel scroll, Ctrl+wheel zoom about the cursor, Ctrl+S save,
  Ctrl+R then Ctrl+W → save prompt → Save (JPEG rotated losslessly, reopened as 1200 × 800).
- Bugs found that way and fixed: title kept "— Edited" one step late after undo/redo; Ctrl+W closed an edited window
  without asking; seam between GPU tiles on very large images.

Clipboard and Share (2026-11-27, follow-up to M3; the user's clipboard was saved before and put back after):
- `dotnet test OpenPreview.sln -p:Platform=x64` → PreviewCore.Tests 83, OpenPreview.Imaging.Tests 62 (15 new in
  `ClipboardImageTests`, written before the code), OpenPreview.Editing.Tests 108 passed; 0 failed, 0 skipped. Build 0 warnings.
- Copy (snapshot runs + clipboard dump): rectangle on `transparent.png` → PNG identical to the source crop incl. alpha,
  CF_DIB and the synthesized CF_DIBV5 equal to the crop on white (max difference 0); ellipse → transparent corners in the
  PNG, white in the DIB; Cut → clipboard has the picture, undo name "Delete" (as the macOS port: copy + delete).
  Read back through other apps' frameworks: WinForms `GetImage` and WPF `GetImage` get the DIB, WinForms
  `GetData("PNG")` gets alpha, WinRT `GetBitmapAsync` gets the DIB.
- Paste (snapshot runs, composite compared with the source): exact (max 0) from PNG, 32-bit CF_DIB with alpha, top-down
  DIB, CF_DIBV5 with an alpha mask, WinRT `DataPackage.SetBitmap`, copied file (CF_HDROP, and WinRT `SetStorageItems`).
  Opaque as expected from 24-bit DIB, 24-bit DIB with a colour table, 32-bit DIB with all-zero alpha, WPF `SetImage`
  (WPF's own DIB is already opaque). WinForms `SetImage`: max 47 at a few edge pixels (WinForms' own conversion).
  Text only: Paste disabled, beep. PNG cut after its header: nothing pasted, no crash.
- Live on the running app (mouse/keyboard via computer use): Edit ▸ Paste disabled with text on the clipboard; a PNG put
  on the clipboard while OpenPreview stayed in front → Ctrl+V pasted it at once. Share button → Windows share sheet with
  the file: unedited → the original file (32.9 KB); edited → a temporary copy showing the edits.
- Bugs found and fixed: Paste preferred the CF_DIBV5 that Windows synthesizes, which lost alpha detail (WinRT source:
  max error 204 → 0); 24/32-bit DIBs with a colour table were read from the wrong offset; Paste and Ctrl+V stayed
  disabled when the clipboard changed while the window was active (now `ClipboardWatcher`, WM_CLIPBOARDUPDATE);
  a COM error from damaged clipboard data is caught; temporary share copies are deleted after a day (were never deleted).
- Not run: real Paint, Word and File Explorer (access declined); their clipboard formats were reproduced instead.
- Inferred: CF_DIB flattened on white; a 32-bit DIB whose alpha bytes are all zero is opaque; copied image files are
  pasted (first one that decodes); temporary share copies kept for a day.

Checks for the user (not run by me):
- Tools ▸ Annotate ▸ Signature ▸ Create Signature…: draw with mouse/pen, Done, place it (the scripted run only added a
  stored signature).
- Display scaling 150 %/200 %: 1 image pixel = 1 DIP at 100 %, drawing crisp, handles and cursors in place.
- Precision touchpad pinch (expected to arrive as Ctrl+wheel; not verified). Touch-screen pinch is not implemented.

Inferred (marked in the code): Zoom to Selection centres the selection; macOS font → Windows font substitutes; move
cursor instead of open/closed hand; markup clipped to the image on screen; CF_DIB flattened on white; canvas background
#202020 dark / #F3F3F3 light; text lines that don't fit are not drawn (like CTFrame); Ctrl+wheel 1.2× per notch and
wheel scroll 0.5 DIP per delta unit; best write type PNG when the image has alpha, else JPEG; double-click time and
distance from the Windows settings.

Inherited from the macOS port (kept for parity): selecting a pasted image syncs line width 0 into the tool settings, so
the next shapes are drawn without an outline until the width is changed.

### M4 — Panels (done 2026-11-27, live click-through pending)
Adjust Color (histogram with levels knobs, nine sliders, white point dropper, Auto Levels, Reset All), Adjust Size,
Inspector (General Info, More Info with sub-tabs and GPS actions, Keywords, Annotations), Assign Profile, Export As…,
Settings (General: window background + Reset; Images: 100 % scale, how files open), Show Location Info. Signatures were
done in M3. The Markup bar's Adjust Color / Adjust Size buttons now work.

Verified on the PC:
- `dotnet test OpenPreview.sln -p:Platform=x64` → PreviewCore.Tests 89, OpenPreview.Imaging.Tests 62, OpenPreview.Editing.Tests
  149 passed; 0 failed, 0 skipped. Build x64 0 warnings, 0 errors; app for ARM64 0 warnings (built, not run).
- New tests, written before the code (no Swift tests exist for the panels): AdjustSizeTests 16 (presets, units,
  resolution, resample off, resulting size, alternate size, byte sizes), AdjustColorPanelTests 11 (rows and transformers,
  2.2 levels knobs, one undo step per drag, Levels/Auto Levels/Reset All/White Balance undo names, histogram),
  InspectorTests 14 (General rows, type names, More Info groups, keywords with undo names and duplicates, location,
  annotations), AssignProfileTests 6 (sRGB identity, P3/Adobe/ROMM/BT.709/Generic RGB conversions, grey-only grey profile).
- Scripted runs of the real app (snapshot harness; panels driven through their own code, dialogs and panel controls
  through the visual tree and UI Automation, captures rendered from XAML and checked by eye):
  - Adjust Color: slider changes update the image and make one undo step named after the slider; Auto Levels, Reset All;
    white point dropper armed by the panel button and taken by a canvas click ("White Balance Change"); the saved PNG
    carries the adjustments (mean red 154 → 194 with Exposure 0.8).
  - Live preview on a 9000 × 6000 image: the first change builds the reduced copies (~0.8 s once), then a slider step
    takes 4 ms plus 8–12 ms to draw; the full-resolution image follows in the background.
  - Adjust Size dialog: preset 640 × 480 → 320 × 480 ("Size Change"); Resample off + 300 pixels/inch → "Resolution Change",
    300 dpi kept through PNG save and reopen.
  - Assign Profile dialog: Display P3 and Adobe RGB (1998) → "Assign Profile", shown in the Inspector.
  - Inspector: General Info with the user's number and date formats, More Info sub-tabs General/TIFF/GPS/IPTC/JFIF,
    Keywords added through the + button and the row's text box, duplicate alert "Keyword “harbour” already exists.",
    keywords kept through JPEG save and reopen, Remove Location Info kept through save.
  - Export: options sheet (no quality for PNG, slider for JPEG); JPEG at 0.2 → 16.8 KB, at 0.95 → 38.7 KB; PNG and TIFF
    written; the document stays unedited.
  - Settings: both panes render; "Size on screen equals size on printout" shows a 300 dpi image at printed size.
- Bugs found that way and fixed: Adjust Size reacted to its own field updates (WinUI raises TextChanged later), so a preset
  fell back to Custom and the resolution drifted to 72.07; a new keyword row did not get focus; the first slider step on a
  54 MP image took ~1.5 s (histogram reduction now cached, preview sized to the screen); Reset All during a pending slider
  commit.

Checks for the user (not run by me; the PC was locked while I worked):
- With the mouse: drag Adjust Color sliders and the histogram knobs (one undo step per drag, Ctrl+Z from the panel), click
  the dropper and then the image; keyboard on the histogram (arrows, Tab between knobs).
- Settings › General: pick a window background colour, then Reset.
- File › Export As…: choose JPEG and a quality, save through the Windows dialog, open the result.
- Switch to another app and back: the panels hide and come back; Ctrl+I toggles the Inspector.
- Inspector Keywords: double-click or F2 to rename, Enter/Escape, − to remove; More Info › GPS › Show in Maps.

Inferred (marked in the code): the 2 MP live-preview threshold and proxy sizes; default export quality 0.85; panel
placement beside the image window on first show; Assign Profile primaries and transfer functions from the standards (how
ColorSync renders them was not observed); keyword undo names on rename-to-empty ("Rename Keyword", as the macOS port);
file sizes in Windows units (1024, three digits, as Explorer) and dates in the short date + time format of the user's
locale; OpenStreetMap for Show Location Info; the histogram's Tab leaving after the last knob (Preview cycles).

### M5 — PDF engine (done 2026-11-29)
`OpenPreview.Pdf` wraps MuPDF 1.28.6: open from memory (passwords, permissions), render pages and tiles, text and
character boxes, case- and diacritic-insensitive search, outline, links, /Info, annotations (read, add, change, delete,
restore: highlight, underline, strike through, square, circle, line/arrow, ink, free text, note, redaction), page
operations (remove/restore, move, rotate, insert blank, image, or pages of another PDF with their annotations), save with
encryption and redaction. The app now writes PDF from images: Export as PDF…, and PDF in Export As… and Save As….

Verified on the PC:
- `native\build.ps1 -Arch x64,ARM64`: both DLLs built (about 40 MB each; machine types checked with dumpbin; the x64 one
  needs only ADVAPI32 and KERNEL32).
- `dotnet test OpenPreview.sln`: PreviewCore.Tests 89, OpenPreview.Imaging.Tests 62, OpenPreview.Editing.Tests 149,
  OpenPreview.Pdf.Tests 41 passed; 0 failed, 0 skipped (PDF tests also 5 runs in a row). Build x64 0 warnings, 0 errors;
  app for ARM64 0 warnings (built, not run).
- PDF tests: ports of `testImagesToPDFUsesDPI` and `testRedactionRemovesOnlyCoveredText`; search counts on `sample.pdf`
  (counted separately from its content streams); annotation, page and encryption round-trips. This time they were written
  after the wrapper, not before it.
- Real app (snapshot harness): exported the 3-frame TIFF to PDF (3 pages of 400 × 300 pt, colours match the frames); the
  Export dialog offers PDF, without a quality slider.
- By eye: a page with every annotation kind, rendered before and after saving (redaction black on screen, grey with a
  cross in the saved file).

Checks for the user:
- File › Export as PDF…: save through the Windows dialog and open the result in Edge or Acrobat.
- On the Mac, search `sample.pdf` for "fox" in Preview: 120 matches mean it finds text hidden by clipping (as this port
  does); 116 mean it does not.
- On the Mac, redact with a box that only grazes the next line, and one that partly covers a drawing or a picture; save
  and note what Preview removed.

Inferred (marked in the code or only here):
- Redaction (MuPDF `pdf_redact_page`): every character whose box (font ascender to descender, shrunk 10 %) overlaps a
  mark is removed, so a box grazing the next line removes that line's characters too; covered image pixels become white;
  a drawing is removed only when fully inside a mark (a partly covered one stays in the file, hidden under the mark);
  annotations, links and form fields touching a mark are removed.
- Search includes text hidden by a clipping path. New protection is AES-256. Free text is limited to Helvetica, Times and
  Courier (MuPDF writes appearances for the standard fonts).

### M6 — PDF window (done 2026-11-29, live checks for the user pending)
Continuous, single and two-page layout, zoom, text and automatic selection, marquee with handles, markup tools that make
real annotations, notes, highlight colour menu, bookmarks, links, data detectors, forms, search, print, annotation
copy/paste/duplicate, page rotate/insert/delete, magnifier, PDF pane of Settings, PDF tabs of the Inspector.

Verified on the PC:
- `dotnet build OpenPreview.sln -p:Platform=x64`: 0 warnings, 0 errors. `dotnet test`: PreviewCore.Tests 89,
  OpenPreview.Editing.Tests 239, OpenPreview.Pdf.Tests 53, OpenPreview.Imaging.Tests 62 passed; 0 failed, 0 skipped.
- ARM64 native DLL and app rebuilt (not run, no device).
- Scripted runs of the real app (snapshot harness, screenshots checked by eye): open `sample.pdf`; highlight a selection;
  rectangle, arrow, note, text box, redaction mark; search "fox" (120 hits); save and reopen (annotations kept, no author
  written); two-page mode, rotate, insert blank page, bookmark ribbon, marquee copy, Inspector, Settings › PDF; fill a
  text field and a checkbox in a small form and save.
- The saved file rendered with Windows' own PDF engine (`Windows.Data.Pdf`, not MuPDF): annotations visible, redacted
  text gone.

Not run: mouse and keyboard input on the PDF view, the Print dialog, the highlight colour menu, the data detector menu,
the note editor's look, Edge/Acrobat.

Checks for the user:
- Drag to select text, scroll, Ctrl+wheel zoom, Ctrl+C / Ctrl+A, arrows and Page Up/Down.
- Highlight button menu: each colour, underline, strike through. Add a note and edit it; drag and resize a shape.
- Click a link and a mail address in a PDF (a menu must appear; nothing opens by itself).
- File › Print to "Microsoft Print to PDF"; open a saved annotated file in Edge or Acrobat.

Inferred (also marked in the code): underline/strike colour for strike through; data detector patterns (no street
addresses); keyboard navigation keys; move cursor instead of open/closed hand; canvas colour.

### M7 — Sidebar, documents, grouping, menus (done 2026-11-29, live checks for the user pending)
Sidebar (thumbnails with delete, drag to reorder, dropping files, copy/paste of pages; table of contents; highlights and
notes; bookmarks; search results), contact sheet, several documents per window (subtitle, Go menu for pages, items and
documents, Close Selected), File menu (New from Clipboard, Open Recent, Rename, Move To, Revert to Saved, Move to Trash,
printing images), full screen, autosave, per-file page and zoom (images too). Also builds on the finished M6 view.

Verified on the PC:
- `dotnet test OpenPreview.sln -p:Platform=x64`: PreviewCore.Tests 89, OpenPreview.Editing.Tests 248,
  OpenPreview.Pdf.Tests 53, OpenPreview.Imaging.Tests 62 passed; 0 failed, 0 skipped. ARM64 app built (not run).
- Scripted runs of the real app: JPEG, PDF and TIFF opened together in one window; sidebar lists all three; rotate and
  highlight; undo acts on the shown document only; highlights list and search results; next document/item; autosave (files
  changed, copies kept); Close Selected; closing autosaves without a prompt; table of contents; bookmarks; delete page;
  Revert to Saved restores the file; contact sheet and its zoom.
- Normal launch with and without a file: window responds, closes with exit code 0.

Not run: drag and drop in the sidebar, thumbnail copy/paste, context menus, the sidebar resize handle, keyboard
shortcuts, the Open dialog with several files, Rename, Move To, Move to Trash, New from Clipboard, printing.

Checks for the user:
- Drag thumbnails to reorder; drag a PDF or picture from Explorer onto the thumbnails; right-click › Delete.
- File › Open… several files; File › Rename, Move To, Move to Trash (check the Recycle Bin); Ctrl+N with a picture copied.
- View sidebar entries and Ctrl+Alt+1…6; drag the sidebar edge; F11.

Not done (differences from Preview): dragging pages between windows or between documents of a group, slideshow, soft
proof, toolbar customisation, contact sheet pinch zoom, search results grouped by section.

Inferred: autosave delay 15 s; one version per file (the file before the first autosave since the last manual save), kept
30 days; none for a PDF with redaction marks; shortcuts mapped Cmd→Ctrl, Option→Alt (on keyboards where AltGr is
Ctrl+Alt, AltGr+digits outside text boxes also switch the sidebar); Ctrl+Delete = Move to Trash.

### M8 — Spacebar preview (done 2026-11-29, checks for the user pending)
Tray helper: Space over the file list of Explorer opens a preview (images, PDF, text, video, audio, folders, other types
through registered preview handlers); spec keys, index sheet, full screen, Open with, Share, Markup, rotate; "Space bar
preview" and "Start with Windows" (off by default) in the tray menu. Settings in `%LOCALAPPDATA%\OpenPreview\peek.json`.

Verified on the PC:
- `dotnet test windows/OpenPreview.sln -p:Platform=x64`: PreviewCore.Tests 89, OpenPreview.Editing.Tests 298 (50 new in
  `PeekTests.cs`, written before the code), OpenPreview.Pdf.Tests 53, OpenPreview.Imaging.Tests 62 passed; 0 failed,
  0 skipped. x64 build: 0 errors, 1 warning (xUnit2013 in `PdfSupportTests.cs`, there since M6). Helper for ARM64 built
  before the changes after the first M8 commit (not run).
- Screenshot runs of the preview window (no Explorer; checked by eye): JPEG (fit, zoom, rotate, next file, full screen,
  Space closes), PDF (page keys, zoom, Esc), text, video and audio (play; Space does not close the video), multi-page
  TIFF, index sheet, folder card, RTF through Word's preview handler.
- Live with a real Explorer window (keys injected by a script only while that window or the preview was in front):
  - Space registered with the file list focused; free in the rename box, address bar, search box and with Explorer
    minimised (checked from another process).
  - Space opened a focused preview of a JPEG, a PDF, a text file and an MP4 (each at least once); Space or Esc closed it
    and Explorer got the focus back. Arrows moved Explorer's selection with the preview; reopening after that works.
  - Two selected files showed "1 of 2"; with nothing selected Space went to Explorer; "n" then Space was treated as
    type-to-select and passed on.
  - Idle CPU: 0.016 s in 10 s. Working set 74 MB idle, 159 MB after previews.
- From the user's screen recording (PowerToys Peek off): the open/close zoom showed a black frame, black areas while
  the window grew and an empty title bar while it shrank. It was removed (the user allowed that): the window stays
  cloaked until drawn and disappears on close. The new look was not recorded again.
- Other bugs found and fixed: the foreground notification arrives before `GetForegroundWindow` changes, so the key was
  never taken; after arrows no notification came on close and Space was not taken again (re-check on close and a 250 ms
  timer now); a second preview was not always-on-top; store apps showed as "Windows.System.Launcher".

In later live runs some previews lost the focus to a Chrome window within a second of opening while the PC was being
used. Checked by the user afterwards (2026-11-29): the preview opens cleanly and keeps the focus.

Not verified: the desktop; the tray menu; Share, the Open with menu, Markup, Return; dragging the window; other display
scalings and a second monitor.

Checks for the user:
- Type a file name with a space in Explorer; rename a file to a name with spaces.
- Tray icon: switch the preview off and on; "Start with Windows" and sign in again; Quit.

Not done: the zoom from and back to the file's icon (Preview has it; it could return as a DWM thumbnail animation);
slideshow; following Explorer's selection while the preview stays open; app icon on the Open with button; own tray icon
(stock icon until M10); trim, Visual Look Up. The first preview after starting the helper takes about a second. After a
click inside a preview-handler document the keys go to the handler, so Space and Esc don't close.

Inferred: arrows with one file selected browse the folder and move Explorer's selection; moving stops at the ends;
rotating does not change the file; Space plays/pauses media (spec table); window sizes; the window floats above others;
PDF fits the width; text shows the first 256 KB; HTML and SVG show their source; 1 s type-to-select window.

### M10 — Packaging (done 2026-11-29, checks for the user pending)
`build-installer.ps1 [-Arch x64|ARM64] [-Deps <folder>]` publishes both programs self-contained into
`dist\OpenPreview-Setup` (about 590 MB: each program carries its own .NET and Windows App SDK). `Setup.cmd` installs for
the current user into `%LOCALAPPDATA%\Programs\OpenPreview` (helper in `Peek\`): "Open with" and Default apps entries for
31 types, Start menu shortcuts, the helper started now and with Windows, an entry in Settings > Apps. Missing HEIF/HEVC
extensions are installed from `deps\` (Microsoft signature checked) and missing PowerToys with winget; present ones are
left alone. Default apps are not changed. Uninstall keeps `%LOCALAPPDATA%\OpenPreview` (settings, Revert copies) unless
`-RemoveData`, and leaves the extensions and PowerToys. New original icon on the programs, the window and the tray.
The extension packages are Microsoft's: they are not in git, and an installer containing them is not to be passed on.

Verified on this PC (Windows 11, x64), where the extensions and PowerToys were already present:
- `dotnet test`: 503 passed, 0 failed, 0 skipped.
- Published programs, snapshot runs: JPEG, PDF and a HEIC written by the app open; the published helper finds the app.
- `Setup.cmd`: files, registry, shortcuts, helper running from the install folder; `SHAssocEnumHandlers` offers
  OpenPreview for .jpg .png .heic .pdf .webp.
- Installed app opened a photo (responding, title, window icon) and closed cleanly. Installed helper: Space in Explorer
  on a JPEG, a PDF and a text file opens a focused preview; Esc closes it and Explorer gets the focus back.
- Uninstall by the registered command removes everything but the user data; with the folder held open it leaves the
  empty folder; installing over an installation works.
Found and fixed: with the folder held, uninstall failed and could not be run again; `--quit` right after the helper
started did nothing (the scripts repeat it).

Not verified: a PC without the extensions or PowerToys (those install steps have never run); the helper starting at
sign-in; an ARM64 installer; the Open with menu, Settings > Apps, Start menu and tray icon looked at on screen.

Checks for the user:
- Sign out and in: Space still previews in Explorer.
- Right-click a photo > Open with > OpenPreview.
- Look at the tray icon and at OpenPreview in Settings > Apps.

Not done: MSIX and WinGet manifest; reducing the size.

Follow-up (2026-11-30, the user's requests):
- Preview window: for images and PDFs the main button, Return and double-click say and do "Open with OpenPreview";
  other types go to their default app, and the arrow menu still lists every app.
- New icon, chosen by the user: Apple's continuous-corner squircle in blue, the white Windows logo and a glass loupe seen
  from above that bends it (a first version with a beach and a standing loupe was turned down). `make-icon.ps1` computes
  every pixel (no Apple artwork is copied); `-Theme white` gives the white version, then rebuild the installer. It
  carries Microsoft's logo and recalls Preview's loupe: personal use only, replace it before distributing the app.
- Default app: the M10 registration already allowed choosing OpenPreview; it now has its icon there, and a first install
  opens Settings > Apps > Default apps > OpenPreview. Windows leaves the choice to the user; the installer changes none.
Verified: 507 tests pass; snapshots of the published and installed helper show "Open with OpenPreview" (JPEG, PDF);
installed over the previous version, both programs carry the new icon and the helper runs. Not verified on screen: the
Default apps page and the icon in the Start menu, taskbar, tray and Explorer.

### Fixes after M10
- 2026-12-19: the search box ran under the system buttons (the user's report: 31 DIPs at a 944-px window, 15 at the
  default 960 px, 200 with a long file name). The TitleBar control lays the title out in a column of its own size, so
  nothing gave way. `TitleBarFit` (`OpenPreview.Editing`, 9 tests) decides how the width is shared: the search box shrinks
  to a minimum first, then a long title is trimmed, the subtitle goes and the tools hide from left to right (all of them
  are in the menus too; order inferred). `DocumentWindow.TitleBar.cs` applies it on every resize and title or toolbar
  change.
  Verified: 312 Editing tests pass; the scripted `titlebar` action reports "fits" at 420, 560, 700, 800, 944 and 960 px
  wide, with a long file name and for a picture; a real capture of the window at 946 px shows a gap between the search
  box and the system buttons. Not checked: other display scalings (everything is in DIPs and uses the window's own
  `RightInset`) and right-to-left languages.
- Tabs (asked 2026-12-19, done the same day). Evidence in the RE: Preview calls `+[NSWindow setAllowsAutomaticWindowTabbing:]`
  with YES at start-up (`reference/re/disasm.ann.txt`, near 0x10018e84e; the selector is in `strings.txt`). It sets no tabbing
  mode or identifier, so its tabs are AppKit's own: the Window menu items (Show Tab Bar, Merge All Windows, Move Tab to New
  Window…) and the "Prefer tabs" system setting belong to macOS, not to Preview, and are not in `mainmenu-structure.txt`.
  Nothing else is known about how Preview behaves with tabs, so everything below is **inferred** (marked so in the code).
  - Design (see Decisions): a tab is a `DocumentGroup` member; strip = `TabView` in its own row under the menu bar, visible with
    two or more documents; tab = icon (picture/PDF), name, a blue dot while edited (screen readers hear "name — Edited"),
    path as tooltip, close button, middle-click close, right-click: Close Tab / Move Tab to New Window. Selecting goes through
    `SwitchTo`; closing through `PrepareCloseAsync` (autosave or the Save prompt) per document; dragging inside the strip
    reorders the group (`DocumentGroup.Reorder`); dropping a tab outside the strip moves it to a window of its own.
  - Window menu (new): Show Next/Previous Tab, Move Tab to New Window, Merge All Windows, then the documents of the window with
    the shown one checked. Go › Previous/Next Document (M7) are the same moves. A document that moves between windows keeps its
    edits and undo history (the window unsubscribes from it first; `ImageView.Close`).
  - Files: `OpenPreview.Editing/Tabs.cs` (`TabStrip`, `OpenRouting`, `RecentList`), `SingleInstance.cs` (`OpenRequest`,
    `SingleInstance`), `DocumentGroup.Reorder/Cycle/IndexOf`, `Prefs.OpenDocumentsInTabs`; app: `DocumentWindow.Tabs.cs`.
    `TitleBarFit` and `DocumentWindow.TitleBar.cs` did not change (the strip is outside the title bar).
  - Also fixed on the way (it hit Ctrl+W): a command that closed its window ran `RefreshCommands()` on the closed window and threw
    a NullReference (`AppWindow.Presenter`); closing now sets `_windowClosed` and `RefreshCommands` returns.
  Verified: 548 tests pass (PreviewCore 89, Editing 344 of which 32 new for tabs, Pdf 53, Imaging 62). New logic was tested first:
  group reorder/cycle/index, tab labels, the routing rule, already-open lookup, the last-used list, the open request (parse,
  caps, relative paths refused), `SingleInstance` over a real pipe (first process only, delivery, five launches at once, nobody
  listening, a garbage message). Scripted runs of the real app (`--snapshot`, scratch copies of the fixtures):
  three documents (JPEG, PDF, TIFF) as tabs; selecting a tab through the strip switches view, menus and tool; `Window` list follows;
  edit marks on the tabs; closing a tab autosaves the JPEG and the PDF in place (file hashes changed) and the strip disappears with
  the last-but-one; Revert to Saved restores the file and rebuilds the tab; drag-reorder in the strip reorders the group and keeps the
  shown document; Move Tab to New Window and Merge All Windows (undo/redo still work in the moved document); a second real process
  (`OpenPreview.exe --instance <name> a.pdf b.png`) handed its files to the running one in 0.4 s (exit 0, two new tabs, the first
  shown); with Settings › General "Open documents in tabs" unticked through the UI, Open makes a new window; opening a file that
  is already open shows its tab; Ctrl+W on a single document in one of two windows closes just that window. `titlebar` reports
  "fits" at 960, 800, 700, 560 and 420 px with five tabs (picture, PDF with its search box, a very long file name). Captures of the
  window show the strip, the dot, scroll arrows at 420 px. Window and strip look: viewed in the captures only.
  Not run (no real mouse or keyboard input in the harness): the keys Ctrl+T, Ctrl+W, Ctrl+Shift+W, Ctrl+F4, Ctrl+Tab and
  Ctrl+Shift+Tab; clicking a tab, its close button, middle-click, the context menu; dragging to reorder; dragging a tab out of the
  strip (`TabDroppedOutside`); "+" and Ctrl+T (they open the file dialog); the Window menu with the mouse; double-clicking files in
  Explorer with the installed app (the harness used a private `--instance` name; the real name is per Windows session).
  Checks for the user: (1) open two files from Explorer one after the other: the second must become a tab and its window come to
  the front (also from another virtual desktop or minimised); select five files and press Enter: five tabs, no extra windows;
  (2) Ctrl+T, "+", Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+W (closes the tab; the last tab closes the window), Ctrl+Shift+W (the window),
  middle-click on a tab; edit a picture and see the dot, close its tab and reopen the file (autosaved); (3) drag a tab to reorder
  it, drag one out of the strip (a new window should appear), Window › Merge All Windows; (4) untick Settings › General "Open
  documents in tabs": files open in windows again.
  Not done: dragging a tab into another window's strip (the strip accepts only its own tabs, since a ListView reorder needs
  `AllowDrop`; a tab dropped on another window opens a window of its own, Merge All Windows covers the rest); the sidebar still
  lists every document of the window with its pages, as in M7, next to the strip; Ctrl+1…8 to pick a tab (Ctrl+9 is Zoom to Fit);
  tab previews; a tab strip inside the title bar. Known limit: a file handed over in the instant the last window closes is lost.
- Version numbers (asked 2026-12-19, done the same day). The user opened the installed copy, which had no tabs, instead of the new
  build, and nothing told them apart: every build said 1.0.0 (the SDK default). Now `OpenPreviewVersion` in `Directory.Build.props`
  is 1.1.0 (raise the middle number for a feature, the last for a fix) and `StampVersion.targets`, imported by the app and the
  helper, adds the build number (`git rev-list --count HEAD`) and the commit: file version `1.1.0.18`, product version
  `1.1.0+18.16a136b`, with `.modified` when files under `windows/src` differ from that commit (files git does not track yet are
  not noticed; without git the build is 0 and only the number is stamped). `AppVersion` (`OpenPreview.Editing`, 19 tests written
  first) reads it back. Shown in Settings › About (Version, Commit, Program folder, which tells an installed copy from a development
  build, and a Copy button for bug reports), reached from the new Help › About OpenPreview; in the exe's Details tab; in Settings ›
  Apps (`DisplayVersion` is now the file version, it was the product version without the commit); `install.ps1` prints "Installing
  OpenPreview 1.1.0.x … replacing version 1.0.0" and `build-installer.ps1` ends with the version it packed. The scripted action
  `version` prints what About shows, the file version and the menu titles.
  Verified: 567 tests pass (Editing 363); a development build of the real app reports `OpenPreview 1.1.0 (build 18), commit
  16a136b, with changes made since; file version 1.1.0.18` and menus File, Edit, View, Go, Tools, Window, Help with "About OpenPreview"
  (read on a PDF window); the About pane's capture was viewed (the harness renders the content narrower than the real 560-px window, so its right
  edge is cut off there). Not run: Help › About with the mouse, the Copy button (clipboard), double-clicking `Setup.cmd`.
  Installed on the user's PC the same day, at their request (`install.ps1 -NoDependencies` from a shell, an upgrade of 1.0.0, so the
  codec and PowerToys step did not run): the installer printed "replacing version 1.0.0", Settings › Apps lists 1.1.0.19, both
  programs carry 1.1.0.19 (`1.1.0+19.273ac89`, not modified), the spacebar helper was restarted and runs, and the installed app, run
  with a picture and `newtab` of a PDF, reports `OpenPreview 1.1.0 (build 19), commit 273ac89`, shows the two-tab strip and has the
  Help menu on the picture's and on the PDF's menu set.
  Check for the user: after installing, Help › About OpenPreview shows 1.1.0 with a build number, and Settings › Apps lists
  1.1.0.<build>; an older copy lists 1.0.0 and has no Help menu or tab strip.

## Known problems / open items
- PowerToys Peek with Space activation reacts to the same key as the spacebar helper: use one of them.
- HEIC/HEIF rotate/flip is not lossless (rewriting irot/imir not implemented): `CopyLosslessly` throws; the app must
  re-encode. Preview rewrites the orientation losslessly. Needs a real iPhone HEIC to check irot + EXIF handling.
- PNG/TIFF/BMP/GIF orientation changes re-encode at 8 bits (lossless only for 8-bit sRGB sources).
- PNG keywords are not written (PNG has no IPTC block; what ImageIO does is unknown). HEIC IPTC not written.
- Re-encoding drops XMP, maker notes and other unmodelled metadata (only the property dictionary is written).
- CMYK without a profile is converted naively by WIC; PNG gAMA/cHRM ignored; APNG shows the first frame only.
- WIC JPEG quality scale differs from ImageIO's, so the same slider value gives other file sizes.
- No MSIX package (see Decisions).
- Colour cross-check against macOS renders pending (needs the Mac, see M1).
- `RGBABuffer` is 8-bit sRGB: 16-bit and wide-gamut images lose precision/gamut. Assign Profile (M4) therefore converts
  the reinterpreted colours into sRGB: colours outside sRGB are clipped and the file is saved as untagged sRGB, where
  Preview keeps the values and embeds the profile. Needs a colour-managed buffer (WIC can decode 16-bit and convert
  profiles); not scheduled yet.
- Remove Background hidden (M3): needs an ONNX model, only with the user's OK. Windows App SDK's `ImageObjectExtractor`
  (Copilot+ PCs only) might be another route; not checked.
- PreviewCore's software canvas draws no text by itself; the app passes `Win2DTextRasterizer` (M3), so saved files
  include text. Tests that flatten text need a rasterizer.
- Loupe and other clipped image draws in the software canvas sample the whole canvas (correct but slow on large images);
  optimise with clip bounds if it becomes noticeable (not measured in M3).
- Colour filters run on the CPU with a float copy of the image (16 bytes per pixel: ~860 MB for a 54 MP photo) for the
  full-resolution result (background display, save, export). The live preview uses a reduced copy (M4). Vectorising or
  working in strips would cut time and memory; not measured beyond the 54 MP run in the M4 log.
- PDF: inserted pages lose form field data and links that jump inside their source. Note popups are one sticky editor in
  the side gutter (no stacked or always-visible popups).
- Assign Profile lists the macOS port's fixed set of colour spaces, not the profiles installed on the PC.
- Touch-screen pinch zoom not implemented; touchpad pinch unverified (see M3 checks).
- `Microsoft.WindowsAppSDK` 2.7 brings `Microsoft.WindowsAppSDK.ML` and a 23.6 MB `onnxruntime.dll` into the output;
  could be trimmed with component packages (not done in M10).
