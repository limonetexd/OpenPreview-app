# Image canvas: Preview 1069.7.1 vs OpenPreview (PVIKImageView2 area)

| Preview behavior | Evidence | Ours before | Status |
|---|---|---|---|
| Paste puts the pasteboard picture in as a movable image annotation; undo string "Paste Image" | -[PVIKImageView2 paste:] (strings "Paste Image", "PVSDRTIFFPboardType", "Apple PNG pasteboard type"), _addImageAnnotation: (centred in visibleRect) | no Paste at all | fixed (rectangle shape with imageData; menu validates pasteboard image) |
| Rect/ellipse selection has 8 resize handles (blue 0.106/0.455/0.796, white stroke) | PVSelectionHandlesLayer _selectionHandleLayer; _trackSelectRect cases 2..9 | none; could only move | fixed |
| Drag inside selection moves it (open/closed hand); lasso/wand masks move too | marqueeCursorForMouseLocation (openHand/closedHand), _trackSelectLasso shiftBy: | rect/ellipse move only, no cursors | fixed (masks via SelectionMask.shifted) |
| Selection points are whole pixels: floor(x+0.5) | pixelAlignedImagePoint: (0.49999999999999994) | fractional rects | fixed |
| "W x H" pill while dragging a selection | PVIVSelectionRect updateDimensionsDisplayAtPoint: ("%i x %i", size 11, radius 5) | none | fixed |
| Arrow keys move selection 1 px (Shift 10); with no selection scroll 10 pt | keyDown: (keycodes 0x7b-0x7e, setBoundingRect:, scrollByAmount:, 10.0) | only nudged markup | fixed (not snapshot-verifiable: harness has no arrow keys; logic unit-trivial) |
| Instant Alpha selection shows ants on the region outline (Potrace path) | _trackSelectMagicWand: mask -> TRPotrace -> CGPath | ants on bounding box | fixed (pixel-edge outline; Potrace smoothing not copied) |
| Loupe: default 3.0x, range 1.5-7.5, 100x100 pt source, pinch changes level, pinch zoom off while loupe on | loupeMagnificationLevelDefault/Min/Max, loupeMagnifiedSizeDefault (100.0), setToolMode: setAllowsMagnification | 2.5x, 180 pt circle, fixed | fixed (300 pt circle; Preview uses a separate fading NSWindow: infeasible/not done) |
| Pinch ending within 0.005 of fit re-enables sticky fit | _enableAutoResizingIfWithinEpsilon (0.005) | any pinch disabled fit | fixed |
| Select All switches to a selection tool, honours rotation | selectAll: (setToolMode:, _boundsForSelectAll) | tool unchanged | fixed (rotation n/a: we bake it) |
| Copy publishes PNG + TIFF, masked by selection | copy: (CGImage:cropToRect:withMask:depth:, PNG type) | TIFF only | fixed |
| Delete / Cut clear selected pixels via mask, then clear selection | delete:, cut: = copy: + delete: | same | already matched |
| Instant alpha tolerance drag/150, per-channel | behavior-spec | same | already matched |
| Lasso and Smart Lasso selection tools | _trackSelectLasso:, _trackSelectSmartLasso: (TRPenOutline/TRExtraction), 4 px line | missing | remaining: needs new Tool cases in Tools.swift + markup bar |
| Diagonal resize cursors | resizeAngle45Cursor/135 (private) | crosshair on corners | infeasible (private cursors; macOS 14 target has no frameResize) |
| Zoom to Fit may enlarge small images; fit margin | zoomToFitZoomFactor (IKImageView super) | caps at 100%, 0.98 | unverified (computed in IKImageView) |
| Shape click-without-drag default size; ant speed; Redact | not in PVIKImageView2 (AnnotationKit) | 120 pt | unverified |
| Inspector title for pasted image | n/a | shows "Rectangle" | remaining (Inspector.swift: check imageData != nil) |

Notes: adding a MarkupKind case broke the exhaustive switch in PDFContent.swift:565, so pasted images are `.rectangle` + `imageData`.
Verified at host fidelity: swift build, swift test (24 pass, 4 new in ImageCanvasTests.swift), snapshots in /tmp/oprev-img (a-f).

## Wave 2: Lasso, Smart Lasso, white-point dropper, markup-bar popovers

| Behaviour | Evidence | Status | Verified |
| --- | --- | --- | --- |
| Lasso: freehand path closed on mouse-up becomes selection; drag inside existing selection moves it | -[PVIKImageView2 _trackSelectLasso:] (addCornerPoint:, closePath, shiftBy:) | done; rasterised to SelectionMask (Lasso.swift), Tool.lasso | unit test; snapshot debugLassoCircle (selection 400x400) |
| Smart Lasso: pen stroke (7...45, step 2) along edge, object extracted | _trackSelectSmartLasso:, TRPenOutline (increasePenSize +2 max 45, decreasePenSize -2 min 7), TRExtraction initWithSize:argbData:penOutline:numThreads:alphaData: | approximation (SmartLasso.swift: band = unknown, inside = fg, outside = bg, local-mean colour classification); matting solver not reproduced; pen size keys not wired (default 15 pt) | unit test (red square on blue); snapshot debugSmartLassoCircle |
| White-point dropper | -[PVAdjustColor whitePointDropper:] -> setInEyeDropperMode:; -[PVImageElement setWhiteBalanceFromPoint:] (5x5 sample, sets temperature and tint, undo "White Balance Change") | done; WhiteBalance.solve searches inside slider ranges | unit test (round trip); snapshot: sliders moved after click |
| Markup bar popovers | AnnotationKit AKToolbarView | Shape Style (widths), Border, Fill, Text Style (font, size, colours, Show Colors...) done; dashes/shadow/arrow styles/alignment not implemented (no Markup rendering support) | snapshot popovers |
