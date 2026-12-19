# Android port — full plan

Status: planned 2026-12-19, not started. The Windows plan stays the active one until the user says otherwise (its M11
parity pass is still open, and CLAUDE.md allows one milestone at a time). `CLAUDE.md` still names the Windows port as
the current job: update it when the user starts A0. Android progress goes to `docs/ANDROID_PROGRESS.md` (created in
A0), not to the Windows log.

Target: Android phones and tablets, arm64-v8a devices and the x86_64 emulator. Minimum Android 9 (API 28) proposed:
`ImageDecoder` and HEIF decoding start there; confirm in A0 against the range the .NET 10 Android workload supports.
Stack (proposed 2026-12-19; the user confirms it before A0): .NET 10 LTS, C#, .NET MAUI with only the Android target,
SkiaSharp for the canvas, Android's image codecs plus managed TIFF and GIF encoders, MuPDF built with the Android NDK
(same C shim as Windows), xUnit.

Each milestone lists: goal, inputs (what to read), work, acceptance criteria (all must pass). Update
`docs/ANDROID_PROGRESS.md` and commit `A<n>: <summary>` when a milestone is done (`M<n>` stays with Windows).

## Why this stack
- `PreviewCore`, `OpenPreview.Editing` and `OpenPreview.Pdf` (in `windows/src`) target plain `net10.0` and reference
  nothing from Windows: about 13,000 lines that a `net10.0-android` app can reference as they are.
- `OpenPreview.Pdf` imports MuPDF as `[LibraryImport("openpreview_mupdf")]`. On Android the runtime looks for
  `libopenpreview_mupdf.so`, so the wrapper needs no change, only the native build (A3). The shim `opdf.c` uses MuPDF
  and the C library only; its one Windows-ism is `#define API __declspec(dllexport)`.
- Tests: `PreviewCore.Tests` (89) and `OpenPreview.Pdf.Tests` (53) target `net10.0`. `OpenPreview.Editing.Tests` (363)
  targets Windows only because its document tests use the WIC codec; `OpenPreview.Imaging.Tests` (62) tests WIC.
  A1 and A2 make them run on Android too.
- Windows-only, replaced: WIC (`OpenPreview.Imaging`), WinUI 3 + Win2D (`OpenPreview.App`, about 9,500 lines), the
  spacebar helper (`OpenPreview.Peek`, Explorer only).
- Kotlin was set aside: it would mean porting the shared code and its tests a second time. Fallback if MAUI blocks
  something: plain .NET for Android (Activities and Views from C#) on the same projects.

## Components
| Piece | Windows today | Android plan |
|---|---|---|
| Core algorithms | `PreviewCore` | Same project; strip processing added (A1) |
| Editing model (documents, undo, editors, viewports, settings) | `OpenPreview.Editing` | Same project; Windows conventions made pluggable (A1) |
| Image decode/encode | WIC (`OpenPreview.Imaging`) | `OpenPreview.Imaging.Droid`: platform decoders/encoders + managed TIFF and GIF (A2) |
| Metadata (EXIF, IPTC, XMP, ICC, HEIF boxes; lossless edits) | pure C# in `PreviewCore/Metadata` | Same code |
| PDF engine | MuPDF 1.28.6 + `opdf.c` → `openpreview_mupdf.dll` | Same source and shim, NDK → `libopenpreview_mupdf.so` (A3) |
| Drawing | Win2D + DirectWrite | SkiaSharp: `IDrawingContext` and `ITextRasterizer` on Skia (A4) |
| App UI | WinUI 3 | .NET MAUI (Android only), Material look |
| Files | paths, Explorer, Recycle Bin | Storage Access Framework (content URIs), app storage |
| Spacebar preview, Explorer handlers | `OpenPreview.Peek`; M9 skipped | None; A8 adds a quick viewer for "Open with" and share |
| Packaging | per-user PowerShell installer | Signed APK or AAB (A9) |

## Not in this plan
- iPadOS/iOS. A MAUI iOS head could come later, but building and signing needs a Mac with Xcode. Binaries taken from
  an Apple firmware image (IPSW) are not a source: CLAUDE.md's clean-room rule covers them like the macOS binaries.
- Remove Background: hidden, as on Windows, unless the user agrees to a model or library (ML Kit's subject
  segmentation is a candidate; it needs Google Play services: check).

## Evidence
Preview's behaviour comes from `reference/` as before. Nothing there covers touch, so every gesture mapping (pinch,
double tap, long press, stylus, one-finger drag with a tool) is **inferred** and marked so in code and in
`docs/ANDROID_PROGRESS.md`. If the user has an iPhone or iPad, Markup in Files or Photos can serve as a touch
reference (ask first; it shows Apple's touch behaviour, not Preview's).

