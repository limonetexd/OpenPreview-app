import AppKit
import PDFKit
import PreviewCore

/// PDF content (Preview's PVPDFView host).
final class PDFContentController: NSViewController, ContentController, NSMenuItemValidation {
    let document: PDFContainer
    var toolState: ToolState!
    var onPageChange: (() -> Void)?
    let pdfView = MarkupPDFView()
    private(set) var searchResults: [PDFSelection] = []
    private var searchIndex = -1
    private var observers: [NSObjectProtocol] = []

    init(document: PDFContainer) {
        self.document = document
        super.init(nibName: nil, bundle: nil)
    }

    required init?(coder: NSCoder) { fatalError() }

    override func loadView() {
        pdfView.controller = self
        pdfView.document = document.pdf
        pdfView.autoScales = true
        pdfView.displaysPageBreaks = true
        pdfView.backgroundColor = Prefs.backgroundColor
        applyDefaultPageMode()
        view = pdfView
        view.frame = NSRect(x: 0, y: 0, width: 800, height: 600)
        observers.append(NotificationCenter.default.addObserver(forName: .PDFViewPageChanged, object: pdfView, queue: .main) { [weak self] _ in
            self?.onPageChange?()
        })
    }

    deinit { observers.forEach(NotificationCenter.default.removeObserver) }

    private func applyDefaultPageMode() {
        switch Prefs.defaults.integer(forKey: Prefs.pdfDefaultPageViewMode) {
        case 2: pdfView.displayMode = .singlePage
        case 3: pdfView.displayMode = .twoUp
        default: pdfView.displayMode = .singlePageContinuous
        }
    }

    // MARK: ContentController

    var pageCount: Int { document.pdf.pageCount }
    var currentPage: Int { pdfView.currentPage.map { document.pdf.index(for: $0) } ?? 0 }

    var subtitle: String {
        guard pageCount > 0 else { return document.pdf.isLocked ? "Locked" : "" }
        if Prefs.defaults.bool(forKey: Prefs.pdfLogicalPages), let label = pdfView.currentPage?.label {
            return "Page \(label) (\(currentPage + 1) of \(pageCount))"
        }
        return "Page \(currentPage + 1) of \(pageCount)"
    }

    func goToPage(_ index: Int) {
        guard let p = document.pdf.page(at: max(0, min(index, pageCount - 1))) else { return }
        pdfView.go(to: p)
    }

    func toolChanged() { pdfView.toolChanged() }
    func styleChanged() { pdfView.applyStyleToSelection() }

    func reloadContent() {
        if pdfView.document !== document.pdf { pdfView.document = document.pdf }
        pdfView.layoutDocumentView()
        pdfView.needsDisplay = true
        pdfView.refreshBookmarkRibbons()
    }

    func viewState() -> [String: Any] {
        ["page": currentPage, "scale": pdfView.scaleFactor, "auto": pdfView.autoScales, "mode": pdfView.displayMode.rawValue]
    }

    func restore(viewState s: [String: Any]) {
        if document.pdf.isLocked {
            DispatchQueue.main.async { NSApp.sendAction(NSSelectorFromString("enterPassword:"), to: nil, from: self) }
            return
        }
        if let m = s["mode"] as? Int, let mode = PDFDisplayMode(rawValue: m) { pdfView.displayMode = mode }
        if let auto = s["auto"] as? Bool, !auto, let z = s["scale"] as? CGFloat { pdfView.scaleFactor = z }
        if Prefs.defaults.bool(forKey: Prefs.pdfRememberPage), let p = s["page"] as? Int { goToPage(p) }
        pdfView.refreshBookmarkRibbons()
    }

    // MARK: View menu

    @objc func setPageViewMode(_ sender: Any?) {
        switch (sender as? NSMenuItem)?.tag {
        case 1: pdfView.displayMode = .singlePageContinuous
        case 2: pdfView.displayMode = .singlePage
        case 3: pdfView.displayMode = .twoUp
        default: break
        }
    }

    @objc func zoomIn(_ sender: Any?) { setScale(ZoomSteps.zoomIn(from: pdfView.scaleFactor)) }
    @objc func zoomOut(_ sender: Any?) { setScale(ZoomSteps.zoomOut(from: pdfView.scaleFactor)) }
    @objc func zoomToActualSize(_ sender: Any?) { setScale(1) }
    @objc func zoomToFit(_ sender: Any?) { pdfView.autoScales = true }

    @objc func zoomToSelection(_ sender: Any?) {
        // Preview (-[PVPDFView zoomToSelection]) zooms to the rectangular marquee, falling back to text here.
        let page: PDFPage, r: CGRect
        if let m = pdfView.marquee, let mp = pdfView.marqueePage { page = mp; r = m }
        else if let sel = pdfView.currentSelection, let sp = sel.pages.first { page = sp; r = sel.bounds(for: sp) }
        else { NSSound.beep(); return }
        guard r.width > 0, r.height > 0 else { NSSound.beep(); return }
        let avail = pdfView.bounds.size
        setScale(min((avail.width - 20) / r.width, (avail.height - 20) / r.height))
        pdfView.go(to: r, on: page)
    }

    private func setScale(_ s: CGFloat) {
        pdfView.autoScales = false
        pdfView.scaleFactor = min(max(s, ZoomSteps.minimum), ZoomSteps.maximum)
    }

    @objc func toggleContactSheet(_ sender: Any?) {
        guard let wc = view.window?.windowController as? DocumentWindowController else { return }
        ContactSheet.toggle(in: wc)
    }

    // MARK: Go menu

    /// Tools > Show Magnifier (-[PVPDFView loupeEventPeek:mouseLocation:]).
    @objc func toggleMagnifier(_ sender: Any?) { pdfView.toggleLoupe() }

    @objc func goToNextPage(_ sender: Any?) { pdfView.goToNextPage(sender) }
    @objc func goToPreviousPage(_ sender: Any?) { pdfView.goToPreviousPage(sender) }
    @objc func goToFirstPage(_ sender: Any?) { pdfView.goToFirstPage(sender) }
    @objc func goToLastPage(_ sender: Any?) { pdfView.goToLastPage(sender) }
    @objc func goBackInHistory(_ sender: Any?) { pdfView.goBack(sender) }
    @objc func goForwardInHistory(_ sender: Any?) { pdfView.goForward(sender) }

