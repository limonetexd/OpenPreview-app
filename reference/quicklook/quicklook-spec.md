# Quick Look (spacebar preview) behaviour spec — macOS 15.7, QuickLookUI.framework

Source: QuickLookUI and QuickLook extracted from the dyld shared cache (`ipsw dyld extract`), decompiled with REA/Hopper.
Selector names resolved from the cache string pool (`ipsw dyld dump`). O = observed in code, I = inferred / Apple docs.

## Architecture (O)
- Finder hosts `QLPreviewPanel` (shared singleton, `+sharedPreviewPanel`), driven by `QLPreviewPanelController`.
  The host supplies items through a data source and the source icon frame through a delegate.
- Rendering happens out of process: `QuickLookUIService.xpc` plus Quick Look extensions (`QLRemoteDisplayBundle`).
  Built-in display bundles cover images, PDF and text, plus `QLImageAndTextDisplayBundle` and a custom-bundle path.
- Main classes and method counts: QLPreviewView (462), QLPreviewPanelController (455), QLDisplayBundle (327),
  QLPreviewPanel (161), QLIndexSheetView (102), QLFullscreenController (95), QLSeamlessDocumentOpener (79), QLTimeSlider (55).

## Opening and closing (O)
- Opens with an effect that zooms from the item's on-screen frame: `_openWithEffect:willOpen:toFullscreen:`,
  `_scaleEffectForItemFrame:isClosing:`, `_scalePopEffectForItemFrame:` (pop when there is no source frame).
- Closes with the reverse effect: `closeWithEffect:ignoreDirtyDocumentState:canToggle:force:`.
  Space and Esc both close (canToggle). A dirty (edited) document is respected unless forced.
- "Seamless" opening in the real app: QLSeamlessDocumentOpener hands the preview window over to the app (`appURLForOpening`).
- `autosizesAndCenters`: the panel sizes to the content and centers itself. `_standardFrame` comes from the display bundle.

## Keyboard (O: `-[QLPreviewPanelController _defaultUserActionForEvent:]`, `_performUserAction:forEvent:`, `-[QLPreviewView keyDown:]`)
| Key | Action |
|---|---|
| Space, Esc | close with the zoom-back effect (Space toggles) |
| Return / double-click | open the item in its default app (`previewView:doubleClickedOnPreviewItem:`) |
| Left/Right (and Up/Down with several items) | previous/next item, `showItemWithDelta:transition:` |
| Up/Down, Page Up/Down, Home/End (multi-page docs) | page navigation (`needsPageControl`, `setCurrentPage:`) |
| Cmd +/- (keypad 0x45/0x4E too), Cmd 0, Cmd 9 | zoom in/out, actual size, fit (`zoomWithAction:`, gated by `zoomActionsEnabled`) |
| Cmd L / Cmd R | rotate left/right (`rotateEnabled`) |
| Option-Space (I) and the button | full screen (`enterFullscreen:` / `exitFullscreen`) |
| Cmd-Return (I) / index button | index sheet grid of all items (`activate/deactivateIndexSheetWithAnimation:`) |
| Space with media | play/pause (`setPlaying:`) |
| Tab | moves focus into the preview (makeFirstResponder) |
| Text selection keys | forwarded to the preview (`forwardTextSelectionModification:`) |

## Toolbar / controls (O: KVO keys on QLPreviewPanelController)
- "Open with <App>" button with the app icon and a menu of other apps (`openButtonTitle`, `openingApplicationIcon`,
  `openButtonMenuProvider`).
- Share (`enableSharing`), Markup (`markupEnabled`, `inMarkup`), Rotate (`rotateEnabled`), Trim for video/audio
  (`trimmingSupported`), Visual Look Up (`visualSearchSupported`), full screen button, index sheet button.
- Media: play control, time slider (QLTimeSlider), volume, remaining time.
- Multi-page documents: page navigation view (QLPreviewPageNavigationView).

## What to rebuild on Windows
1. Viewer window: borderless and centered, sized to the content (the `autosizesAndCenters` rule), zooming in from
   the file's icon rectangle and back out on close.
2. The key table above, the toolbar above, the index-sheet grid for several files, full screen and slideshow.
3. Host integration: Explorer does not offer a spacebar hook, so see the notes in README.
