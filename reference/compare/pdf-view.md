# PVPDFView vs OpenPreview (PDFContent.swift)

| Preview behavior | Evidence | Ours before | Status |
|---|---|---|---|
| Marquee has 8 handles, resize | PVPDFSelectionRect handleUnderPoint:inView:, trackSelectionResize:usingHandle: | create only | fixed |
| Drag marquee by inside, clamped to page | downSelectTool:, trackSelectionDrag: | none | fixed |
| Marquee drawn white + black 4pt dashes, handles | PVPDFSelectionRect drawInView:forPage: (4.0, white/black strokes) | blue dashed | fixed |
| Handle/inside cursors (resize, openHand/closedHand) | marqueeCursorForMouseLocation:, cursorForHandle: | crosshair only | fixed (corners use crosshair; no public diagonal cursor) |
| Arrow keys move marquee 1pt, Shift 10pt | keyDown: (10.0, 1.0), moveSelectionHorizontal:vertical: | none | fixed |
| Zoom to Selection uses marquee, 10pt margin | zoomToSelection (marquee, marqueePage, 10.0) | text selection only, 0.9 | fixed |
| Default annotation font = 12 / fit zoom | defaultAnnotationFontSize (zoomToFitZoomFactor, 12.0) | 12 / current zoom | fixed |
| Tool change clears marquee | setToolMode: clearSelection | kept | fixed |
| Copy with marquee: PDF + TIFF on pasteboard | copy: (dataRepresentation, TIFFRepresentation) | text only | fixed |
| Copy/cut/paste/duplicate annotations, paste validated by pasteboard changeCount | copy:/cut:/paste:/duplicate:, ivars _pasteboardChangeCount/_pasteCascade* | missing | fixed (cascade offset 10pt is a guess) |
| copyLink: copies link URL under selection | copyLink: (annotationAtPoint, URL) | missing | fixed (no menu item wired) |
| Rotate gesture rotates page under pointer by 90 | rotateWithEvent: (90.0/-90.0) | missing | fixed (45 deg threshold assumed) |
| Redaction creation uses /Redact annotation | lead request | marker square | fixed (PDFTools.makeRedaction) |
| Note popups in gutter with leader lines | PVPDFPopupManager positionPopups:/bezierPathFromTurnPoints: | NSPopover | infeasible/remaining (large) |
| Data detectors, displaysLinks, loupe, soft proof, Move/scroll tool | runDataDetectorsForVisiblePages, setDisplaysLinks:, addLoupe, softProof | none | remaining |
| Marquee: Shift constrain, Select All = page, pages-sidebar interplay | resizeByMovingHandle:withModifiers: | none | remaining |
| Esc/Return/double-click text editing details (AnnotationKit) | startEditingTextAnnotation:editorResizes: | partial | remaining |

## Wave 2 (PDFContent.swift / Inspector.swift)

| Preview behavior | Evidence | Status |
|---|---|---|
| Automatic Selection: text over text, marquee elsewhere | PVPDFView defaultToolMode/supportsToolMode (no body to read); mapped onto our `.textSelection` tool (no new Tool case), decided by `selectionForWord(at:)` hit | fixed; snapshot: drag on text keeps page size after cropToSelection, drag on blank makes a marquee |
| Shift-constrained marquee | resizeByMovingHandle:withModifiers: | fixed (snapshot: Shift drag gives a square, clamped to page) |
| Note popups in gutter with leader line, note-coloured sticky, radius 2 | PVPDFPopupManager positionPopups:inRect:, lineColorForPopup:parentAnnotation: (highlight = red, else hue/brightness*0.9), PVPDFPopupStickyNoteView _commonInit; fill/border from AnnotationKit AKAnnotationTheme.plist yellow note_fill_color | partial: editor is now a sticky view in the side gutter with a leader line; no multi-popup stacking, no always-visible popups; not visible in snapshot (window capture) |
| Data detectors | runDataDetectorsForVisiblePages has an empty body in the disassembly (delegates to private DataDetectors); NSDataDetector used instead | fixed: link/phone/date/address, hover highlight + hand cursor, click opens URL/tel:/Maps/calshow:; not verified by snapshot (needs real mouse-move) |
| Loupe on PDFs | loupeMagnificationLevelMin/Max/Default = 1.25/4/1.75, loupeMagnifiedSizeDefault 240x120 (x zoom), newLoupeImageInRect: radius 7.5, 5 pt black + 3 pt rgb(.933,.929,.949) strokes | partial: Show Magnifier toggles a loupe following the pointer (page re-rendered at 1.75x); fixed size, no pinch/level change; not verified visually |
| Underline/strike colour | AnnotationKit AKAnnotationTheme.plist: themes.underline.highlight_color = rgb(236,40,20); no strike theme (note_strikethrough_color 217,11,0 is for note text) | fixed: both use (236,40,20) instead of systemRed (strike colour inferred) |
| More Info sub-tabs | PVInspectorImageMetaDataController updateTabs/updateTableItems/tabView:didSelectTabViewItem: (one tab per metadata dictionary, remembered in PVInspectorTabForMetaData, GPS tab calls updateGPS) | fixed (snapshot: General/Exif/TIFF/GPS/JFIF) |
| Contact sheet size/zoom/open | zoomContactSheetIn/Out (x1.3), contactSheetThumbnailDefaultSize | fixed: 120 default, zoomIn:/zoomOut: on the grid (120 -> 156 verified), pinch, +/- keys, Return/double-click opens; size persisted as PVContactSheetThumbnailSize (key name is ours). Also fixed a crash when opening the sheet (makeItem on the registered class threw) |