    @objc func goToPageNumber(_ sender: Any?) {
        guard let win = view.window else { return }
        let a = NSAlert()
        a.messageText = "Go to Page"
        a.informativeText = "Enter a page number (1–\(pageCount)) or page label."
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 200, height: 24))
        a.accessoryView = field
        a.addButton(withTitle: "OK"); a.addButton(withTitle: "Cancel")
        a.window.initialFirstResponder = field
        a.beginSheetModal(for: win) { [weak self] r in
            guard r == .alertFirstButtonReturn, let self else { return }
            let text = field.stringValue.trimmingCharacters(in: .whitespaces)
            if let n = Int(text) { self.goToPage(n - 1); return }
            for i in 0..<self.pageCount where self.document.pdf.page(at: i)?.label == text { self.goToPage(i); return }
            NSSound.beep()
        }
    }

    // MARK: Pages

    private var targetPages: [PDFPage] {
        let sel = (view.window?.windowController as? DocumentWindowController)?.sidebar.selectedPageIndexes ?? []
        let pages = sel.compactMap { document.pdf.page(at: $0) }
        return pages.isEmpty ? [pdfView.currentPage].compactMap { $0 } : pages
    }

    @objc func rotateLeft(_ sender: Any?) { document.rotate(pages: targetPages, by: -90) }
    @objc func rotateRight(_ sender: Any?) { document.rotate(pages: targetPages, by: 90) }

    @objc func deleteSelectedPages(_ sender: Any?) {
        let idx = targetPages.map { document.pdf.index(for: $0) }.sorted(by: >)
        guard idx.count < pageCount else { NSSound.beep(); return }
        document.undoManager?.beginUndoGrouping()
        idx.forEach { document.removePage(at: $0) }
        document.undoManager?.endUndoGrouping()
    }

    @objc func delete(_ sender: Any?) {
        if let a = pdfView.selectedAnnotation {
            pdfView.selectedAnnotation = nil
            document.remove(a)
        } else {
            NSSound.beep()
        }
    }

    @objc func cropToSelection(_ sender: Any?) {
        guard let rect = pdfView.marquee, let page = pdfView.marqueePage else { NSSound.beep(); return }
        let old = page.bounds(for: .cropBox)
        page.setBounds(rect, for: .cropBox)
        document.undoManager?.registerUndo(withTarget: page) { $0.setBounds(old, for: .cropBox) }
        document.undoManager?.setActionName("Crop")
        pdfView.marquee = nil
        document.updateChangeCount(.changeDone)
        reloadContent()
    }

    @objc func addBookmark(_ sender: Any?) {
        guard let url = document.fileURL else { NSSound.beep(); return }
        BookmarkStore.toggle(page: currentPage, for: url)
        pdfView.refreshBookmarkRibbons()
        (view.window?.windowController as? DocumentWindowController)?.sidebar.reload()
    }

    @objc func printDocument(_ sender: Any?) {
        pdfView.print(with: NSPrintInfo.shared, autoRotate: true, pageScaling: .pageScaleDownToFit)
    }

    @objc override func centerSelectionInVisibleArea(_ sender: Any?) { pdfView.scrollSelectionToVisible(sender) }

    // MARK: Search

    func search(_ text: String) {
        searchResults = text.isEmpty ? [] : Array(document.pdf.findString(text, withOptions: [.caseInsensitive, .diacriticInsensitive]).prefix(2000))
        searchIndex = -1
        pdfView.highlightedSelections = searchResults.isEmpty ? nil : searchResults
        (view.window?.windowController as? DocumentWindowController)?.sidebar.showSearchResults(searchResults, query: text)
        if !searchResults.isEmpty { showResult(0) }
    }

    func showResult(_ i: Int) {
        guard searchResults.indices.contains(i) else { return }
        searchIndex = i
        let sel = searchResults[i]
        pdfView.setCurrentSelection(sel, animate: true)
        pdfView.go(to: sel)
    }

    @objc func performFindPanelAction(_ sender: Any?) {
        let tag = (sender as? NSMenuItem)?.tag ?? 1
        let wc = view.window?.windowController as? DocumentWindowController
        switch tag {
        case 2 where !searchResults.isEmpty: showResult((searchIndex + 1) % searchResults.count)
        case 3 where !searchResults.isEmpty: showResult((searchIndex - 1 + searchResults.count) % searchResults.count)
        case 7:
            if let s = pdfView.currentSelection?.string, !s.isEmpty {
                NSPasteboard(name: .find).clearContents()
                NSPasteboard(name: .find).setString(s, forType: .string)
            }
        default: if wc?.focusSearchField() != true { NSSound.beep() }
        }
    }

    func validateMenuItem(_ item: NSMenuItem) -> Bool {
        switch item.action {
        case #selector(setPageViewMode(_:)):
            let mode: PDFDisplayMode = [1: .singlePageContinuous, 2: .singlePage, 3: .twoUp][item.tag] ?? .singlePage
            item.state = pdfView.displayMode == mode ? .on : .off
            return true
        case #selector(toggleMagnifier(_:)): item.state = pdfView.loupeVisible ? .on : .off; return true
        case #selector(goBackInHistory(_:)): return pdfView.canGoBack
        case #selector(goForwardInHistory(_:)): return pdfView.canGoForward
        case #selector(goToNextPage(_:)), #selector(goToLastPage(_:)): return pdfView.canGoToNextPage
        case #selector(goToPreviousPage(_:)), #selector(goToFirstPage(_:)): return pdfView.canGoToPreviousPage
        case #selector(delete(_:)): return pdfView.selectedAnnotation != nil
        case #selector(cropToSelection(_:)): return pdfView.marquee != nil
        case #selector(zoomToSelection(_:)): return pdfView.marquee != nil || pdfView.currentSelection != nil
        case #selector(addBookmark(_:)):
            let on = document.fileURL.map { BookmarkStore.pages(for: $0).contains(currentPage) } ?? false
            item.title = on ? "Remove Bookmark" : "Add Bookmark"
            return document.fileURL != nil
        case #selector(deleteSelectedPages(_:)): return pageCount > 1
        default: return true
        }
    }
}

/// PDFView with Preview-style markup tools (AnnotationKit's role in Preview is played here).
final class MarkupPDFView: PDFView, NSTextViewDelegate, NSPopoverDelegate {
    weak var controller: PDFContentController!
    var selectedAnnotation: PDFAnnotation? { didSet { needsDisplay = true; if selectedAnnotation !== oldValue { syncStyleFromSelection() } } }
    /// Rectangular marquee (Rectangular Selection tool), in page space.
    var marquee: CGRect? { didSet { needsDisplay = true } }
    var marqueePage: PDFPage?
    private var editor: NSTextView?
    private var editing: PDFAnnotation?
    private var notePopover: NSPopover?
    private var guides: [CGRect] = []
    private var lastTool: Tool?
    private var rotationAccum: CGFloat = 0
    private var cursorArea: NSTrackingArea?
    private var stickyView: StickyNoteView?
    private var leaderView: LeaderLineView?
    var loupe: LoupeView?
    var loupeMag: CGFloat = 1.75          // loupeMagnificationLevelDefault (min 1.25, max 4.0)
    var loupeVisible: Bool { loupe != nil }
    var detectorCache: [ObjectIdentifier: [DetectedItem]] = [:]
    var hoverItem: (page: PDFPage, item: DetectedItem)?
    // Annotation clipboard (Preview keeps _pasteboardChangeCount/_pasteCascadeNumber to validate paste).
    private static var clipboardAnnotation: PDFAnnotation?
    private static var clipboardPage: PDFPage?
    private static var clipboardChangeCount = -1
    private static var cascade = 0

    private var doc: PDFContainer { controller.document }
    private var tools: ToolState { controller.toolState }

    func toolChanged() {
        endEditing()
        if case .textSelection = tools.tool {} else { clearSelection() }
        // -[PVPDFView setToolMode:] calls clearSelection, which also drops the marquee.
        if let l = lastTool, l != tools.tool { marquee = nil }
        lastTool = tools.tool
        window?.invalidateCursorRects(for: self)
    }

    // MARK: Drawing overlays

