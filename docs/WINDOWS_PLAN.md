# Windows port — full plan

Target: Windows 11 (10 22H2 minimum), x64 and ARM64. Stack: .NET 10 LTS, C#, WinUI 3 (Windows App SDK 1.5+), WIC for
images, MuPDF (via its C API, P/Invoke) for PDFs, xUnit for tests. One solution in `windows/`.
(Changed from .NET 8 on 2026-11-23: .NET 8 left support on 2026-11-10. See `docs/PROGRESS.md`, Decisions.)

Each milestone lists: goal, inputs (what to read), work, acceptance criteria (all must pass), and what to record.
Update `docs/PROGRESS.md` and commit `M<n>: ...` when a milestone is done.

---

## M0 — Environment and skeleton
Goal: a building, testable solution.
Read: this file, `CLAUDE.md`.
Work:
1. Check the toolchain: `dotnet --info` (.NET 8 SDK), Visual Studio 2022 with "Windows App SDK" workload or the
   `Microsoft.WindowsAppSDK` NuGet, Windows SDK 10.0.22621+. Report anything missing to the user, don't guess.
2. Create `windows/OpenPreview.sln` with projects:
   - `PreviewCore` (class library, net8.0, no UI references)
   - `PreviewCore.Tests` (xUnit)
   - `OpenPreview.App` (WinUI 3 packaged app, MSIX)
   - `OpenPreview.Pdf` (class library wrapping MuPDF)
   - `OpenPreview.Peek` (tray helper, M8) — create empty now
   - `OpenPreview.ShellExt` (COM preview handler + thumbnail provider, M9) — create empty now
3. Copy `macos/Tests/Fixtures` to `windows/tests/Fixtures` (read-only in git).
4. Add `docs/PROGRESS.md` with a checklist of M0–M11.
Accept: `dotnet build` and `dotnet test` succeed (zero tests is fine), the WinUI app launches an empty window.

