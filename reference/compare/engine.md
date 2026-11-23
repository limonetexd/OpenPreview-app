# Engine-level comparison (lead)

| Preview behaviour | Evidence | Before | Status |
|---|---|---|---|
| Redaction removes only covered content, keeps other text real | PDFKit (extracted from dyld cache with ipsw): -[PDFDocument writeToConsumer:withOptions:] calls CGPDFContextSetRedactionPath with -[PDFPage createRedactionPath] built from /Subtype /Redact annotations | rasterised whole page (+OCR) | fixed: real /Redact annotations, PDFKit writer does the removal; unit + app test |
| Redaction mark appearance in saved files | +[PDFAnnotationDrawing drawWithBox:inContext:withRedactAnnotation:]: grey fill 0.65, 0.333 stroke 1 pt, X | black squares (dropped by writer: intersectsWithRedactionPath) | matched (same writer); on screen drawn black like AK |
| Content deleted when the document closes | Localizable PDFRedactionWarningInfo | saved on every autosave + raster at close | close() performs the final save |
| Annotation author only when "Add name to annotations" is on | Prefs PVGeneralUseUserName; PDFKit defaults userName to the full account name | leaked full name into every annotation | fixed (PDFContainer.add, PDFTools.makeRedaction) |
| Unchanged images are not re-encoded on save | -[PVImageContainer writeElementsAtIndexes:asImageType:toDataConsumer:...] checks hasVisibleChangesComparedToSource / hasImageChanges | always re-encoded | fixed: original bytes, or CGImageDestinationCopyImageSource for GPS removal |
| Rotate/flip of a JPEG/HEIC saves by rewriting the EXIF orientation | same method compares EXIFOrientation with sourceEXIFOrientation (flattenEXIFOrientation option) | pixels re-encoded | fixed: orientation detected (8 candidates), composed with the file's tag, written losslessly |
| HDR gain map carried through saves | gainImageForSavingWithFlattenedEXIF:, pv_gainImageAuxiliaryDataInfo, gainImageWithEdits: | dropped on re-encode | partial: kept by the lossless paths; lost when pixels are edited (remaining) |
| PDF export Quartz filters and OCR text | writeToConsumer reads "QuartzFilter" and PDFDocumentSaveTextFromOCROption | missing | fixed by panels agent with these facts |