    override func draw(_ page: PDFPage, to context: CGContext) {
        super.draw(page, to: context)
        drawBookmarkRibbon(on: page, context)
        drawDetectorHover(on: page, context)
        if let m = marquee, marqueePage === page {
            // PVPDFSelectionRect.drawInView: white line under a black 4 pt dashed line, plus 8 handles.
            let w = 1 / scaleFactor
            context.saveGState()
            context.setLineWidth(w)
            context.setStrokeColor(.white)
            context.stroke(m)
            context.setStrokeColor(.black)
            context.setLineDash(phase: 0, lengths: [4 * w, 4 * w])
            context.stroke(m)
            context.setLineDash(phase: 0, lengths: [])
            for h in marqueeHandles(m) {
                let r = CGRect(x: h.point.x - 3.5 * w, y: h.point.y - 3.5 * w, width: 7 * w, height: 7 * w)
                context.setFillColor(.white); context.fill(r)
                context.setStrokeColor(NSColor.darkGray.cgColor); context.stroke(r)
            }
            context.restoreGState()
        }
        if let a = selectedAnnotation, a.page === page {
            let w = 1 / scaleFactor
            context.saveGState()
            context.setStrokeColor(NSColor.controlAccentColor.cgColor)
            context.setLineWidth(w)
            context.stroke(a.bounds.insetBy(dx: -2 * w, dy: -2 * w))
            for p in handles(of: a) {
                let r = CGRect(x: p.x - 4 * w, y: p.y - 4 * w, width: 8 * w, height: 8 * w)
                context.setFillColor(.white); context.fillEllipse(in: r)
                context.setLineWidth(1.5 * w); context.strokeEllipse(in: r)
            }
            context.restoreGState()
        }
        if !guides.isEmpty {
            context.saveGState()
            context.setStrokeColor(NSColor.systemYellow.cgColor)
            context.setLineWidth(1 / scaleFactor)
            guides.forEach { context.stroke($0) }
            context.restoreGState()
        }
    }

    private func handles(of a: PDFAnnotation) -> [CGPoint] {
        guard isResizable(a) else { return [] }
        let r = a.bounds
        return [CGPoint(x: r.minX, y: r.minY), CGPoint(x: r.maxX, y: r.minY), CGPoint(x: r.minX, y: r.maxY), CGPoint(x: r.maxX, y: r.maxY)]
    }

    private func isResizable(_ a: PDFAnnotation) -> Bool {
        [PDFAnnotationSubtype.square.rawValue, PDFAnnotationSubtype.circle.rawValue, PDFAnnotationSubtype.freeText.rawValue]
            .contains(a.type ?? "") || PDFTools.isRedaction(a)
    }

    private func isEditable(_ a: PDFAnnotation) -> Bool {
        let t = a.type ?? ""
        return !["Widget", "Link", "Popup"].contains(t)
    }

    // MARK: Bookmark ribbons (Preview draws a ribbon 10 pt from the page's top-right corner)

    func refreshBookmarkRibbons() { needsDisplay = true }

    private func drawBookmarkRibbon(on page: PDFPage, _ context: CGContext) {
        guard let url = controller?.document.fileURL, let doc = document,
              BookmarkStore.pages(for: url).contains(doc.index(for: page)) else { return }
        let b = page.bounds(for: .cropBox)
        let r = CGRect(x: b.maxX - 10 - 20, y: b.maxY - 10 - 36, width: 20, height: 36)
        let p = CGMutablePath()
        p.move(to: CGPoint(x: r.minX, y: r.maxY + 10))
        p.addLine(to: CGPoint(x: r.maxX, y: r.maxY + 10))
        p.addLine(to: CGPoint(x: r.maxX, y: r.minY))
        p.addLine(to: CGPoint(x: r.midX, y: r.minY + r.height * 0.25))
        p.addLine(to: CGPoint(x: r.minX, y: r.minY))
        p.closeSubpath()
        context.saveGState()
        context.addPath(p)
        context.setFillColor(NSColor.systemRed.cgColor)
        context.fillPath()
        context.restoreGState()
    }

    // MARK: Cursor

    override func resetCursorRects() {
        super.resetCursorRects()
        switch tools.tool {
        case .shape, .sketch, .note, .redact, .signature, .rectangularSelection:
            addCursorRect(visibleRect, cursor: .crosshair)
        case .textSelection: break
        default: break
        }
    }

    // MARK: Mouse

    func pageAndPointPublic(_ event: NSEvent) -> (PDFPage, CGPoint)? { pageAndPoint(event) }
    private func pageAndPoint(_ event: NSEvent) -> (PDFPage, CGPoint)? {
        let v = convert(event.locationInWindow, from: nil)
        guard let page = page(for: v, nearest: true) else { return nil }
        return (page, convert(v, to: page))
    }

    override func mouseDown(with event: NSEvent) {
        window?.makeFirstResponder(self)
        endEditing()
        guard let (page, p) = pageAndPoint(event) else { super.mouseDown(with: event); return }
        let tol = 5 / scaleFactor

        if isMarqueeTool, let m = marquee, marqueePage === page {
            // downSelectTool: handle under point resizes, inside drags, anywhere else starts a new rectangle.
            if let h = marqueeHandles(m).first(where: { $0.point.distance(to: p) <= tol * 1.5 }) {
                trackMarqueeResize(handle: h, page: page); return
            }
            if m.contains(p) { trackMarqueeDrag(from: p, page: page); return }
        }
        if let a = selectedAnnotation, a.page === page,
           let h = handles(of: a).firstIndex(where: { $0.distance(to: p) <= tol * 1.5 }) {
            trackResize(a, handle: h, page: page); return
        }
        if let hit = page.annotation(at: p), isEditable(hit) {
            selectedAnnotation = hit
            if event.clickCount == 2 { beginEditing(hit) } else { trackMove(hit, from: p, page: page) }
            return
        }
        selectedAnnotation = nil
        marquee = nil

        switch tools.tool {
        case .textSelection:
            // Automatic Selection (tag 800): text selection when the click lands on text, rectangular marquee elsewhere.
            if hitsText(on: page, at: p) {
                super.mouseDown(with: event)
                if event.clickCount == 1, currentSelection?.string?.isEmpty != false, let d = detectedItem(on: page, at: p) {
                    showDetectorMenu(for: d, at: convert(event.locationInWindow, from: nil))
                }
            } else {
                clearSelection()
                trackMarquee(from: p, page: page)
            }
        case .highlight(let style):
            // PDFView tracks the whole text drag inside mouseDown, so mark up once it returns.
            super.mouseDown(with: event)
            markUpSelection(style)
        case .rectangularSelection:
            trackMarquee(from: p, page: page)
        case .redact:
            trackNewAnnotation(page: page, from: p, kind: nil, redact: true)
        case .shape(let kind):
            trackNewAnnotation(page: page, from: p, kind: kind, redact: false)
        case .sketch:
            trackInk(page: page, from: p)
        case .note:
            addNote(on: page, at: p)
        case .signature(let i):
            placeSignature(i, on: page, at: p)
        case .instantAlpha, .ellipticalSelection, .lasso, .smartLasso:
            super.mouseDown(with: event)
        }
    }

    /// Automatic Selection: the text tool also drives the rectangular marquee.
    private var isMarqueeTool: Bool {
        switch tools.tool { case .rectangularSelection, .textSelection: return true; default: return false }
    }