## Rules carried over from CLAUDE.md
- Tests before code; a milestone is not done with failing or skipped tests.
- Verify on the user's PC: unit tests, emulator runs, and a real Android device where the emulator proves nothing
  (HEVC encoder, stylus, GPU limits, memory, speed). Say exactly what was run; mark the rest pending.
- The shared projects live in `windows/src`: every change to them keeps `dotnet test windows/OpenPreview.sln` green in
  the same commit.
- Privacy: no names, e-mails or paths in tests, commits or docs. Annotation author only when "Add name to annotations"
  is on; Android has no account name to default to, so it starts empty.
- Commit at the end of each milestone and push `main`. Never edit `macos/`.

## Layout (planned)
| Path | What |
|---|---|
| `android/OpenPreview.Android.sln` | Solution; references the shared projects in `windows/src` where they are |
| `android/Directory.Build.props`, `android/global.json` | Import `windows/Directory.Build.props` (TFMs, version); same SDK pin |
| `android/src/OpenPreview.Mobile` | MAUI app, `net10.0-android` |
| `android/src/OpenPreview.Imaging.Droid` | `AndroidImageCodec : IImageCodec` |
| `android/src/OpenPreview.Rendering.Skia` | Skia drawing context, text, tiles (`net10.0`, so its tests run on the PC) |
| `android/native` | NDK build of MuPDF + shim → `build/out/<abi>/libopenpreview_mupdf.so` (build output git-ignored) |
| `android/tests/OpenPreview.DeviceTests` | Test app for the emulator and the device: shared tests + Android codec tests |
| `android/tests/OpenPreview.Rendering.Skia.Tests` | PC tests of the Skia drawing |

Project names avoid a `.Android` suffix: inside a namespace ending in `Android`, `Android.Graphics` resolves to that
namespace instead of the platform bindings.

---

## A0 — Environment and skeleton
Goal: an Android solution that builds and launches on the emulator; Windows unchanged.
Read: this file, `CLAUDE.md`, `docs/PROGRESS.md` (toolchain, version stamping).
Work:
1. Toolchain. State on 2026-12-19: .NET SDK 10.0.404 with no workloads; no Android SDK, emulator or sdkmanager;
   `java` on PATH is JDK 21 while `JAVA_HOME` points to a JDK 25; adb from a separate platform-tools folder; WSL with
   Ubuntu; a hypervisor is running; 16 GB RAM; C: about 38 GB free, D: about 185 GB. Install the .NET Android/MAUI
   workload, the Android SDK and a JDK the workload supports, by the documented route for .NET 10 (the .NET Android
   build has an `InstallAndroidDependencies` target for this: check it). Give the SDK and JDK paths to the build
   instead of changing the user's `JAVA_HOME`. Put the SDK and emulator images on D:. The user accepts the Android
   SDK licences.
2. Emulator: x86_64 image with Google APIs, one phone and one tablet AVD, hardware acceleration on (if Windows
   Hypervisor Platform is off, the user enables it: administrator, reboot).
3. The projects of "Layout": the app shows one page with name and version; the device test app runs and reports zero
   tests. Pick the device test runner: it must run xUnit tests on the emulator from the command line and return
   pass/fail (candidates: DeviceRunners, XHarness: check).
