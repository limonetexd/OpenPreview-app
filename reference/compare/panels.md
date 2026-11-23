# Panels comparison (Preview 1069.7.1 vs OpenPreview)

| # | Preview behavior | Evidence | Ours before | Status |
|---|---|---|---|---|
| 1 | Levels knobs display-referred: model = knob^2.2 (PVExponentiationTransformer 2.2; transformed = pow(x,1/exp)) | disasm 0x100045e6b/ed3, -[PVAdjustColor init], autoLevelsForMediaElement | knob stored linearly | fixed (AdjustColor.swift) |
| 2 | Histogram slider keyboard: arrows 0.01, tab/shift-tab switch knob | PVHistogramSlider keyDown:, awakeFromNib | mouse only | fixed |
| 3 | Fixed title "Adjust Color" | PVAdjustColor.loctable | title with file name | fixed |
| 4 | White point dropper (whitePointDropper: -> contentView.inEyeDropperMode) | -[PVAdjustColor whitePointDropper:], interceptEvent: | absent | remaining (needs image-view sampling hook in ImageContent) |
| 5 | Adjust Size: resample off -> pixels/percent disabled, W/H edits change resolution only | PVImageSizer setResample:, setWidth | edits ignored | fixed |
| 6 | Fit into: constrain on = fit inside box, off = exact WxH; separators; "Custom" (fitIntoOther) | updateUsingFitIntoPreset, fitIntoPresets | always fit | fixed |
| 7 | "Resulting Size": "%@ (was %@)" + alternate "W x H unit" button cycling units; tooltip "Maintain aspect ratio" | alternateSizeString, dimensionFormatString | raw bitmap bytes | fixed (size is estimate, Preview encodes async) |
| 8 | Inspector tab sets: image General/More/Keywords/Annotations; PDF General/Keywords/Encryption(lock)/Crop(crop)/Annotations; titles "<tab> Inspector"; "No document" | showPanelSetForContentKind:, strings 25723-25736 | 4 text tabs, no Keywords/Encryption | fixed (icon tabs) |
| 9 | Keywords tab, undo Add/Remove/Rename Keyword, duplicate alert, "No Keywords" | PVInspectorKeywordsController, loctables | absent | fixed (IPTC / PDF Keywords attr) |
| 10 | Encryption tab | PVInspectorPDFEncryptionController (uses private PDFEncryptionOptionsViewer) | rows in General | partial: read-only state + Permissions button |
| 11 | Annotations: Page/Type/Author/Date columns + note editor "Click to add note" | PVInspectorAnnotationsWithNoteEditor | k/v list | fixed (Date column narrow; placeholder not shown) |
| 12 | Assign Profile: "Assign ColorSync Profile to Image", "ColorSync Profile:", first item "Existing Profile in Image", OK/Cancel | PVProfileSelector.loctable | different text | fixed (not snapshot-captured) |
| 13 | Preferences: window matrix lives in Images pane; General = background + Reset; PDF pane has own 100% scale (PVPDFRespectScreenDPIForScale); "On opening documents:" | PVPreferencesController ivars, loctable | misplaced / missing | fixed |
| 14 | Export PDF: QuartzFilter option, OCR text option | lead's facts | Reduce File Size only | fixed (popup + checkbox; unverified end-to-end) |
| 15 | Signatures: remove confirmation prompt | RemoveSignaturePrompt | none | fixed; create sheet lacks camera/iPhone/Clear: remaining |
| 16 | Slideshow close icon xmark.circle | strings | xmark | fixed |
| 17 | Contact sheet thumbnail size pref (120) / zoom slider | PVContactSheetThumbnailSize | fixed 120 | remaining |
| 18 | More Info sub-tabs (General/Exif/TIFF/GPS) with Show in Maps | PVInspectorImageMetaData | flat list | remaining |
| 19 | Permissions sheet exact layout (PDFEncryptionOptionsViewer) | private class | custom alert | infeasible |
| 20 | PDF view-mode popup has no "Automatically" item (3 titles in loctable) | PVPreferences.loctable | has it | remaining (Prefs index semantics in Tools.swift) |