    private func hitsText(on page: PDFPage, at p: CGPoint) -> Bool {
        guard let sel = page.selectionForWord(at: p), let str = sel.string, !str.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return false }
        return sel.bounds(for: page).insetBy(dx: -2, dy: -2).contains(p)
    }

    override func mouseUp(with event: NSEvent) {
        super.mouseUp(with: event)
        if case .highlight(let style) = tools.tool { markUpSelection(style) }
    }

    private func dragLoop(page: PDFPage, _ drag: (CGPoint, NSEvent) -> Void) {
        while let e = window?.nextEvent(matching: [.leftMouseDragged, .leftMouseUp]) {
            let p = convert(convert(e.locationInWindow, from: nil), to: page)
            if e.type == .leftMouseUp { break }
            autoscroll(with: e)
            drag(p, e)
        }
    }

    private struct MarqueeHandle { let point: CGPoint; let hx: Int; let hy: Int }

    private func marqueeHandles(_ r: CGRect) -> [MarqueeHandle] {
        var out: [MarqueeHandle] = []
        for hy in [-1, 0, 1] { for hx in [-1, 0, 1] where !(hx == 0 && hy == 0) {
            out.append(MarqueeHandle(point: CGPoint(x: r.midX + CGFloat(hx) * r.width / 2, y: r.midY + CGFloat(hy) * r.height / 2), hx: hx, hy: hy))
        } }
        return out
    }

    private func trackMarqueeResize(handle h: MarqueeHandle, page: PDFPage) {
        guard let start = marquee else { return }
        let box = page.bounds(for: .cropBox)
        dragLoop(page: page) { p, _ in
            var minX = start.minX, maxX = start.maxX, minY = start.minY, maxY = start.maxY
            let q = CGPoint(x: min(max(p.x, box.minX), box.maxX), y: min(max(p.y, box.minY), box.maxY))
            if h.hx < 0 { minX = q.x } else if h.hx > 0 { maxX = q.x }
            if h.hy < 0 { minY = q.y } else if h.hy > 0 { maxY = q.y }
            marquee = CGRect(x: min(minX, maxX), y: min(minY, maxY), width: abs(maxX - minX), height: abs(maxY - minY))
        }
        if let m = marquee, m.width < 2 || m.height < 2 { marquee = nil }
    }

    private func trackMarqueeDrag(from start: CGPoint, page: PDFPage) {
        guard let original = marquee else { return }
        let box = page.bounds(for: .cropBox)
        NSCursor.closedHand.set()
        dragLoop(page: page) { p, _ in
            var r = original.offsetBy(dx: p.x - start.x, dy: p.y - start.y)
            r.origin.x = min(max(r.origin.x, box.minX), box.maxX - r.width)
            r.origin.y = min(max(r.origin.y, box.minY), box.maxY - r.height)
            marquee = r
        }
        NSCursor.openHand.set()
    }

    private func trackMarquee(from start: CGPoint, page: PDFPage) {
        marqueePage = page
        dragLoop(page: page) { p, e in
            var r = CGRect(corner: start, p)
            if e.modifierFlags.contains(.shift) {   // resizeByMovingHandle:withModifiers: Shift constrains to a square
                let s = max(r.width, r.height)
                r = CGRect(x: p.x >= start.x ? start.x : start.x - s, y: p.y >= start.y ? start.y : start.y - s, width: s, height: s)
            }
            marquee = r.intersection(page.bounds(for: .cropBox))
        }
        if let m = marquee, m.width < 2 || m.height < 2 { marquee = nil }
    }

    /// Edge/centre snapping against other annotations on the page (threshold 4 pt, as in Preview).
    private func snapped(_ r: CGRect, page: PDFPage, excluding a: PDFAnnotation) -> CGRect {
        var out = r
        guides = []
        let others = page.annotations.filter { $0 !== a && isEditable($0) }.map(\.bounds)
        let threshold = 4 / scaleFactor
        func best(_ values: [CGFloat], _ targets: [CGFloat]) -> CGFloat? {
            var bestD = threshold, delta: CGFloat?
            for v in values { for t in targets where abs(t - v) < bestD { bestD = abs(t - v); delta = t - v } }
            return delta
        }
        let xs = others.flatMap { [$0.minX, $0.midX, $0.maxX] }, ys = others.flatMap { [$0.minY, $0.midY, $0.maxY] }
        if let dx = best([r.minX, r.midX, r.maxX], xs) {
            out.origin.x += dx
            guides.append(CGRect(x: out.midX, y: 0, width: 0, height: page.bounds(for: .mediaBox).height))
        }
        if let dy = best([r.minY, r.midY, r.maxY], ys) {
            out.origin.y += dy
            guides.append(CGRect(x: 0, y: out.midY, width: page.bounds(for: .mediaBox).width, height: 0))
        }
        return out
    }

    private func trackMove(_ a: PDFAnnotation, from start: CGPoint, page: PDFPage) {
        let original = a.bounds
        var moved = false
        dragLoop(page: page) { p, _ in
            moved = true
            a.bounds = snapped(original.offsetBy(dx: p.x - start.x, dy: p.y - start.y), page: page, excluding: a)
            needsDisplay = true
        }
        guides = []
        if moved {
            let final = a.bounds
            a.bounds = original
            doc.setBounds(final, of: a, name: "Move")
        }
        needsDisplay = true
    }

    private func trackResize(_ a: PDFAnnotation, handle: Int, page: PDFPage) {
        let r = a.bounds
        let anchor = [CGPoint(x: r.maxX, y: r.maxY), CGPoint(x: r.minX, y: r.maxY), CGPoint(x: r.maxX, y: r.minY), CGPoint(x: r.minX, y: r.minY)][handle]
        dragLoop(page: page) { p, _ in a.bounds = CGRect(corner: anchor, p); needsDisplay = true }
        let final = a.bounds
        a.bounds = r
        doc.setBounds(final, of: a, name: "Resize")
    }

    // MARK: Creating annotations

    private var nsStroke: NSColor { tools.strokeColor }

    private func border(_ w: CGFloat) -> PDFBorder {
        let b = PDFBorder(); b.lineWidth = w; b.style = .solid; return b
    }

    /// Preview: default annotation font size is 12 divided by the zoom (so text looks 12 pt on screen).
    /// -[PVPDFView defaultAnnotationFontSize] = 12 / uiZoom(zoomToFitZoomFactor): based on the fit scale, not the current zoom.
    private var defaultFontSize: CGFloat { max(4, (12 / max(scaleFactorForSizeToFit, 0.01)).rounded()) }

    private func makeAnnotation(_ kind: MarkupKind, rect: CGRect, start: CGPoint, end: CGPoint) -> PDFAnnotation {
        let w = tools.lineWidth
        switch kind {
        case .rectangle, .roundedRectangle, .mask, .loupe:
            let a = PDFAnnotation(bounds: rect, forType: .square, withProperties: nil)
            a.color = nsStroke; a.border = border(w)
            if tools.fillColor.alphaComponent > 0 { a.interiorColor = tools.fillColor }
            return a
        case .oval:
            let a = PDFAnnotation(bounds: rect, forType: .circle, withProperties: nil)
            a.color = nsStroke; a.border = border(w)
            if tools.fillColor.alphaComponent > 0 { a.interiorColor = tools.fillColor }
            return a
        case .line, .arrow:
            let pad = max(w * 4, 12)
            let box = CGRect(corner: start, end).insetBy(dx: -pad, dy: -pad)
            let a = PDFAnnotation(bounds: box, forType: .line, withProperties: nil)
            a.startPoint = CGPoint(x: start.x - box.minX, y: start.y - box.minY)
            a.endPoint = CGPoint(x: end.x - box.minX, y: end.y - box.minY)
            a.endLineStyle = kind == .arrow ? .closedArrow : .none
            a.color = nsStroke; a.border = border(w)
            if kind == .arrow { a.interiorColor = nsStroke }
            return a
        case .text:
            let a = PDFAnnotation(bounds: rect, forType: .freeText, withProperties: nil)
            a.contents = "Text"
            a.font = NSFont(name: tools.fontName, size: defaultFontSize) ?? .systemFont(ofSize: defaultFontSize)
            a.fontColor = tools.textColor == .black ? nsStroke : tools.textColor
            a.color = tools.fillColor
            a.alignment = .center
            let b = PDFBorder(); b.lineWidth = 0; a.border = b
            return a
        case .star, .speechBubble, .sketch:
            let path = kind == .star ? MarkupRenderer.starPath(in: rect) : MarkupRenderer.bubblePath(in: rect)
            return inkAnnotation(paths: [NSBezierPath(cgPath: path)], bounds: rect.insetBy(dx: -w, dy: -w))
        }
    }

    private func inkAnnotation(paths: [NSBezierPath], bounds: CGRect) -> PDFAnnotation {
        let a = PDFAnnotation(bounds: bounds, forType: .ink, withProperties: nil)
        a.color = nsStroke
        a.border = border(tools.lineWidth)
        let t = AffineTransform(translationByX: -bounds.minX, byY: -bounds.minY)
        for p in paths {
            let local = p.copy() as! NSBezierPath
            local.transform(using: t)
            local.lineWidth = tools.lineWidth
            a.add(local)
        }
        return a
    }

    private func trackNewAnnotation(page: PDFPage, from start: CGPoint, kind: MarkupKind?, redact: Bool) {
        var current: PDFAnnotation?
        var end = start
        func rebuild(_ p: CGPoint, square: Bool) {
            end = p
            var r = CGRect(corner: start, p)
            if square { let s = max(r.width, r.height); r.size = CGSize(width: s, height: s) }
            if let c = current { page.removeAnnotation(c) }
            let a: PDFAnnotation
            if redact {
                a = PDFTools.makeRedaction(bounds: r)
            } else {
                a = makeAnnotation(kind!, rect: r, start: start, end: p)
            }
            page.addAnnotation(a)
            current = a
        }
        dragLoop(page: page) { p, e in rebuild(p, square: e.modifierFlags.contains(.shift)) }
        guard let a = current ?? {
            // Click without a drag drops a default-sized shape.
            let size: CGFloat = 100 / scaleFactor
            if kind?.isLinear == true {
                rebuild(CGPoint(x: start.x + size, y: start.y), square: false)
            } else {
                end = CGPoint(x: start.x + size, y: start.y - (kind == .text ? size / 3 : size))
                rebuild(end, square: false)
            }
            return current
        }() else { return }
        page.removeAnnotation(a)
        doc.add(a, to: page, name: redact ? "Redact" : "Add \(kind!.title)")
        selectedAnnotation = a
        if kind == .text { beginEditing(a) }
    }

    private func trackInk(page: PDFPage, from start: CGPoint) {
        let path = NSBezierPath()
        path.move(to: start)
        var current: PDFAnnotation?
        dragLoop(page: page) { p, _ in
            path.line(to: p)
            if let c = current { page.removeAnnotation(c) }
            let b = path.bounds.insetBy(dx: -tools.lineWidth * 2, dy: -tools.lineWidth * 2)
            current = inkAnnotation(paths: [path], bounds: b)
            page.addAnnotation(current!)
        }
        guard let a = current else { return }
        page.removeAnnotation(a)
        doc.add(a, to: page, name: "Add Sketch")
    }

    private func placeSignature(_ index: Int, on page: PDFPage, at p: CGPoint) {
        guard SignatureStore.shared.signatures.indices.contains(index) else { return }
        let strokes = SignatureStore.shared.signatures[index].strokes(fittingWidth: 150, centeredAt: p)
        let paths = strokes.map { s -> NSBezierPath in
            let bp = NSBezierPath()
            if let f = s.first { bp.move(to: f) }
            s.dropFirst().forEach { bp.line(to: $0) }
            return bp
        }
        let all = strokes.flatMap { $0 }
        guard let first = all.first else { return }
        var box = CGRect(origin: first, size: .zero)
        all.forEach { box = box.union(CGRect(origin: $0, size: .zero)) }
        let saved = (tools.strokeColor, tools.lineWidth)
        tools.strokeColor = .black; tools.lineWidth = 1.5
        let a = inkAnnotation(paths: paths, bounds: box.insetBy(dx: -4, dy: -4))
        tools.strokeColor = saved.0; tools.lineWidth = saved.1
        doc.add(a, to: page, name: "Add Signature")
        selectedAnnotation = a
    }

    private func addNote(on page: PDFPage, at p: CGPoint) {
        let a = PDFAnnotation(bounds: CGRect(x: p.x - 10, y: p.y - 10, width: 20, height: 20), forType: .text, withProperties: nil)
        a.iconType = .note
        a.color = NSColor.systemYellow
        a.contents = ""
        doc.add(a, to: page, name: "Add Note")
        selectedAnnotation = a
        beginEditing(a)
    }

    /// Highlight/underline/strike the current text selection, one annotation per line (Preview's markup style).
    private func markUpSelection(_ style: PDFMarkupStyle) {
        guard let sel = currentSelection, !(sel.string ?? "").isEmpty else { return }
        let subtype: PDFAnnotationSubtype = [.highlight: .highlight, .underline: .underline, .strikeOut: .strikeOut][style]!
        // AnnotationKit AKAnnotationTheme.plist: themes.underline.highlight_color = rgb(236, 40, 20); no separate strike theme.
        let color: NSColor = style == .highlight ? tools.highlightColor : NSColor(srgbRed: 236 / 255, green: 40 / 255, blue: 20 / 255, alpha: 1)
        doc.undoManager?.beginUndoGrouping()
        for line in sel.selectionsByLine() {
            for page in line.pages {
                let r = line.bounds(for: page)
                guard r.width > 0 else { continue }
                let a = PDFAnnotation(bounds: r, forType: subtype, withProperties: nil)
                a.color = color
                a.contents = line.string
                doc.add(a, to: page, name: style == .highlight ? "Highlight" : (style == .underline ? "Underline" : "Strike Through"))
            }
        }
        doc.undoManager?.endUndoGrouping()
        clearSelection()
    }

    // MARK: Style sync with the markup bar

    private func syncStyleFromSelection() {
        guard let a = selectedAnnotation else { return }
        let t = a.type ?? ""
        let hasFill = [PDFAnnotationSubtype.square.rawValue, PDFAnnotationSubtype.circle.rawValue].contains(t)
        tools.sync(stroke: a.color.alphaComponent > 0 ? a.color : nil, fill: hasFill ? (a.interiorColor ?? .clear) : nil,
                   width: a.border?.lineWidth, font: a.font?.fontName, text: a.fontColor)
    }

    func applyStyleToSelection() {
        guard let a = selectedAnnotation, isEditable(a), !PDFTools.isRedaction(a) else { return }
        let t = a.type ?? ""
        if t == PDFAnnotationSubtype.freeText.rawValue {
            if let f = NSFont(name: tools.fontName, size: a.font?.pointSize ?? defaultFontSize), f != a.font {
                doc.change(a, \.font, to: f, name: "Font")
            }
            if tools.textColor != .black, a.fontColor != tools.textColor { doc.change(a, \.fontColor, to: tools.textColor, name: "Color") }
            return
        }
        if a.color != tools.strokeColor { doc.change(a, \.color, to: tools.strokeColor, name: "Color") }
        if [PDFAnnotationSubtype.square.rawValue, PDFAnnotationSubtype.circle.rawValue].contains(t) {
            let fill: NSColor? = tools.fillColor.alphaComponent > 0 ? tools.fillColor : nil
            if a.interiorColor != fill { doc.change(a, \.interiorColor, to: fill, name: "Fill Color") }
        }
        if let b = a.border, b.lineWidth != tools.lineWidth, t != PDFAnnotationSubtype.freeText.rawValue {
            doc.change(a, \.border, to: border(tools.lineWidth), name: "Border Line Width")
        }
    }

    // MARK: Text editing (FreeText inline, notes in a popover)

    private func beginEditing(_ a: PDFAnnotation) {
        guard let page = a.page else { return }
        let t = a.type ?? ""
        if t == PDFAnnotationSubtype.text.rawValue || t == PDFAnnotationSubtype.highlight.rawValue
            || t == PDFAnnotationSubtype.underline.rawValue || t == PDFAnnotationSubtype.strikeOut.rawValue {
            showNoteEditor(for: a, page: page)
            return
        }
        guard t == PDFAnnotationSubtype.freeText.rawValue else { return }
        let r = convert(a.bounds, from: page)
        let tv = NSTextView(frame: r)
        tv.delegate = self
        tv.string = a.contents ?? ""
        let size = (a.font?.pointSize ?? 12) * scaleFactor
        tv.font = NSFont(name: a.font?.fontName ?? "Helvetica", size: size)
        tv.textColor = a.fontColor ?? .black
        tv.alignment = a.alignment
        tv.drawsBackground = true
        tv.backgroundColor = NSColor.textBackgroundColor.withAlphaComponent(0.9)
        addSubview(tv)
        window?.makeFirstResponder(tv)
        tv.selectAll(nil)
        editor = tv
        editing = a
        a.shouldDisplay = false
    }

    /// Note contents appear in a sticky-note view in the page gutter joined to the annotation by a leader line
    /// (PVPDFPopupManager / PVPDFPopupStickyNoteView: corner radius 2, background = note colour).
    private func showNoteEditor(for a: PDFAnnotation, page: PDFPage) {
        let noteFill = NSColor(srgbRed: 1, green: 235 / 255, blue: 107 / 255, alpha: 1)     // AKAnnotationTheme yellow note_fill_color
        let noteBorder = NSColor(srgbRed: 229 / 255, green: 201 / 255, blue: 99 / 255, alpha: 1)
        let sticky = StickyNoteView(color: noteFill, border: noteBorder)
        sticky.textView.string = a.contents ?? ""
        sticky.textView.delegate = self
        let pr = convert(page.bounds(for: .cropBox), from: page)
        let ar = convert(a.bounds, from: page)
        let size = NSSize(width: 180, height: 110)
        // Gutter on the side of the page with more room (positionPopups:inRect: stacks popups downward in the gutter).
        let onLeft = pr.minX - bounds.minX > bounds.maxX - pr.maxX
        var x = onLeft ? pr.minX - size.width - 12 : pr.maxX + 12
        if x < bounds.minX + 4 || x + size.width > bounds.maxX - 4 { x = min(max(ar.maxX + 24, bounds.minX + 4), bounds.maxX - size.width - 4) }
        let y = min(max(ar.midY - size.height / 2, bounds.minY + 4), bounds.maxY - size.height - 4)
        sticky.frame = NSRect(origin: NSPoint(x: x, y: y), size: size)
        let leader = LeaderLineView(frame: bounds)
        leader.autoresizingMask = [.width, .height]
        leader.from = NSPoint(x: ar.midX, y: ar.midY)
        leader.to = NSPoint(x: sticky.frame.midX < ar.midX ? sticky.frame.maxX : sticky.frame.minX, y: sticky.frame.midY)
        // lineColorForPopup:parentAnnotation: highlights use red, otherwise the annotation hue with brightness * 0.9.
        var h: CGFloat = 0, sat: CGFloat = 0, br: CGFloat = 0, al: CGFloat = 0
        a.color.usingColorSpace(.deviceRGB)?.getHue(&h, saturation: &sat, brightness: &br, alpha: &al)
        leader.color = (a.type == PDFAnnotationSubtype.highlight.rawValue) ? .systemRed : NSColor(calibratedHue: h, saturation: sat, brightness: br * 0.9, alpha: 1)
        addSubview(leader)
        addSubview(sticky)
        leaderView = leader
        stickyView = sticky
        editor = sticky.textView
        editing = a
        window?.makeFirstResponder(sticky.textView)
    }

    func popoverDidClose(_ notification: Notification) { endEditing() }

    func textDidEndEditing(_ notification: Notification) {
        if notePopover == nil && stickyView == nil { endEditing() }
    }

    func endEditing() {
        guard let tv = editor, let a = editing else { return }
        editor = nil
        editing = nil
        a.shouldDisplay = true
        if notePopover == nil && stickyView == nil { tv.removeFromSuperview() }
        notePopover?.close()
        notePopover = nil
        stickyView?.removeFromSuperview(); stickyView = nil
        leaderView?.removeFromSuperview(); leaderView = nil
        if tv.string != (a.contents ?? "") { doc.change(a, \.contents, to: tv.string, name: "Text") }
        needsDisplay = true
    }

    // MARK: Cursor tracking (PVPDFView marqueeCursorForMouseLocation:)

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let a = cursorArea { removeTrackingArea(a) }
        let a = NSTrackingArea(rect: .zero, options: [.mouseMoved, .activeInKeyWindow, .inVisibleRect], owner: self, userInfo: nil)
        addTrackingArea(a)
        cursorArea = a
    }

    override func mouseMoved(with event: NSEvent) {
        super.mouseMoved(with: event)
        updateLoupe(event)
        updateDetectorHover(event)
        guard isMarqueeTool, let m = marquee, let (page, p) = pageAndPoint(event), page === marqueePage else { return }
        let tol = 5 / scaleFactor * 1.5
        if let h = marqueeHandles(m).first(where: { $0.point.distance(to: p) <= tol }) {
            (h.hx == 0 ? NSCursor.resizeUpDown : h.hy == 0 ? NSCursor.resizeLeftRight : NSCursor.crosshair).set()
        } else if m.contains(p) {
            NSCursor.openHand.set()
        } else {
            NSCursor.crosshair.set()
        }
    }

    // MARK: Gestures (-[PVPDFView rotateWithEvent:] rotates the page under the pointer by 90 degrees)

    override func rotate(with event: NSEvent) {
        switch event.phase {
        case .began: rotationAccum = 0
        case .changed: rotationAccum += CGFloat(event.rotation)
        case .ended:
            let page = pageAndPoint(event)?.0 ?? currentPage
            // AppKit rotation is counter-clockwise positive; the threshold (45 degrees) is our choice.
            if let page, abs(rotationAccum) >= 45 { doc.rotate(pages: [page], by: rotationAccum > 0 ? -90 : 90) }
            rotationAccum = 0
        default: break
        }
    }

    // MARK: Edit menu (copy / cut / paste / duplicate / copy link)

    override func copy(_ sender: Any?) {
        if let a = selectedAnnotation, let page = a.page, isEditable(a) { copyAnnotation(a, page: page); return }
        if let m = marquee, let page = marqueePage { copyMarquee(m, page: page); return }
        super.copy(sender)
    }

    @objc func cut(_ sender: Any?) {
        guard let a = selectedAnnotation, let page = a.page, isEditable(a) else { NSSound.beep(); return }
        copyAnnotation(a, page: page)
        selectedAnnotation = nil
        doc.remove(a, name: "Cut")
    }

    @objc func paste(_ sender: Any?) {
        guard let src = Self.clipboardAnnotation, Self.clipboardChangeCount == NSPasteboard.general.changeCount,
              let page = Self.clipboardPage.flatMap({ $0.document === document ? $0 : nil }) ?? currentPage else {
            _ = nextResponder?.tryToPerform(#selector(paste(_:)), with: sender); return
        }
        Self.cascade += 1
        insertCopy(of: src, on: page, offset: CGFloat(Self.cascade) * 10, name: "Paste")
    }

    @objc func duplicate(_ sender: Any?) {
        guard let a = selectedAnnotation, let page = a.page, isEditable(a) else { NSSound.beep(); return }
        insertCopy(of: a, on: page, offset: 10, name: "Duplicate")
    }

    @objc func copyLink(_ sender: Any?) {
        guard let sel = currentSelection, let page = sel.pages.first else { NSSound.beep(); return }
        let r = sel.bounds(for: page)
        guard let url = page.annotation(at: CGPoint(x: r.midX, y: r.midY))?.url else { NSSound.beep(); return }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(url.absoluteString, forType: .string)
    }

    private func copyAnnotation(_ a: PDFAnnotation, page: PDFPage) {
        guard let c = a.copy() as? PDFAnnotation else { return }
        let pb = NSPasteboard.general
        pb.clearContents()
        pb.setString(a.contents ?? "", forType: .string)
        Self.clipboardAnnotation = c
        Self.clipboardPage = page
        Self.clipboardChangeCount = pb.changeCount
        Self.cascade = 0
    }

    private func insertCopy(of src: PDFAnnotation, on page: PDFPage, offset: CGFloat, name: String) {
        guard let c = src.copy() as? PDFAnnotation else { return }
        let box = page.bounds(for: .cropBox)
        var b = src.bounds.offsetBy(dx: offset, dy: -offset)
        if !box.contains(b) { b = src.bounds }
        c.bounds = b
        doc.add(c, to: page, name: name)
        selectedAnnotation = c
    }

    /// Rectangular selection copy: PDF and TIFF of the marquee area (-[PVPDFView copy:]).
    private func copyMarquee(_ r: CGRect, page: PDFPage) {
        guard let tmp = page.copy() as? PDFPage else { return }
        tmp.setBounds(r, for: .cropBox)
        let pb = NSPasteboard.general
        pb.clearContents()
        var types: [NSPasteboard.PasteboardType] = []
        let pdfData = tmp.dataRepresentation
        if pdfData != nil { types.append(.pdf) }
        let scale: CGFloat = 2
        let img = tmp.thumbnail(of: CGSize(width: r.width * scale, height: r.height * scale), for: .cropBox)
        if img.tiffRepresentation != nil { types.append(.tiff) }
        pb.declareTypes(types, owner: nil)
        if let d = pdfData { pb.setData(d, forType: .pdf) }
        if let t = img.tiffRepresentation { pb.setData(t, forType: .tiff) }
    }

    // MARK: Keyboard

    override func keyDown(with event: NSEvent) {
        if let c = event.charactersIgnoringModifiers?.unicodeScalars.first, let a = selectedAnnotation {
            switch Int(c.value) {
            case NSDeleteCharacter, NSBackspaceCharacter, NSDeleteFunctionKey:
                selectedAnnotation = nil
                doc.remove(a)
                return
            case 27:
                selectedAnnotation = nil
                return
            case NSLeftArrowFunctionKey, NSRightArrowFunctionKey, NSUpArrowFunctionKey, NSDownArrowFunctionKey:
                let d: CGFloat = event.modifierFlags.contains(.shift) ? 10 : 1
                let v: [Int: CGPoint] = [NSLeftArrowFunctionKey: CGPoint(x: -d, y: 0), NSRightArrowFunctionKey: CGPoint(x: d, y: 0),
                                         NSUpArrowFunctionKey: CGPoint(x: 0, y: d), NSDownArrowFunctionKey: CGPoint(x: 0, y: -d)]
                let o = v[Int(c.value)]!
                doc.setBounds(a.bounds.offsetBy(dx: o.x, dy: o.y), of: a, name: "Nudge")
                return
            default: break
            }
        }
        if let c = event.charactersIgnoringModifiers?.unicodeScalars.first, Int(c.value) == 27, marquee != nil {
            marquee = nil; return
        }
        // -[PVPDFView keyDown:]: arrows move the marquee 1 pt (10 pt with Shift) when one exists.
        if let m = marquee, let page = marqueePage, let c = event.charactersIgnoringModifiers?.unicodeScalars.first {
            let d: CGFloat = event.modifierFlags.contains(.shift) ? 10 : 1
            let v: [Int: CGPoint] = [NSLeftArrowFunctionKey: CGPoint(x: -d, y: 0), NSRightArrowFunctionKey: CGPoint(x: d, y: 0),
                                     NSUpArrowFunctionKey: CGPoint(x: 0, y: d), NSDownArrowFunctionKey: CGPoint(x: 0, y: -d)]
            if let o = v[Int(c.value)] {
                let box = page.bounds(for: .cropBox)
                var r = m.offsetBy(dx: o.x, dy: o.y)
                r.origin.x = min(max(r.origin.x, box.minX), box.maxX - r.width)
                r.origin.y = min(max(r.origin.y, box.minY), box.maxY - r.height)
                marquee = r
                return
            }
        }
        super.keyDown(with: event)
    }
}