4. Snapshot harness like the Windows `--snapshot`: debug builds take actions through intent extras
   (`adb shell am start ... --es snapshot "<actions>"`, the Windows action names where they apply) and write captures
   and `snapshot.txt` to the app's external files folder, pulled with `adb pull`.
5. Version: `OpenPreviewVersion` and `StampVersion.targets` as on Windows; `versionName` = product version,
   `versionCode` = commit count (inferred convention).
6. Ask the user: application id (package name), display name, minimum Android version, which real device to test on.
Accept: `dotnet build android/OpenPreview.Android.sln` with 0 errors; the app installed with adb and running on the
phone AVD (snapshot capture viewed); the device test app reports its result; `dotnet test windows/OpenPreview.sln`
unchanged; toolchain table in `docs/ANDROID_PROGRESS.md`.

## A1 — Shared core on Android, memory budget
Goal: the shared libraries give the same results on Android and fit in a phone's memory.
Read: `windows/src/PreviewCore/ColorAdjustments.cs`, `OpenPreview.Editing/ImageDocument.cs`, `UndoManager.cs`,
`docs/PROGRESS.md` (Known problems).
Work:
1. Run `PreviewCore.Tests` and the codec-free part of `OpenPreview.Editing.Tests` on the emulator through the device
   test app. Fix differences in the shared code (case-sensitive file system, culture, `Parallel.For` on few cores).
2. Make the Windows conventions in `OpenPreview.Editing` pluggable: the settings, versions and signatures folders
   (today under `LocalApplicationData`), path comparison (ignores case, as Windows does), byte-size format (Windows'
   `StrFormatByteSize`; Android has its own formatter), default annotation author (empty).
3. Colour pipeline in strips: `LinearImage` holds the whole image as float RGBA (16 bytes per pixel, about 860 MB at
   54 MP) and sharpness and blur allocate two more such buffers. Process the full-resolution result in row strips
   with a halo for the blur radius. Tests first: strips give bit-identical results to the whole image.
4. Undo budget: each pixel edit keeps the previous frames in memory (`ImageDocument.RegisterUndo`) and `UndoManager`
   has no limit. Keep the newest states in memory and spill older pixel buffers to the app cache, read back on undo.
   Tests first: round trip, budget respected, files deleted on close.
5. Measure peak memory on the emulator and on the real device: open, Adjust Color, save, for generated 12 MP and
   50 MP JPEGs. Set the budgets from the figures.
Accept: shared tests pass on the PC and on the emulator; Windows suite green; strip and undo tests pass; peaks recorded.

## A2 — Image codecs (Android)
Goal: `AndroidImageCodec : IImageCodec` keeps the behaviour M2 set on Windows.
Read: `reference/current/document-types.json`, `ImageCodec.swift`, `windows/src/OpenPreview.Imaging/*`, the M2 log.
Work:
1. Move what is codec-independent out of `OpenPreview.Imaging` into a shared `net10.0` project (check file by file;
   the format list and the metadata helpers are candidates; the WIC parts stay). Windows tests stay green.
2. Contract tests: the codec-agnostic `OpenPreview.Imaging.Tests` (round trips, JPEG flattened on white, GPS removal
   bit-identical, JPEG rotation by tag only, multi-frame TIFF, metadata write and read) become a base class run against
   WIC on the PC and against the Android codec on the emulator. Then `OpenPreview.Editing.Tests` runs on the emulator
   with the Android codec.
3. Decode with `ImageDecoder`: JPEG, PNG, WebP, GIF, HEIF (API 28+), AVIF (API 31+); check BMP, ICO and DNG. EXIF
   orientation baked in, as on Windows. Android has no TIFF decoder: a managed library (candidate: LibTiff.Net, BSD
   licence) or our own decoder; the user approves the licence.
4. Encode: JPEG, PNG and WebP with `Bitmap.Compress`. GIF: on Windows, WIC made the palette and the error diffusion;
   Android has no GIF encoder, so write one (quantizer, dithering, LZW) in managed code, tests first. TIFF in managed
   code. HEIC through AndroidX `HeifWriter` (its .NET binding: check) where the device has a HEVC encoder, otherwise
   not offered (as on Windows without the codec). Same export list order as Windows.