## M1 — PreviewCore port (algorithms + tests)
Goal: every algorithm of `macos/Sources/PreviewCore` in C#, same results.
Read: `macos/Sources/PreviewCore/*.swift`, `macos/Tests/PreviewCoreTests/*.swift`, `reference/current/behavior-spec.md`.
Work, in this order (port tests first, then code, one file at a time):
1. Geometry + `RGBAColor`; `RGBABuffer` (straight RGBA8, row 0 top) — use a plain byte[] buffer, no WIC here.
2. `ZoomSteps` (table 0.05 … 20, snap to 1.0 within 0.995–1.005).
3. `ImageOps`: rotate, flip, crop (rect/ellipse), resize, clear, EXIF orientation 1–8, flatten on colour.
4. `InstantAlpha`: per-channel tolerance trunc(t*255), 4-connected span fill, drag distance/150.
5. Lasso + Smart Lasso (`Lasso.swift`, `SmartLasso.swift`).
6. `ColorAdjustments`: RangeTransformer (exponent 1+4·smoothing), levels, exposure, contrast/saturation,
   highlights/shadows, temperature/tint (WhiteBalance matrix: primaries, Bradford, D50, locus formulas), sepia,
   sharpness, Auto Levels 0.7 %. Implement the filters as pixel math on float buffers (match Core Image formulas;
   document each formula's source next to it). White-point dropper solve.
7. `Markup` model + renderer (shapes, arrows, star, bubble, text, sketch, mask, loupe, pasted image) using a
   drawing abstraction so the same code renders to Direct2D (screen) and to a bitmap (save).
8. `ImageCodec` interface only (decode/encode/lossless copy/orientation compose); implementation in M2.
Accept: all ported unit tests pass; add a cross-check test that runs the colour pipeline on a fixture and compares
with a reference PNG produced by the macOS app (generate it on the Mac with snapshot mode if the user can, else
mark the check as pending in PROGRESS.md).

## M2 — Image codecs (WIC)
Goal: open/save every format Preview handles on Windows, keep metadata, lossless when possible.
Read: `reference/current/document-types.json`, `ImageCodec.swift`, `ImageDocument.swift`, `reference/compare/engine.md`.
Work:
1. Decode with WIC: frames, EXIF orientation baked in, metadata dictionary (EXIF, GPS, TIFF, IPTC, XMP), DPI.
   HEIC/AVIF/WebP need the Store codec packages — detect absence and show a clear message.
2. Encode: JPEG (quality), PNG, TIFF (multi-frame), GIF, BMP, HEIC (if encoder present), JPEG XR optional.
   Transparent → JPEG is flattened on white. Keep metadata, set orientation 1.
3. Lossless paths (Preview does this): unchanged pixels → write original bytes; GPS removal → metadata rewrite
   without re-encoding (WIC `IWICFastMetadataEncoder` / JPEG lossless metadata); rotation/flip of JPEG → change the
   EXIF orientation tag only.
Accept: tests for round-trip, alpha flattening, GPS removal keeps pixels bit-identical, rotation keeps file size
within a few hundred bytes (as on macOS), multi-frame TIFF round-trip.

## M3 — Image window
Goal: the image editor window behaves like `macos/Sources/OpenPreview/ImageContent.swift`.
Read: `ImageContent.swift`, `reference/compare/image-canvas.md`, toolbar/menu references.
Work:
1. Window: toolbar (View, Inspector, Zoom −/+, Share, Rotate, Markup toggle), title + subtitle "W × H",
   checkerboard for transparency, background colour pref.
2. Canvas on Direct2D (Win2D `CanvasControl` is fine): fit (never enlarges small images), 1 px = 1 DIP at 100 %,
   zoom table, pinch/Ctrl+wheel, sticky fit.
3. Selection: rectangular, elliptical, lasso, smart lasso, Instant Alpha (red overlay while dragging, then
   selection), marching ants, 8 handles, move, pixel-aligned, "W × H" label, arrows nudge 1/10 px.
4. Edit: Crop, Delete (clear), Invert Selection, Copy (PNG+DIB), Paste as image annotation, Rotate/Flip,
   Remove Background (Windows has no Vision foreground API: use an ONNX model only if the user agrees; else hide
   the command and record it).
5. Markup on images: create, select, move, resize, restyle, inline text editing, sketch, signature, magnifier.
6. Undo/redo for everything, with Preview's undo names (`reference/current/strings-UndoStrings.en.txt`).
Accept: manual checklist in PROGRESS.md walked through on the PC with the fixtures; unit tests for model edits.

## M4 — Panels
Goal: Adjust Color, Adjust Size, Inspector, Assign Profile, Export, Settings, Signatures.
Read: `AdjustColor.swift`, `Panels.swift`, `Inspector.swift`, `reference/compare/panels.md`.
Work: same controls, ranges and labels as macOS (slider ranges and transformers are in behavior-spec.md);
live preview on a downscaled proxy; one undo step per slider drag; histogram with levels knobs (exponent 2.2);
Adjust Size presets/units/resample; Inspector tabs; Export with format + quality (WIC) and PDF options.
Accept: each panel opened and used on the PC; values round-trip through save.

## M5 — PDF engine (MuPDF)
Goal: `OpenPreview.Pdf` wraps MuPDF: open (with password), render page tiles, text extraction + search,
annotations (read/create/edit/delete: highlight, underline, strike, square, circle, line/arrow, ink, free text,
note, redact), page ops (insert, delete, move, rotate, insert from file/image), outline, save, encryption/permissions.
Read: `PDFContainer.swift`, `PDFTools.swift`, `reference/compare/engine.md` (redaction facts).
Work:
1. Build or obtain MuPDF as a DLL for x64/ARM64 (check license note in WINDOWS_PORT.md: AGPL is accepted).
2. Thin C# wrapper with SafeHandles; all MuPDF calls on one worker thread (MuPDF contexts are not thread-safe).
3. Redaction: keep /Redact annotations while the document is open (draw them black), apply with
   `pdf_redact_page` on close (and on export), matching Preview's "permanently deleted when the document is closed".
4. Annotation author only when the setting is on.
Accept: tests on `Fixtures/sample.pdf`: text search counts, annotation round-trip, page ops round-trip, redaction
removes only the covered text (same assertions as `testRedactionRemovesOnlyCoveredText`), encryption round-trip.

## M6 — PDF window
Goal: behaves like `PDFContent.swift`.
Read: `PDFContent.swift`, `reference/compare/pdf-view.md`.
Work: continuous / single / two pages; zoom table; text selection + automatic selection (text vs marquee);
marquee with handles; markup tools creating real annotations with 4-pt snapping; note popups; highlight colour menu
(yellow/green/blue/pink/purple/underline/strikethrough, underline red rgb(236,40,20)); data detectors with an
action menu (never auto-launch); bookmarks ribbon; links; forms; print; copy/paste/duplicate annotations.
Accept: manual checklist on the PC; annotations survive save and reopen in another viewer (Edge/Acrobat).

## M7 — Sidebar, documents, grouping, menus
Goal: sidebar (thumbnails with drag-reorder/drop/delete/copy, contents, highlights and notes, bookmarks, search
results, contact sheet), several files opened together in one window, menus and shortcuts.
Read: `Sidebar.swift`, `DocumentWindowController.swift`, `DocumentController.swift`, `MainMenu.swift`,
`reference/current/mainmenu-structure.txt`, `reference/compare/sidebar.md`, `app-shell.md`.
Work: map Mac shortcuts to Windows conventions (Cmd→Ctrl; keep the letters), menu bar in the window
(WinUI MenuBar), autosave + "Revert" semantics (Windows apps usually save explicitly — follow Preview: autosave, keep a
version for Revert), view state per file (last page, zoom).
Accept: open 3 fixtures together → one window, switching, saving, undo per document, closing.

## M8 — Spacebar preview (OpenPreview.Peek)
Goal: Space in File Explorer opens a Quick Look-style preview.
Read: `reference/quicklook/quicklook-spec.md`.
Design (no global keyboard hook):
1. Tray app, starts with Windows (user setting), on/off switch.
2. `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)`: track whether the foreground window is Explorer (`CabinetWClass`,
   also the desktop `Progman`/`WorkerW` optional).
3. While Explorer is foreground and focus is in the item view (not rename box, address bar, search box — check via
   UI Automation focused element), `RegisterHotKey(VK_SPACE)`; unregister immediately otherwise.
4. On Space: `IShellWindows` → matching window → `IServiceProvider`→`IShellBrowser`→`IFolderView2` → selected items
   + the item's screen rect (`IFolderView::GetItemPosition` / UI Automation bounding rectangle).
5. Preview window: borderless, centered, sized to content, zoom from the item rect and back on close;
   keys from the spec (Space/Esc close, Enter open, arrows next/previous, Ctrl +/−/0/9 zoom, Ctrl L/R rotate,
   F11 or Alt+Space-equivalent for full screen, grid for multiple items); toolbar: "Open with <App>", Share, Markup
   (opens OpenPreview), Rotate, full screen, grid.
6. Reuse OpenPreview's renderers; video/audio via MediaPlayerElement; other types via registered preview handlers.
Accept: in Explorer, Space previews images/PDFs/text/video; typing a file name or renaming is never blocked;
nothing happens when Explorer is not in front; CPU idle ~0 % when not previewing.

## M9 — Explorer integration
Goal: preview pane + thumbnails in Explorer for formats Windows lacks (HEIC without codec, PDF if desired).
Work: `IPreviewHandler` and `IThumbnailProvider` COM servers in `OpenPreview.ShellExt` (out-of-proc surrogate is
fine), registered by the MSIX package.
Accept: Explorer shows our preview pane and thumbnails; uninstall removes them.

## M10 — Packaging
Goal: MSIX installer (+ optional WinGet manifest), file associations as "Open with", app icon (original artwork),
settings, crash-free first run.
Accept: clean install on the PC, all associations work, uninstall clean.

## M11 — Parity pass
Goal: go through every `reference/compare/*.md` "remaining" row and the macOS app side by side; fix or record.
Accept: PROGRESS.md has a final parity table.

---

## Working method (every milestone)
1. State the milestone plan in ≤10 lines in chat.
2. Port tests → implement → `dotnet test` → run the app → manual checklist.
3. Use subagents for independent sub-parts only when the user allows; never two agents on the same files.
4. Record: what works, what doesn't, what was verified and how, next step — in PROGRESS.md. Commit.

## Risks to watch
- WinUI 3 rendering of large images: use tiling or mipmaps above ~16 MP.
- MuPDF thread-safety: one context per thread, clone for workers.
- HEIC/AVIF need optional codecs; the app must degrade gracefully.
- RegisterHotKey(Space) must never stay registered outside Explorer focus.
- High-DPI: everything in DIPs; test at 100 %, 150 %, 200 %.