// MARK: - Data detectors (-[PVPDFView runDataDetectorsForVisiblePages]), loupe, note popup views

struct DetectedItem {
    let kind: NSTextCheckingResult.CheckingType
    let text: String
    let url: URL?
    let rects: [CGRect]
    let result: NSTextCheckingResult
}

extension MarkupPDFView {
    /// Runs NSDataDetector over the page text once and caches dates, addresses, phone numbers and links.
    func runDataDetectors(on page: PDFPage) -> [DetectedItem] {
        let key = ObjectIdentifier(page)
        if let c = detectorCache[key] { return c }
        var out: [DetectedItem] = []
        if let text = page.string, !text.isEmpty,
           let det = try? NSDataDetector(types: NSTextCheckingResult.CheckingType([.link, .phoneNumber, .date, .address]).rawValue) {
            let ns = text as NSString
            for r in det.matches(in: text, range: NSRange(location: 0, length: ns.length)) {
                guard let sel = page.selection(for: r.range) else { continue }
                let rects = sel.selectionsByLine().map { $0.bounds(for: page) }.filter { $0.width > 0 }
                if rects.isEmpty { continue }
                out.append(DetectedItem(kind: r.resultType, text: ns.substring(with: r.range), url: r.url, rects: rects, result: r))
            }
        }
        detectorCache[key] = out
        return out
    }