5. Metadata and lossless paths: `PreviewCore/Metadata`, as on Windows.
Accept: contract tests pass with WIC (PC) and with the Android codec (emulator); `OpenPreview.Editing.Tests` pass on the
emulator; HEIC encode and decode checked on the real device, or recorded as pending.

## A3 — PDF engine on Android
Goal: `OpenPreview.Pdf` works on Android unchanged.
Read: `windows/native/build.ps1`, `windows/native/shim/opdf.c`, the M5 log.
Work:
1. Shim: an export macro per platform (`__declspec(dllexport)` on Windows, default visibility with clang). Rebuild the
   Windows DLL and run its tests.
2. Build MuPDF (same version, archive and SHA-256 as `build.ps1`) and the shim for arm64-v8a and x86_64. Choose the
   route with a trial build: MuPDF's own make build with the NDK clang in WSL Ubuntu, or ndk-build/CMake on Windows.
   Same cuts as on Windows (no OCR, no barcodes); record the size.
3. Package the library per ABI in the app and in the device test app.
4. Run `OpenPreview.Pdf.Tests` on the emulator.
Accept: PDF tests pass on the PC and on the emulator; the library loads on the real arm64 device; sizes recorded.

## A4 — Image screen
Goal: the image editor of M3 on a touch screen.
Read: `ImageContent.swift`, `reference/compare/image-canvas.md`, `OpenPreview.Editing/ImageEditor.cs`, `Viewport.cs`,
`windows/src/OpenPreview.App/Rendering/*` (tiles), the M3 log.
Work:
1. Skia `IDrawingContext` and `ITextRasterizer`. Tests on the PC: markup drawn by Skia matches `SoftwareCanvas` within
   anti-aliasing tolerance.
2. Canvas: tiles above the GPU's texture limit, checkerboard, fit never enlarges, zoom table, sticky fit.
3. Input (all **inferred**): `ImageEditor` takes mouse-style gestures with modifiers. One finger with a tool = the
   mouse drag; without a tool it pans; two fingers pinch-zoom about their centre and pan; double tap toggles fit and
   100 %; long press opens the context menu; a stylus always draws or selects; Shift and Alt become toolbar toggles;
   a hardware keyboard and mouse (tablets, ChromeOS) behave as on Windows (Ctrl for Cmd). Tests first for the mapping.
4. Toolbar and overflow menu with the M3 commands and Preview's undo names; inline text editor; signature pad.
5. Open and save through the Storage Access Framework: write back to the same document when the provider allows it,
   else Save As (`ACTION_CREATE_DOCUMENT`); the lossless paths stay (JPEG rotation by tag).
6. Copy and paste of images through the clipboard (content URI from a FileProvider).
Accept: mapping tests pass; harness checklist on the emulator; on the real device, pinch, stylus and a 50 MP image (pan
and zoom stay smooth: recorded figure); TalkBack reads every toolbar button.

## A5 — Panels
Goal: Adjust Color, Adjust Size, Inspector, Assign Profile, Export, Settings, Signatures (M4).
Read: `AdjustColor.swift`, `Panels.swift`, `Inspector.swift`, `reference/compare/panels.md`, the M4 log.
Work: the models are shared (`AdjustColorModel`, `AdjustmentSession`, `AdjustSizeModel`, `InspectorModel`). Adjust
Color as a bottom sheet on phones and a side panel on tablets, with histogram, levels knobs and the live proxy; Adjust
Size and Export as dialogs; Inspector as a sheet; Settings as a screen. Same ranges, labels and undo names. Show in
Maps opens a `geo:` link (inferred).
Accept: each panel used on the emulator (harness captures + checklist); values survive save and reopen; one undo step
per slider drag.

