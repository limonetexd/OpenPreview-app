# Windows port plan

Start here in a new Claude Code session on the Windows PC. The macOS app (`macos/`) is the reference implementation.
`reference/` holds everything learned from Preview and Quick Look.

## Read first
1. `reference/current/behavior-spec.md`: observed Preview behaviour (Instant Alpha, Adjust Color math, zoom table, redaction).
2. `reference/compare/*.md`: what OpenPreview matches and what is still missing, per area.
3. `reference/quicklook/quicklook-spec.md`: the spacebar preview.
4. `reference/current/mainmenu-structure.txt` and `toolbar-items.txt`: menus, shortcuts and toolbar.
5. `macos/Sources/PreviewCore`: platform-neutral algorithms to port 1:1 with their unit tests (`macos/Tests`).

## Components
| Piece | macOS today | Windows plan |
|---|---|---|
| Core algorithms | PreviewCore (Swift) | C# library `PreviewCore`, port the tests first |
| Image decode/encode + metadata | ImageIO | WIC (Windows Imaging Component), incl. HEIC/WebP codecs from the Store |
| Colour adjustments | Core Image | Port the formulas to a WIC/Direct2D effect chain or plain SIMD code |
| PDF engine (render, annotations, save) | PDFKit | MuPDF (AGPL), one engine for everything |
| PDF redaction | PDFKit writer + /Redact | MuPDF `pdf_redact_page`: removes content under /Redact like PDFKit's writer |
| App UI | AppKit | WinUI 3 (.NET 8). Fallback WPF if WinUI blocks something |
| Spacebar preview | Quick Look | `OpenPreview.Peek` helper (below) |
| Explorer preview pane / thumbnails | Quick Look extensions | IPreviewHandler + IThumbnailProvider COM servers |

## Spacebar helper (no global keyboard hook)
1. `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` tells us when an Explorer window (`CabinetWClass`) is in front.
2. Only then `RegisterHotKey(VK_SPACE)`, unregistered as soon as Explorer loses focus. Skip it while a rename edit
   box or the address bar has focus (check the focused window class through UI Automation or GetGUIThreadInfo).
3. On Space: IShellWindows → the window's IShellBrowser → IFolderView2 → selected items (paths, icon rectangles).
4. Show the borderless viewer sized to the content and zoomed from the item's rectangle; use the key table from the spec.
5. Ship as a tray app with an on/off switch. It can also hand off to PowerToys Peek if that's installed.

## Decisions for the Windows session
- PDF engine: MuPDF, decided. Its AGPL means distributing OpenPreview requires publishing its source; fine for this
  personal/open project. Keep /Redact marks until close, like Preview.
- Signing: helper + COM handlers need an installer (MSIX or WiX). Keep the viewer usable without the helper.

## Order
1. PreviewCore port + tests (Instant Alpha, ColorAdjustments/WhiteBalance, ZoomSteps, Markup, Lasso).
2. Image viewer/editor window (open, zoom, rotate, crop, markup, Adjust Color/Size, save with WIC).
3. PDF viewer (MuPDF): pages, thumbnails sidebar, search, annotations, save.
4. Spacebar helper, then preview handler + thumbnail provider.
5. Remaining gaps listed in `reference/compare`.