    func runDataDetectorsForVisiblePages() { for p in visiblePages { _ = runDataDetectors(on: p) } }

    func detectedItem(on page: PDFPage, at p: CGPoint) -> DetectedItem? {
        // Real PDF link annotations keep PDFView's own handling.
        if let a = page.annotation(at: p), a.type == PDFAnnotationSubtype.link.rawValue { return nil }
        return runDataDetectors(on: page).first { $0.rects.contains { $0.insetBy(dx: -1, dy: -1).contains(p) } }
    }

    /// Opens a detected item: links/mail directly, phone numbers via tel:, addresses in Maps, dates in Calendar.
    /// A click on detected text offers its actions in a menu (like macOS data detectors) instead of launching
    /// another app straight away.
    func showDetectorMenu(for d: DetectedItem, at point: NSPoint) {
        let title: String
        switch d.kind {
        case .link: title = d.url?.scheme == "mailto" ? "New Email" : "Open Link"
        case .phoneNumber: title = "Call"
        case .address: title = "Show in Maps"
        case .date: title = "Show in Calendar"
        default: return
        }
        let menu = NSMenu()
        menu.addItem(DetectorMenuItem(title: title, item: d) { [weak self] in self?.open(d) })
        menu.addItem(DetectorMenuItem(title: "Copy", item: d) {
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(d.text, forType: .string)
        })
        menu.popUp(positioning: nil, at: point, in: self)
    }

