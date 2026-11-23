# Observed Preview behaviour (REA/Hopper + otool, Preview 11.0 / 1069.7.1, x86_64 slice)

Tools: `tools/annotate_disasm.py` (selector/cfstring/double annotation), REA `batch_decompile`, `decode_interface_builder`.

## Instant Alpha (TRWand, SFDAMSeedFill, -[PVIKImageView2 _trackSelectMagicWand:])
- Seed = clicked pixel (image coords, y flipped: row = height - y). Seed colour = ARGB int at seed.
- Integer tolerance t = trunc(tolerance * 255). Pixel joins if |dR|<=t && |dG|<=t && |dB|<=t (alpha ignored).
- Span-stack scanline fill, 4-connected, 1-bit visited bitmap, output 8-bit gray mask.
- While dragging: tolerance = min(1, hypot(drag in view points) / 150). Red overlay layer masked by wand image.
- Mouse up: mask -> Potrace -> CGPath -> becomes the current *selection* (createdWithExtractionTool). Delete clears it.

## Adjust Color (PVAdjustColor, PVCIFilterStack)
- Keys -> filters: contrast,saturation -> CIColorControls(inputContrast,inputSaturation); gamma -> CIGammaAdjust.inputPower;
  sepia -> CISepiaTone.inputIntensity; sharpness -> CISharpenLuminance.inputSharpness; exposure -> CIExposureAdjust.inputEV;
  highlight/shadow -> CIHighlightShadowAdjust(inputHighlightAmount,inputShadowAmount);
  levelsShadowThreshold/levelsHighlightThreshold -> kernel rgb=(rgb-lo)/(hi-lo) (unpremultiplied);
  temperature/tint -> CIColorMatrix built by chromatic adaptation (below).
- Order: CIColorControls first, then levels kernel, then the rest.
- Slider ranges (nib): exposure -2..2 (0); contrast -1..1 (0) via range transformer model 0.3/1/4;
  highlights -1..-0.3 (-1, negated -> amount 1..0.3); shadows 0..1 (0); saturation 0..2 (1);
  temperature 3500..6500 (5000); tint -150..150 (0); sepia 0..1 (0); sharpness -1..1 (0) smooth scalar.
- Range transformer: exponent = 1 + 4*smoothing. ui = uiN +/- uiRange * (|m-mN|/mRange)^(1/exp).
  Contrast (0.3,1,4 | -1,0,1 | s 0.6); Gamma (0.1,1,3 | 0,0.5,1 | s 0); SmoothScalar (-1,0,1 | -1,0,1 | s 0.6).
- Temperature matrix: RGB primaries r(0.63,0.34) g(0.295,0.605) b(0.155,0.077), white D65 (0.3127,0.329) -> M.
  Source white xy(T, tint); Bradford adapt to D50 (0.9642,1,0.8249). Result M^-1 * A * M. Neutral T = 5000.
  xy(T): T clamp [2000,50000], T' = T*1.4388/1.438, w=1000/T';
  T<4500: x=-0.6734w^2+1.0874w+0.15259; T<7000: x=-4.607w^3+2.9678w^2+0.09911w+0.244063;
  else x=-2.0064w^3+1.9018w^2+0.24748w+0.23704.
  y = x>0.35 ? -1.3295x^3-1.05x^2+2x-0.15247 : -3x^2+2.87x-0.2751.
  Tint: clamp [-150,150]; offset in uv along locus normal, DNG scale -3000 (exact formula partly unread).
- Auto Levels: 256-bin histogram, clip AutoLevelsLow/HighThreshold = 0.007 each side; lo/hi = bin/255.

## Zoom (-[PVWindowController doZoomIn:], sub_100075b87)
- Round to 3 decimals, snap to 1.0 within 0.995..1.005, then next table entry:
  0.05 0.1 0.15 0.2 0.3 0.4 0.5 0.75 1 1.5 2 3 4 6 8 10 15 20.

## Adjust Size (PVImageSizer)
- Fit-into presets: 320x240, 640x480, 800x600, 1024x768, 1280x1024, 1280x720, 1920x1080, Other.
- Units: pixels, percent, inches, cm, mm, points; resolution pixels/inch, pixels/cm. Keys: constrainProportions, resample.

## Menus: reference/current/mainmenu-structure.txt (exact shortcuts). Toolbar: reference/current/toolbar-items.txt
- Default toolbar: view, inspector, zoom, share, flexible, markup, rotate, edit_banner(markup), form_filling, search.
- Prefs keys: PVImageOpensNewWindowPerDocument, PVImageRespectDPIForScaleMode, kPVPDFDefaultPageViewModeOption,
  kPVPDFLogicalPagesOption, kPVPDFRememberPageOption, PVPDFRespectScreenDPIForScale, PVGeneralWindowBackgroundColor_v4,
  PVGeneralUserName, PVGeneralUseUserName, PVShowImageBackground, PVContactSheetThumbnailSize (120).

## PDFKit redaction engine (PDFKit extracted from the dyld shared cache with `ipsw dyld extract`, decompiled in REA/Hopper)
- -[PDFAnnotation isRedaction]: AK redaction rect annotation, or /Subtype == /Redact.
- -[PDFPage createRedactionPath]: union of each redaction annotation's path (or bounds); nil if empty.
- -[PDFDocument writeToConsumer:withOptions:] per page: CGPDFContextBeginPage; CGPDFContextSetRedactionPath(createRedactionPath);
  draw page content (CoreGraphics drops content under the path while re-encoding); reset path; draw; re-emit annotations;
  CGPDFContextEndPage. So any public save (dataRepresentation / write(to:)) of a page with a /Redact annotation removes the
  covered text, vectors and images and keeps everything else as real content. Verified by probe and unit test.
- Same writer reads option keys "QuartzFilter" (applied to the output context), PDFDocumentBurnInAnnotationsOption and
  PDFDocumentSaveTextFromOCROption.
- -[PDFPage addRedactionFromRectangularSelectionWithRect:] only works with the AnnotationKit page adaptor set up (PDFView).
- Preview strings: "Redacted content is permanently removed." / "Any content marked for redaction will be permanently deleted
  when the document is closed." OpenPreview: RedactionAnnotation (/Redact, drawn black), black fill squares added at close.