## A6 — PDF screen
Goal: the PDF view of M6.
Read: `PDFContent.swift`, `reference/compare/pdf-view.md`, `OpenPreview.Editing/Pdf/*`, the M6 log.
Work: continuous, single and two-page (tablets); MuPDF tiles rendered off the UI thread; zoom table and pinch; text
selection by long press with handles (inferred); marquee; markup tools that make real annotations; notes; highlight
colour menu; data detectors (shared patterns, action menu, never opened by themselves); bookmarks; links; forms with the
soft keyboard; search; print through `PrintManager`; share.
Accept: the M6 checks on the emulator; a saved file opens in another Android PDF viewer and on the PC (Edge); no author
written unless the setting is on.

## A7 — Documents, sidebar, navigation
Goal: M7 and the tabs on Android.
Read: `Sidebar.swift`, `DocumentWindowController.swift`, `DocumentController.swift`, `reference/compare/sidebar.md`,
`app-shell.md`, the M7 and Tabs logs.
Work: sidebar as a drawer on phones and a pane on tablets (thumbnails with reorder, delete and copy; contents;
highlights and notes; bookmarks; search results; contact sheet); documents opened together (`DocumentGroup`); tabs on
tablets and a document switcher on phones (inferred: decide with the user); autosave to the same document with a kept
version for Revert (`VersionStore` in app storage); view state per file; Rename, Move and Delete through
`DocumentsContract` where the provider supports them (hidden otherwise); recent files with persisted URI permissions.
Android may end the process in the background: open documents, edits and view state come back after it (inferred
requirement).
Accept: three fixtures opened together: switch, edit, autosave, Revert, close; the app restored after its process is
killed in the background (`adb shell am kill`) with nothing lost.

## A8 — System integration
Goal: images and PDFs from other apps open in OpenPreview.
Read: `reference/quicklook/quicklook-spec.md` (what of Quick Look fits a phone), the M8 log.
Work: intent filters for the image and PDF types of `document-types.json` (`ACTION_VIEW`, and `ACTION_SEND` /
`ACTION_SEND_MULTIPLE` as a share target); a quick viewer for them (several items with an index, swipe between them,
"Edit in OpenPreview"; inferred mapping of Quick Look); the share sheet from the app; open in another app.
Accept: from the emulator's Files app and from a share in another app, images and PDFs open; a document without write
access opens read-only and Save As works.

## A9 — Packaging
Goal: a signed app that installs and upgrades cleanly.
Work: release build (trimming and AOT only where the tests stay green; record size and start-up time); APK per ABI or
an AAB; a release key the user creates and keeps (never in git); an original adaptive icon (the Windows icon carries
Microsoft's logo and is for personal use only); store or F-Droid publication only if the user decides (developer
account, MuPDF's AGPL source obligation, privacy declarations).
Accept: clean install, and upgrade over a previous version, on the emulator and the real device; version shown in
About; uninstall leaves nothing behind.

## A10 — Parity pass
Goal: as M11: every "remaining" row of `reference/compare/*.md`, with the Windows app side by side; fix or record.
Accept: `docs/ANDROID_PROGRESS.md` has a parity table.

---

## Open decisions (ask the user before A0)
1. Stack: MAUI as above, or plain .NET for Android.
2. Order: finish Windows M11 first, or pause it.
3. Application id, display name, minimum Android version (API 28 proposed).
4. The real device for the checks the emulator cannot do.
5. Later: TIFF library licence (A2), Remove Background (A4), distribution (A9).

## Working method (every milestone)
As in `docs/WINDOWS_PLAN.md`: the milestone plan in ≤10 lines in chat; tests → code → `dotnet test` on the PC → device
tests on the emulator → app run with the harness → checklist; record in `docs/ANDROID_PROGRESS.md`; commit and push.

## Risks to watch
- Memory: Android ends an app without warning; A1 comes before any screen.
- MAUI with a custom canvas: if gestures or drawing speed fall short, host a native Android view for the canvas inside
  MAUI.
- HEIC encoding depends on the device; TIFF and GIF encoding are our own code.
- MuPDF: the NDK build route is unknown until A3's trial build; AGPL obligations if the app is distributed.
- Storage Access Framework: some providers cannot write back or rename; Save As always works.
- The emulator hides GPU, codec and stylus limits: those checks need the real device or stay pending.