    func open(_ d: DetectedItem) {
        switch d.kind {
        case .link: if let u = d.url { NSWorkspace.shared.open(u) }
        case .phoneNumber:
            let digits = (d.result.phoneNumber ?? d.text).filter { "+0123456789".contains($0) }
            if let u = URL(string: "tel:\(digits)") { NSWorkspace.shared.open(u) }
        case .address:
            var c = URLComponents(string: "https://maps.apple.com/")!
            c.queryItems = [URLQueryItem(name: "q", value: d.text)]
            if let u = c.url { NSWorkspace.shared.open(u) }
        case .date:
            if let date = d.result.date, let u = URL(string: "calshow:\(Int(date.timeIntervalSinceReferenceDate))") { NSWorkspace.shared.open(u) }
        default: break
        }
    }

    func updateDetectorHover(_ event: NSEvent) {
        var next: (page: PDFPage, item: DetectedItem)?
        if let (page, p) = pageAndPointPublic(event), let d = detectedItem(on: page, at: p) { next = (page, d) }
        if next?.item.text != hoverItem?.item.text || next?.page !== hoverItem?.page {
            hoverItem = next
            needsDisplay = true
            if next != nil { NSCursor.pointingHand.set() }
        } else if next != nil { NSCursor.pointingHand.set() }
    }

