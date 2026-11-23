# macOS Preview.app: reverse-engineering report

Target: `/System/Applications/Preview.app`, Preview 11.0 (build 1069.7.1), macOS 15.7.9 (24G830).
Universal Mach-O (x86_64 and arm64e), 5.9 MB bundle, sandboxed, ObjC with some Swift.
Method: static analysis only. Nothing was executed or patched. Apple code and assets are not copied here.
Only interface names, string tables and the published class-dump are used, as a spec for a clean-room rebuild.

## 0. What was already online

| Source | Use |
| --- | --- |
| [w0lfschild/macOS_headers](https://github.com/w0lfschild/macOS_headers) `macOS/Applications/Preview/*` | class-dump headers for Preview 859 to 1018.6.1 (macOS 10.13 to 11). Last push March 2021. Sparse clone of 1018.6.1 is in `reference/headers/`. |
| Apple PDFKit docs and `objc2-pdf-kit` bindings | public API surface of the PDF engine that Preview wraps |
| WebKit `WebPDFView.mm` (opensource.apple.com) | how Apple's own code drives PDFKit |
| Open-source look-alikes: SumatraPDF, Okular, qpdfview, nomacs | feature references for a Windows port, not Preview code |

No public source for Preview exists. Header dumps were available only up to macOS 11, so the current build was dumped locally (section 2).

## 1. Architecture (observed from class hierarchy)

Preview is a thin AppKit shell over system frameworks. The binary has about 6,000 methods. Most real work happens in PDFKit, ImageIO, CoreImage, ImageKit, AnnotationKit and PaperKit.

```
PVApplication : NSApplication            principal class (Info.plist NSPrincipalClass)
PVApplicationDelegate
PVDocumentController : NSDocumentController   opens files, groups them into windows
   PVDocumentOpeningContext                   "own window" vs "same window" grouping
PVMediaContainerBase : NSDocument  (220 methods)  one opened file
 ├─ PVPDFPageContainer           PDF, AI, OFD     -> pdfDocument (PDFKit)
 │   ├─ PVLocalizedPDFBundleContainer
 │   └─ PVPSFileContainer        PostScript/EPS converted to PDF (PVConvertToPDFOperation)
 ├─ PVImageContainer             every ImageIO format, multi-frame (GIF, TIFF, ICNS)
 ├─ PVQuickLookContainer         fallback (PICT and others) via QLPreviewView
 ├─ PV3DContainer
 │   ├─ PVC3DContainer           SceneKit 3D (public.3d-content)
 │   └─ PVHydraContainer         USD/USDZ, glTF/GLB via private Hydra renderer (Metal)
 ├─ PVBlankMediaContainer
 └─ PaperKitContainer (Swift)    new Markup surface
     ├─ PaperKitImageContainer
     └─ PaperKitPDFPageContainer
PVMediaElementBase  one page or frame
 ├─ PVPDFPageElement   wraps PDFPage
 ├─ PVImageElement     (167 methods) image, CIFilter stack, edit ops
 ├─ PV3DCameraElement -> PVC3DCameraElement, PVHydraCameraElement
 ├─ PVQuickLookElement, PVBlankMediaElement
PVWindowController : NSWindowController (736 methods, the hub)
 ├─ PVSplitViewController / PVNSSplitView  sidebar | content | inspector
 ├─ content views: PVPDFView : PDFView, PVIKImageView2 : IKImageView2,
 │                 PVC3DView : SCNView, PVHydraView : MTKView, PVQuickLookView : QLPreviewView
 ├─ sidebar: PVThumbnailSidebarController (159), PVSidebarCollectionView,
 │           PVAnnotationsSidebarController, PVBookmarksSidebarController,
 │           PVSearchResultsController (+ PVSearchResult* item tree)
 ├─ PVToolController          current tool tag, colours, loupe
 ├─ PVFullScreenController    full screen and slideshow (PVTransitionOverlayView)
 ├─ banners: PVBannerController (Swift), PVSearchBanner, PVEditBanner, coaching banners
 └─ toolbar: PVToolbar, PVSegmentedToolbarItem, PVMarkupToolbarItem, PVPageNumberToolbarItem,
             PVPercentTextToolbarItem, PVSearchToolbarItem, PVSharingServicePickerToolbarItem
PVInspectorWindowController   floating inspector: file info, metadata (EXIF/GPS), keywords,
                              annotations, PDF metrics, encryption, 3D info
```

Full listing: `reference/current/Preview-1069.7.1-interfaces.txt` (313 classes, 41 categories, ivars, properties, selectors). JSON form is next to it.

## 2. Subsystems and the framework each one delegates to

| Feature | Preview classes | Framework doing the work |
| --- | --- | --- |
| PDF render, scroll, select, search, outline, forms | PVPDFView, PVPDFPageContainer, PVTextSearchQuery, PVPDFSearchRegularExpression, PVRegionOfInterest* | PDFKit (43 imports); CorePDF layout API (`CGPDFPageGetLayout`, `CGPDFSelectionCreateInRect`) for smart text selection |
| PDF page ops: insert, delete, reorder, merge by drag, rotate | PVThumbnailSidebarController, PVPDFPageElement | PDFKit `PDFDocument` insert, remove, exchange |
| PDF save, encrypt, permissions, Quartz filters | PVInspectorPDFEncryptionController, PVPDFExportPrintingController | PDFKit write options; `QuartzFilter` (Reduce File Size and others); ColorSync |
| Image decode and encode, all formats | PVImageContainer, PVImageElement | ImageIO (98 imports): CGImageSource and CGImageDestination |
| Image view, zoom, selection | PVIKImageView2, PVIVSelection{Rect,Ellipse}, PVMarchingAntsOpenGLLayer, PVSelectionHandlesLayer | ImageKit `IKImageView2` (private), OpenGL marching ants |
| Adjust Colour | PVAdjustColor, PVCIFilterStack, PVHistogramSlider, HistView, PVStretchLevelsFilter | CoreImage: CIExposureAdjust, CIColorControls, CIHighlightShadowAdjust, CIGammaAdjust, CISepiaTone, CISharpenLuminance, CIColorMatrix, CIAreaHistogram (observed strings). Temperature and tint are in the undo list; their filter name was not found as a string. |
| Crop, resize, rotate, flip, mask, overlay, lasso | PVImageEditOperation{Crop,Resize,Rotate,Flip,Mask,Overlay,LassoCrop} | CoreImage filter chains (`filterChainForSourceImage:`), CILanczosScaleTransform |
| Adjust Size dialog | PVImageSizer, PVImageSizeCalculator, PVSizeCalculatorOperation | ImageIO compression estimate |
| Instant Alpha and wand | TRWand, TRExtraction, TRPotrace, TRPenOutline, SFDAMSeedFill | in-binary flood fill with tolerance, Potrace outline |
| Remove Background | (menu and intent) | VisionKitCore `vk_cgImageRemoveBackgroundWithDownsizing` |
| Live Text and data detectors on images | PVRegionOfInterestPageAnalyzer | VisionKitCore `VKCImageAnalyzer` |
| Markup: shapes, arrows, text, notes, signature, highlight, redact, magnifier loupe | PVAKModelReceptionist, PVSignatureMenuController, PVLoupeView, PVInspectorAnnotationsController | AnnotationKit (`AKController`, `AKAnnotation` subclasses); PaperKit `PaperViewController` for the new surface |
| Bookmarks | PVBookmark, PVLegacyBookmark | stored in document view state |
| Print and export as PDF | PVPrintingController, PVPrintingView, PVPrintSettingsSidecar | AppKit printing |
| Import from camera or scanner | PVImageImportController, PVInlineScanViewController | ImageCaptureCore, ImageKit IKCameraDeviceView and IKScannerDeviceView |
| Take screenshot | PVScreenCapturePie, PVScreenCaptureFeedbackPanel | private screencapture entitlement |
| 3D viewing and export | PVC3DView, PVHydraView, PVHydraExportTask, PVHydraExportOptions | SceneKit; Hydra (`HYDRenderer`, `HYDExportParams`) |
| Slideshow, full screen | PVFullScreenController, PVFullScreenOverlayView, PVSlideshowControls | AppKit full screen, CoreAnimation |
| Contact sheet | PVContactSheetDataSource | own layout |
| Touch Bar | PVDFR*Controller | AppKit NSTouchBar |
| "Original or latest version from Mail" banners, form filling coaching | PVOriginalVersionCoachingBanner, PVLatestCoachingBanner, PVFormFillingCoachingBanner | Synapse (`SYDocumentWorkflowsClient`, `SYFormFillingDocumentAttributes`), TipKit |
| Shortcuts actions | AppIntents (315 imports) | Open, Close, Save, Export, Search, Rotate, Flip, Resize, AutoEnhance, RemoveBackground, InsertPage, DeletePage, RotatePage, GetPages, RevealPage, RevealDocument, Bookmark |
| View state per file | `PVMediaContainerBase` `writeViewStateToPersistentStorageForURL:` | zoom, page index, view mode, sidebar state per URL |

## 3. File types (Info.plist)

Editor role: PDF, JPEG, PNG, TIFF, BMP, GIF, TGA, SGI, ICNS, JPEG-2000.
Viewer only: RAW, HEIF, HEIC, AVIF, JPEG-XL, WebP, PSD, OpenEXR, DDS, KTX, ASTC, PVR, PBM, XBM, ICO, MacPaint, FlashPix, fax, Radiance HDR, MPO, PICT (QuickLook), AI, OFD, localized PDF bundles, USD/USDZ, glTF/GLB, SceneKit 3D.
Full table: `reference/current/document-types.json`.

## 4. User-visible surface (from the English string tables)

- Menus (138 items): `reference/current/strings-MainMenu.en.txt`. Covers File (New from Clipboard, Import from Camera or Scanner, Take Screenshot, Export, Export as PDF, Enter Password, Edit Permissions), Edit (Insert page, Delete, Select All, Invert Selection), View (Continuous Scroll, Single Page, Two Pages, Contact Sheet, Thumbnails, Table of Contents, Highlights and Notes, Bookmarks, Slideshow), Go, Tools (Adjust Colour, Adjust Size, Assign Profile, Rotate, Flip, Crop, Remove Background, Show Location Info, Show Magnifier, Annotate, Mask, Redact, Soft Proof), Window, Help.
- Undoable edits (66): `strings-UndoStrings.en.txt`. This is the full list of document mutations the app supports.
- Preferences (29 strings): General (window background, open-files grouping), Images (100% scale), PDF (opening, page mode, logical page numbers, annotation author name).
- Other UI strings (617): `strings-Localizable.en.txt`.
- Known defaults keys: `PVImageOpeningMode`, `PVImgScaleMode`, `PVImageRespectDPIForScaleMode`, `PVImagePrintingScaleMode`, `PVPDFShowNotes`, `PVShowImageBackground`, `PVSidebarViewModeForNewDocuments`, `PVUseExactPhraseSearch`, `PVGeneralUserName`, `PDFShowsCheckerboardBackground`, `kPVPDFDefaultPageViewModeOption`.

## 5. Changes since the last public dump (1018.6.1 to 1069.7.1)

- Added: Hydra USD/glTF viewer and exporter, PaperKit Markup (Swift), banners (Swift PVBannerController), form-filling tips (TipKit), AppIntents, Remove Background, loupe overlay, 3D camera elements.
- Removed: PVTextSearchIndex/Manager (search now goes through PDFKit), PVPSFileConversionOperation (replaced by PVConvertToPDFOperation), popover colour wells, PVPDFPopupPopover.

## 6. Limits of this analysis

- Static only. No runtime trace, so call order and event flow are inferred from names and types.
- Selectors and types are observed; method bodies were not decompiled.
- Classes loaded by name at runtime (for example IKScannerDeviceView) appear only as strings.
- Swift types are seen only through their ObjC-visible classes; pure Swift structs and views are not listed.
- Private frameworks (AnnotationKit, PaperKit, Hydra, VisionKitCore, CorePDF, Synapse) were identified by imports. Their internals were not analysed.

## 7. Reproduce

```bash
lipo /System/Applications/Preview.app/Contents/MacOS/Preview -thin x86_64 -output /tmp/pv_x86
otool -oV /tmp/pv_x86 > /tmp/objc86.txt
python3 -I tools/otool_objc_to_headers.py /tmp/objc86.txt out.txt out.json
```
The arm64e slice uses relative method lists that `otool -oV` cannot follow. Use the x86_64 slice.
