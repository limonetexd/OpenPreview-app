# Testing OpenPreview

Unit tests (core engine): `swift test --scratch-path .build-test`

Headless UI checks (no permissions needed). Build your own copy, then run snapshot mode:

    SCRATCH=.build-NAME OUT=build-NAME scripts/bundle.sh debug
    build-NAME/OpenPreview.app/Contents/MacOS/OpenPreview -PVPDFSupressPDFRedactionAlertKey YES \
      --snapshot /tmp/out-NAME Tests/Fixtures/sample.pdf --do toggleMarkupToolbar --do selectShapeTool:2 --do drag:80,500,260,620

`--do` actions (run in order, then every window is captured to PNG and the process exits):
- any menu action selector without the colon, optionally `:tag` (e.g. `selectShapeTool:4`, `setSidebarMode:3`, `rotateRight`)
- `drag:x1,y1,x2,y2[,1]` and `click:x,y[,clickCount]` in image pixels (origin bottom-left) or PDF page points of the current page; real events go through the view's own tracking loops
- `key:esc`, `key:delete`, `key:<char>`; `search:<text>` (PDF)

Output prints document state (markup shapes, PDF annotations per page, sidebar summary). PDF page content is not visible in window
captures (PDFKit tiles are IOSurfaces); a `-page.png` rendering of the current page is written instead.
MarkupKind tags: rectangle 0, roundedRectangle 1, oval 2, line 3, arrow 4, star 5, speechBubble 6, text 7, sketch 8, mask 9, loupe 10.
Fixtures: `Tests/Fixtures` (sample.pdf 4 pages with outline, transparent.png, photo.jpg with EXIF orientation 6 + GPS, frames.tiff 3 frames).