    func drawDetectorHover(on page: PDFPage, _ context: CGContext) {
        guard let h = hoverItem, h.page === page else { return }
        context.saveGState()
        context.setFillColor(NSColor.systemBlue.withAlphaComponent(0.18).cgColor)
        context.setStrokeColor(NSColor.systemBlue.cgColor)
        context.setLineWidth(1 / max(scaleFactor, 0.1))
        for r in h.item.rects {
            context.fill(r)
            context.move(to: CGPoint(x: r.minX, y: r.minY)); context.addLine(to: CGPoint(x: r.maxX, y: r.minY)); context.strokePath()
        }
        context.restoreGState()
    }

    // MARK: Loupe (Tools > Show Magnifier; 240 x 120 at zoom 1.75, range 1.25...4)

    func toggleLoupe() {
        if let l = loupe { l.removeFromSuperview(); loupe = nil; return }
        let l = LoupeView(frame: NSRect(x: 0, y: 0, width: 240, height: 120))
        addSubview(l)
        loupe = l
        if let w = window { updateLoupe(at: convert(w.mouseLocationOutsideOfEventStream, from: nil)) }
    }

    func updateLoupe(_ event: NSEvent) { updateLoupe(at: convert(event.locationInWindow, from: nil)) }

    func updateLoupe(at v: NSPoint) {
        guard let l = loupe else { return }
        guard bounds.contains(v), let page = page(for: v, nearest: false) else { l.isHidden = true; return }
        l.isHidden = false
        l.frame.origin = NSPoint(x: v.x - l.frame.width / 2, y: v.y - l.frame.height / 2)
        let pp = convert(v, to: page)
        let box = page.bounds(for: .cropBox)
        let img = NSImage(size: l.frame.size, flipped: false) { rect in
            guard let ctx = NSGraphicsContext.current?.cgContext else { return false }
            NSColor.white.setFill(); rect.fill()
            let s = self.scaleFactor * self.loupeMag
            ctx.saveGState()
            ctx.translateBy(x: rect.width / 2 - pp.x * s, y: rect.height / 2 - pp.y * s)
            ctx.scaleBy(x: s, y: s)
            ctx.clip(to: box)
            page.draw(with: .cropBox, to: ctx)
            ctx.restoreGState()
            return true
        }
        l.image = img
        l.needsDisplay = true
    }

    func adjustLoupe(by f: CGFloat) { loupeMag = min(max(loupeMag * f, 1.25), 4); if let w = window { updateLoupe(at: convert(w.mouseLocationOutsideOfEventStream, from: nil)) } }
}

/// -[PVPDFView newLoupeImageInRect:withScale:]: rounded rect r=7.5, 5 pt black stroke under a 3 pt light-grey stroke.
final class LoupeView: NSView {
    var image: NSImage?
    override func hitTest(_ point: NSPoint) -> NSView? { nil }
    override func draw(_ dirtyRect: NSRect) {
        let outer = NSBezierPath(roundedRect: bounds, xRadius: 7.5, yRadius: 7.5)
        NSGraphicsContext.saveGraphicsState()
        outer.addClip()
        image?.draw(in: bounds)
        NSGraphicsContext.restoreGraphicsState()
        let b = NSBezierPath(roundedRect: bounds.insetBy(dx: 2.5, dy: 2.5), xRadius: 7.5, yRadius: 7.5)
        NSColor.black.set(); b.lineWidth = 5; b.stroke()
        NSColor(calibratedRed: 0.9333, green: 0.9294, blue: 0.9490, alpha: 1).set(); b.lineWidth = 3; b.stroke()
    }
}

/// PVPDFPopupStickyNoteView: layer-backed, corner radius 2, background = note colour.
final class StickyNoteView: NSView {
    let textView: NSTextView
    init(color: NSColor, border: NSColor) {
        let scroll = NSTextView.scrollableTextView()
        textView = scroll.documentView as! NSTextView
        super.init(frame: .zero)
        wantsLayer = true
        layer?.cornerRadius = 2
        layer?.masksToBounds = true
        layer?.backgroundColor = color.cgColor
        layer?.borderColor = border.cgColor
        layer?.borderWidth = 1
        textView.drawsBackground = false
        textView.font = .systemFont(ofSize: 12)
        textView.textColor = .black
        textView.insertionPointColor = .black
        scroll.drawsBackground = false
        scroll.frame = bounds
        scroll.autoresizingMask = [.width, .height]
        addSubview(scroll)
    }
    required init?(coder: NSCoder) { fatalError() }
}

final class LeaderLineView: NSView {
    var from = NSPoint.zero, to = NSPoint.zero, color = NSColor.systemRed
    override func hitTest(_ point: NSPoint) -> NSView? { nil }
    override func draw(_ dirtyRect: NSRect) {
        let p = NSBezierPath()
        p.move(to: from); p.line(to: to)
        p.lineWidth = 1
        color.set(); p.stroke()
    }
}

extension NSBezierPath {
    convenience init(cgPath: CGPath) {
        self.init()
        cgPath.applyWithBlock { el in
            let pts = el.pointee.points
            switch el.pointee.type {
            case .moveToPoint: move(to: pts[0])
            case .addLineToPoint: line(to: pts[0])
            case .addQuadCurveToPoint: curve(to: pts[1], controlPoint1: pts[0], controlPoint2: pts[0])
            case .addCurveToPoint: curve(to: pts[2], controlPoint1: pts[0], controlPoint2: pts[1])
            case .closeSubpath: close()
            @unknown default: break
            }
        }
    }
}

/// Menu item running a closure (data detector actions).
final class DetectorMenuItem: NSMenuItem {
    private let run: () -> Void

    init(title: String, item: DetectedItem, run: @escaping () -> Void) {
        self.run = run
        super.init(title: title, action: #selector(fire), keyEquivalent: "")
        target = self
    }

    required init(coder: NSCoder) { fatalError() }

    @objc private func fire() { run() }
}
