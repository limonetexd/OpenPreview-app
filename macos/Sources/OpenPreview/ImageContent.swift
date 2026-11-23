import AppKit
import PreviewCore

/// Clip view that keeps a smaller document centred (Preview centres images in the window).
final class CenteringClipView: NSClipView {
    override func constrainBoundsRect(_ proposed: NSRect) -> NSRect {
        var r = super.constrainBoundsRect(proposed)
        guard let doc = documentView else { return r }
        let f = doc.frame
        if f.width < r.width { r.origin.x = (f.width - r.width) / 2 }
        if f.height < r.height { r.origin.y = (f.height - r.height) / 2 }
        return r
    }
}

/// Image content (Preview's PVIKImageView2 host).
final class ImageContentController: NSViewController, ContentController, NSMenuItemValidation {
    let document: ImageDocument
    var toolState: ToolState!
    var onPageChange: (() -> Void)?
    let scrollView = NSScrollView()
    let canvas = ImageCanvasView()
    private var fitsWindow = true
    private var magnifyObserver: NSObjectProtocol?

    init(document: ImageDocument) {
        self.document = document
        super.init(nibName: nil, bundle: nil)
    }

    required init?(coder: NSCoder) { fatalError() }

    override func loadView() {
        scrollView.contentView = CenteringClipView()
        scrollView.hasVerticalScroller = true
        scrollView.hasHorizontalScroller = true
        scrollView.autohidesScrollers = true
        scrollView.allowsMagnification = true
        scrollView.minMagnification = ZoomSteps.minimum
        scrollView.maxMagnification = ZoomSteps.maximum
        scrollView.drawsBackground = true
        scrollView.backgroundColor = Prefs.backgroundColor
        scrollView.documentView = canvas
        canvas.controller = self
        view = scrollView
        view.frame = NSRect(x: 0, y: 0, width: 800, height: 600)
        magnifyObserver = NotificationCenter.default.addObserver(forName: NSScrollView.didEndLiveMagnifyNotification,
                                                                 object: scrollView, queue: .main) { [weak self] _ in
            // Preview's _enableAutoResizingIfWithinEpsilon: a pinch that ends within 0.005 of fit re-enables sticky fit.
            guard let self else { return }
            self.fitsWindow = abs(self.scrollView.magnification - self.fitMagnification) < 0.005
        }
        reloadContent()
    }

    override func viewDidLayout() {
        super.viewDidLayout()
        if fitsWindow { zoomToFitNow(animated: false) }
    }

    deinit { if let o = magnifyObserver { NotificationCenter.default.removeObserver(o) } }

    // MARK: ContentController

    var pageCount: Int { document.frames.count }
    var currentPage: Int { document.currentIndex }
    var subtitle: String {
        guard let f = document.currentFrame else { return "" }
        let size = "\(Int(f.pixelSize.width)) × \(Int(f.pixelSize.height))"
        return pageCount > 1 ? "\(currentPage + 1) of \(pageCount) · \(size)" : size
    }

    func goToPage(_ index: Int) {
        guard document.frames.indices.contains(index), index != document.currentIndex else { return }
        canvas.clearSelection()
        document.currentIndex = index
        onPageChange?()
    }

    func toolChanged() { canvas.toolChanged() }
    func styleChanged() { canvas.styleChanged() }

    func reloadContent() {
        guard let frame = document.currentFrame else { return }
        let size = displaySize(for: frame)
        if canvas.frame.size != size {
            canvas.setFrameSize(size)
        }
        canvas.setBoundsSize(frame.pixelSize)
        canvas.setBoundsOrigin(.zero)
        canvas.frameChanged(frame)
        if fitsWindow { zoomToFitNow(animated: false) }
    }

    /// Size at 100%: one image pixel per point, or the printed size when "size on screen equals size on printout".
    private func displaySize(for f: ImageFrame) -> NSSize {
        if Prefs.defaults.bool(forKey: Prefs.respectDPIForScale) {
            let k = 72 / f.dpi
            return NSSize(width: f.pixelSize.width * k, height: f.pixelSize.height * k)
        }
        // Preview's default: "1 image pixel equals 1 screen point".
        return NSSize(width: f.pixelSize.width, height: f.pixelSize.height)
    }

    func viewState() -> [String: Any] {
        ["page": currentPage, "zoom": scrollView.magnification, "fit": fitsWindow]
    }

    func restore(viewState s: [String: Any]) {
        reloadContent()
        if let p = s["page"] as? Int { goToPage(p) }
        if let fit = s["fit"] as? Bool, !fit, let z = s["zoom"] as? CGFloat { setZoom(z) }
    }

    // MARK: Zoom (Preview's table of steps)

    private func setZoom(_ z: CGFloat, centeredAt p: NSPoint? = nil) {
        fitsWindow = false
        let center = p ?? NSPoint(x: scrollView.documentVisibleRect.midX, y: scrollView.documentVisibleRect.midY)
        scrollView.setMagnification(min(max(z, ZoomSteps.minimum), ZoomSteps.maximum), centeredAt: center)
        canvas.needsDisplay = true
    }

    private var fitMagnification: CGFloat {
        let avail = scrollView.contentSize
        let size = canvas.frame.size
        guard size.width > 0, size.height > 0 else { return 1 }
        // Preview never enlarges small images beyond 100% when fitting.
        return min(1, min(avail.width / size.width, avail.height / size.height) * 0.98)
    }

    private func zoomToFitNow(animated: Bool) {
        let z = fitMagnification
        if animated { scrollView.animator().magnification = z } else { scrollView.magnification = z }
    }

    @objc func zoomIn(_ sender: Any?) { setZoom(ZoomSteps.zoomIn(from: scrollView.magnification)) }
    @objc func zoomOut(_ sender: Any?) { setZoom(ZoomSteps.zoomOut(from: scrollView.magnification)) }
    @objc func zoomToActualSize(_ sender: Any?) { setZoom(1) }
    @objc func zoomToFit(_ sender: Any?) { fitsWindow = true; zoomToFitNow(animated: true) }

    @objc func zoomToSelection(_ sender: Any?) {
        guard let sel = canvas.selection?.bounds, !sel.isEmpty else { NSSound.beep(); return }
        let viewRect = canvas.convertToFrame(sel)
        let avail = scrollView.contentSize
        let z = min(avail.width / viewRect.width, avail.height / viewRect.height) * 0.95
        setZoom(z, centeredAt: NSPoint(x: viewRect.midX, y: viewRect.midY))
    }

    // MARK: Pages

    @objc func goToNextPage(_ sender: Any?) { goToPage(min(currentPage + 1, pageCount - 1)) }
    @objc func goToPreviousPage(_ sender: Any?) { goToPage(max(currentPage - 1, 0)) }
    @objc func goToFirstPage(_ sender: Any?) { goToPage(0) }
    @objc func goToLastPage(_ sender: Any?) { goToPage(pageCount - 1) }

    // MARK: Edits

    @objc func rotateLeft(_ sender: Any?) { canvas.clearSelection(); document.edit("Rotate Left") { $0.rotate(clockwise: false) } }
    @objc func rotateRight(_ sender: Any?) { canvas.clearSelection(); document.edit("Rotate Right") { $0.rotate(clockwise: true) } }
    @objc func flipHorizontal(_ sender: Any?) { canvas.clearSelection(); document.edit("Flip Horizontal") { $0.flip(horizontal: true) } }
    @objc func flipVertical(_ sender: Any?) { canvas.clearSelection(); document.edit("Flip Vertical") { $0.flip(horizontal: false) } }

    @objc func cropToSelection(_ sender: Any?) {
        guard let sel = canvas.selection else { NSSound.beep(); return }
        canvas.clearSelection()
        document.edit("Crop") { $0.crop(to: sel) }
    }

    @objc func invertSelection(_ sender: Any?) {
        guard let f = document.currentFrame, let sel = canvas.selection else { NSSound.beep(); return }
        canvas.selection = .mask(sel.mask(width: Int(f.pixelSize.width), height: Int(f.pixelSize.height)).inverted())
    }

    @objc override func selectAll(_ sender: Any?) {
        guard let f = document.currentFrame else { return }
        // PVIKImageView2 selectAll: switches to a selection tool (setToolMode:) before selecting the whole image.
        switch toolState.tool {
        case .rectangularSelection, .ellipticalSelection, .instantAlpha: break
        default: toolState.tool = .rectangularSelection
        }
        canvas.selectedShape = nil
        canvas.selection = .rectangle(f.bounds)
    }

    @objc func deselectAll(_ sender: Any?) { canvas.clearSelection() }

    @objc func delete(_ sender: Any?) { canvas.deleteSelection() }

    @objc func copy(_ sender: Any?) {
        guard let f = document.currentFrame else { return }
        var img = f.rendered()
        if let sel = canvas.selection, let (c, _) = ImageOps.crop(img, selection: sel) { img = c }
        let pb = NSPasteboard.general
        pb.clearContents()
        // Preview publishes PNG and TIFF ("Apple PNG pasteboard type").
        let rep = NSBitmapImageRep(cgImage: img)
        if let png = rep.representation(using: .png, properties: [:]) { pb.setData(png, forType: .png) }
        if let tiff = rep.tiffRepresentation { pb.setData(tiff, forType: .tiff) }
    }

    /// Paste: the picture becomes a movable, resizable image annotation centred in the visible area (undo "Paste Image").
    @objc func paste(_ sender: Any?) {
        guard let f = document.currentFrame, let img = NSImage(pasteboard: NSPasteboard.general),
              let cg = img.cgImage(forProposedRect: nil, context: nil, hints: nil),
              let png = NSBitmapImageRep(cgImage: cg).representation(using: .png, properties: [:]) else { NSSound.beep(); return }
        var size = CGSize(width: cg.width, height: cg.height)
        let visible = canvas.visibleRect.intersection(f.bounds)
        if !visible.isEmpty {
            let k = min(1, visible.width / size.width, visible.height / size.height)
            size = CGSize(width: size.width * k, height: size.height * k)
        }
        let c = visible.isEmpty ? f.bounds.center : visible.center
        var shape = MarkupShape(kind: .rectangle, bounds: CGRect(x: (c.x - size.width / 2).rounded(), y: (c.y - size.height / 2).rounded(),
                                                            width: size.width.rounded(), height: size.height.rounded()))
        shape.imageData = png
        shape.lineWidth = 0
        canvas.clearSelection()
        document.edit("Paste Image") { $0.markup.append(shape); return true }
        canvas.selectedShape = shape.id
    }

    @objc func cut(_ sender: Any?) { copy(sender); canvas.deleteSelection() }

    @objc func removeBackground(_ sender: Any?) {
        guard let f = document.currentFrame else { return }
        let index = document.currentIndex
        view.window?.subtitle = "Removing background…"
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            var copy = f
            let result = Result { try copy.removeBackground() }
            DispatchQueue.main.async {
                guard let self else { return }
                switch result {
                case .success:
                    self.document.edit("Remove Background", frame: index) { $0.base = copy.base; return true }
                case .failure(let e):
                    self.presentError(e)
                }
                self.onPageChange?()
            }
        }
    }

    @objc func toggleImageBackground(_ sender: Any?) {
        Prefs.defaults.set(!Prefs.defaults.bool(forKey: Prefs.showImageBackground), forKey: Prefs.showImageBackground)
        canvas.needsDisplay = true
    }

    @objc func toggleMagnifier(_ sender: Any?) { canvas.magnifierOn.toggle() }

    @objc func printDocument(_ sender: Any?) {
        guard let f = document.currentFrame else { return }
        let img = NSImage(cgImage: f.rendered(), size: NSSize(width: f.pixelSize.width * 72 / f.dpi, height: f.pixelSize.height * 72 / f.dpi))
        let iv = NSImageView(frame: NSRect(origin: .zero, size: img.size))
        iv.image = img
        iv.imageScaling = .scaleProportionallyUpOrDown
        let info = NSPrintInfo.shared.copy() as! NSPrintInfo
        info.horizontalPagination = .fit
        info.verticalPagination = .fit
        info.isHorizontallyCentered = true
        info.isVerticallyCentered = true
        info.orientation = img.size.width > img.size.height ? .landscape : .portrait
        let op = NSPrintOperation(view: iv, printInfo: info)
        op.showsPrintPanel = true
        op.runModal(for: view.window!, delegate: nil, didRun: nil, contextInfo: nil)
    }

    func validateMenuItem(_ item: NSMenuItem) -> Bool {
        switch item.action {
        case #selector(cropToSelection(_:)), #selector(invertSelection(_:)), #selector(zoomToSelection(_:)):
            return canvas.selection != nil
        case #selector(paste(_:)):
            return NSPasteboard.general.canReadObject(forClasses: [NSImage.self], options: nil)
        case #selector(delete(_:)), #selector(cut(_:)):
            return canvas.selection != nil || canvas.selectedShape != nil
        case #selector(zoomIn(_:)): return scrollView.magnification < ZoomSteps.maximum
        case #selector(zoomOut(_:)): return scrollView.magnification > ZoomSteps.minimum
        case #selector(goToNextPage(_:)), #selector(goToLastPage(_:)): return currentPage < pageCount - 1
        case #selector(goToPreviousPage(_:)), #selector(goToFirstPage(_:)): return currentPage > 0
        case #selector(toggleImageBackground(_:)):
            item.state = Prefs.defaults.bool(forKey: Prefs.showImageBackground) ? .on : .off
            return true
        case #selector(toggleMagnifier(_:)):
            item.title = canvas.magnifierOn ? "Hide Magnifier" : "Show Magnifier"
            return true
        default: return true
        }
    }
}

/// Draws the image, selection and markup, and handles every image tool. Bounds are image pixels.
final class ImageCanvasView: NSView, NSTextViewDelegate {
    weak var controller: ImageContentController!
    var selection: ImageSelection? { didSet { needsDisplay = true; updateAntsTimer() } }
    var selectedShape: UUID? {
        didSet {
            needsDisplay = true
            if let id = selectedShape, id != oldValue, let s = frameModel?.markup.first(where: { $0.id == id }) {
                let k = pixelsPerPoint
                tools.sync(stroke: s.strokeColor.nsColor, fill: s.fillColor.nsColor, width: s.lineWidth / k,
                           font: s.fontName, size: s.fontSize / k, text: s.textColor.nsColor)
            }
        }
    }
    var magnifierOn = false {
        didSet {
            needsDisplay = true
            window?.invalidateCursorRects(for: self)
            controller?.scrollView.allowsMagnification = !magnifierOn   // setToolMode: disables pinch zoom for the loupe
        }
    }
    /// PVIKImageView2 loupe: default 3x, range 1.5...7.5; the loupe shows a 100 x 100 pt area.
    var loupeMagnification: CGFloat = 3.0
    private var dimensionLabel: (text: String, at: NSPoint)?
    private var outlineCache: (mask: SelectionMask, path: CGPath)?

    private var displayImage: CGImage?
    private var proxyFor: ObjectIdentifier?
    private var proxyBase: CGImage?
    private var pendingMarkup: [MarkupShape]?       // live edits during a drag
    private var wandMask: SelectionMask?
    private var wandOverlay: CGImage?
    private var lassoPoints: [NSPoint] = []        // live Lasso / Smart Lasso path (image pixels)
    private var lassoIsSmart = false
    /// Smart Lasso pen size in view points (TRPenOutline penSize 7...45).
    var smartLassoPenSize: CGFloat = SmartLasso.defaultPenSize
    /// One-shot sampling mode (PVAdjustColor whitePointDropper: -> setInEyeDropperMode:). The next click calls this with the image pixel.
    var eyedropperHandler: ((NSPoint) -> Void)? { didSet { window?.invalidateCursorRects(for: self) } }
    private var antsPhase: CGFloat = 0
    private var antsTimer: Timer?
    private var mouseLocation: NSPoint?
    private var textEditor: NSTextView?
    private var editingShape: UUID?
    private var tracking: NSTrackingArea?

    private var document: ImageDocument { controller.document }
    private var tools: ToolState { controller.toolState }
    private var frameModel: ImageFrame? { document.currentFrame }
    private var markup: [MarkupShape] { pendingMarkup ?? frameModel?.markup ?? [] }

    override var isFlipped: Bool { false }
    override var acceptsFirstResponder: Bool { true }
    override var isOpaque: Bool { false }

    /// Image pixels per screen point (for handle sizes and hit tolerance).
    private var pixelsPerPoint: CGFloat { convert(NSSize(width: 1, height: 1), from: nil).width }

    func convertToFrame(_ r: CGRect) -> CGRect {
        let sx = frame.width / max(bounds.width, 1), sy = frame.height / max(bounds.height, 1)
        return CGRect(x: frame.minX + r.minX * sx, y: frame.minY + r.minY * sy, width: r.width * sx, height: r.height * sy)
    }

    // MARK: Content

    func frameChanged(_ f: ImageFrame) {
        let id = ObjectIdentifier(f.base)
        if proxyFor != id {
            proxyFor = id
            // Display proxy: cap at 3000 px so live colour adjustments stay responsive.
            let maxDim: CGFloat = 3000
            let side = max(f.pixelSize.width, f.pixelSize.height)
            if side > maxDim, let (small, _) = ImageOps.resize(f.base, to: CGSize(width: f.pixelSize.width * maxDim / side, height: f.pixelSize.height * maxDim / side)) {
                proxyBase = small
            } else {
                proxyBase = f.base
            }
        }
        displayImage = proxyBase.map { f.adjustments.apply(to: $0) }
        if let s = selectedShape, !f.markup.contains(where: { $0.id == s }) { selectedShape = nil }
        needsDisplay = true
    }

    func clearSelection() {
        selection = nil
        selectedShape = nil
        wandMask = nil
        wandOverlay = nil
        endTextEditing()
    }

    func toolChanged() {
        if case .instantAlpha = tools.tool {} else { wandOverlay = nil }
        endTextEditing()
        window?.invalidateCursorRects(for: self)
        needsDisplay = true
    }

    /// Restyles the selected shape when colours, widths or fonts change in the markup bar.
    func styleChanged() {
        if let id = selectedShape, var shapes = frameModel?.markup, let i = shapes.firstIndex(where: { $0.id == id }) {
            var s = shapes[i]
            let before = s
            s.strokeColor = RGBAColor(nsColor: tools.strokeColor)
            s.fillColor = RGBAColor(nsColor: tools.fillColor)
            s.lineWidth = tools.lineWidth * pixelsPerPoint
            s.fontName = tools.fontName
            s.fontSize = tools.fontSize * pixelsPerPoint
            s.textColor = RGBAColor(nsColor: tools.textColor)
            if s != before {
                shapes[i] = s
                document.edit("Change of Annotation Properties") { $0.markup = shapes; return true }
            }
        }
        needsDisplay = true
    }

    // MARK: Drawing

    override func draw(_ dirtyRect: NSRect) {
        guard let ctx = NSGraphicsContext.current?.cgContext, let f = frameModel else { return }
        let r = bounds
        if Prefs.defaults.bool(forKey: Prefs.showImageBackground), ImageOps.hasAlpha(f.base) {
            drawCheckerboard(ctx, in: r)
        }
        if let img = displayImage {
            ctx.interpolationQuality = pixelsPerPoint < 0.5 ? .none : .high
            ctx.draw(img, in: r)
        }
        MarkupRenderer.draw(markup.filter { $0.id != editingShape }, in: ctx, canvas: r, source: displayImage)
        if let overlay = wandOverlay {
            ctx.saveGState()
            ctx.clip(to: r, mask: overlay)
            ctx.setFillColor(CGColor(red: 1, green: 0, blue: 0, alpha: 0.45))
            ctx.fill(r)
            ctx.restoreGState()
        }
        drawLassoPath(ctx)
        drawSelection(ctx)
        if let id = selectedShape, let s = markup.first(where: { $0.id == id }) { drawHandles(for: s, ctx) }
        drawDimensionLabel(ctx)
        if magnifierOn, let p = mouseLocation { drawMagnifier(at: p, ctx) }
    }

    private func drawCheckerboard(_ ctx: CGContext, in r: CGRect) {
        let cell = 8 * pixelsPerPoint
        ctx.saveGState()
        defer { ctx.restoreGState() }
        ctx.clip(to: r)   // views don't clip to bounds by default on macOS 14+
        ctx.setFillColor(CGColor(gray: 1, alpha: 1)); ctx.fill(r)
        ctx.setFillColor(CGColor(gray: 0.8, alpha: 1))
        var y: CGFloat = 0, row = 0
        while y < r.height {
            var x: CGFloat = row % 2 == 0 ? 0 : cell
            while x < r.width { ctx.fill(CGRect(x: x, y: y, width: cell, height: cell)); x += cell * 2 }
            y += cell; row += 1
        }
    }

    /// Live Lasso path (marching ants) or Smart Lasso pen stroke (red, round caps; Preview strokes the CAShapeLayer in redColor).
    private func drawLassoPath(_ ctx: CGContext) {
        guard lassoPoints.count > 1 else { return }
        let w = pixelsPerPoint
        ctx.saveGState()
        ctx.addLines(between: lassoPoints)
        if lassoIsSmart {
            ctx.setLineWidth(smartLassoPenSize * w)
            ctx.setLineCap(.round); ctx.setLineJoin(.round)
            ctx.setStrokeColor(CGColor(red: 1, green: 0, blue: 0, alpha: 0.5))
            ctx.strokePath()
        } else {
            ctx.setLineWidth(w)
            ctx.setStrokeColor(CGColor(gray: 1, alpha: 1)); ctx.strokePath()
            ctx.addLines(between: lassoPoints)
            ctx.setLineDash(phase: 0, lengths: [4 * w, 4 * w])
            ctx.setStrokeColor(CGColor(gray: 0, alpha: 1)); ctx.strokePath()
        }
        ctx.restoreGState()
    }

    private func drawSelection(_ ctx: CGContext) {
        guard let sel = selection else { return }
        let path: CGPath
        switch sel {
        case .rectangle(let r): path = CGPath(rect: r, transform: nil)
        case .ellipse(let r): path = CGPath(ellipseIn: r, transform: nil)
        case .mask(let m):
            if let img = m.makeImage() {
                ctx.saveGState()
                ctx.clip(to: bounds, mask: img)
                ctx.setFillColor(CGColor(red: 0.2, green: 0.45, blue: 1, alpha: 0.25))
                ctx.fill(bounds)
                ctx.restoreGState()
            }
            if outlineCache?.mask != m { outlineCache = (m, m.outlinePath()) }
            path = outlineCache!.path
        }
        let w = pixelsPerPoint
        ctx.setLineWidth(w)
        ctx.addPath(path); ctx.setStrokeColor(CGColor(gray: 1, alpha: 1)); ctx.strokePath()
        ctx.setLineDash(phase: antsPhase * w, lengths: [4 * w, 4 * w])
        ctx.addPath(path); ctx.setStrokeColor(CGColor(gray: 0, alpha: 1)); ctx.strokePath()
        ctx.setLineDash(phase: 0, lengths: [])
        drawSelectionHandles(ctx)
    }

    /// Eight handles on rectangular and elliptical selections (PVSelectionHandlesLayer: blue 0.106/0.455/0.796 fill, white stroke).
    private func drawSelectionHandles(_ ctx: CGContext) {
        guard let r = resizableSelectionRect else { return }
        let w = pixelsPerPoint
        for p in selectionHandlePoints(r) {
            let hr = CGRect(x: p.x - 4 * w, y: p.y - 4 * w, width: 8 * w, height: 8 * w)
            ctx.setFillColor(CGColor(red: 0.10588, green: 0.45490, blue: 0.79608, alpha: 1)); ctx.fillEllipse(in: hr)
            ctx.setStrokeColor(CGColor(gray: 1, alpha: 1)); ctx.setLineWidth(w); ctx.strokeEllipse(in: hr)
        }
    }

    /// "W x H" pill shown at the pointer while a selection is dragged (PVIVSelectionRect updateDimensionsDisplay).
    private func drawDimensionLabel(_ ctx: CGContext) {
        guard let (text, at) = dimensionLabel else { return }
        let w = pixelsPerPoint
        let attrs: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 11), .foregroundColor: NSColor.white]
        let str = NSAttributedString(string: text, attributes: attrs)
        let size = str.size()
        let box = CGRect(x: at.x + 12 * w, y: at.y - (size.height + 10 + 12) * w, width: (size.width + 10) * w, height: (size.height + 5) * w)
        ctx.saveGState()
        ctx.addPath(CGPath(roundedRect: box, cornerWidth: 5 * w, cornerHeight: 5 * w, transform: nil))
        ctx.setFillColor(CGColor(gray: 0, alpha: 0.6)); ctx.fillPath()
        ctx.translateBy(x: box.minX + 5 * w, y: box.minY + 2.5 * w)
        ctx.scaleBy(x: w, y: w)
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(cgContext: ctx, flipped: false)
        str.draw(at: .zero)
        NSGraphicsContext.restoreGraphicsState()
        ctx.restoreGState()
    }

    private var resizableSelectionRect: CGRect? {
        switch selection {
        case .rectangle(let r)?, .ellipse(let r)?: return r.standardized
        default: return nil
        }
    }

    /// Corners first (0 bottom-left, 1 bottom-right, 2 top-left, 3 top-right), then edge midpoints (4 left, 5 right, 6 bottom, 7 top).
    private func selectionHandlePoints(_ r: CGRect) -> [CGPoint] {
        [CGPoint(x: r.minX, y: r.minY), CGPoint(x: r.maxX, y: r.minY), CGPoint(x: r.minX, y: r.maxY), CGPoint(x: r.maxX, y: r.maxY),
         CGPoint(x: r.minX, y: r.midY), CGPoint(x: r.maxX, y: r.midY), CGPoint(x: r.midX, y: r.minY), CGPoint(x: r.midX, y: r.maxY)]
    }

    private func selectionHandle(at p: NSPoint) -> Int? {
        guard let r = resizableSelectionRect else { return nil }
        let tol = 4.5 * pixelsPerPoint
        return selectionHandlePoints(r).firstIndex { $0.distance(to: p) <= tol }
    }

    private func selectionContains(_ p: NSPoint) -> Bool {
        switch selection {
        case .rectangle(let r)?: return r.contains(p)
        case .ellipse(let r)?:
            let c = r.standardized
            guard c.width > 0, c.height > 0 else { return false }
            let dx = (p.x - c.midX) / (c.width / 2), dy = (p.y - c.midY) / (c.height / 2)
            return dx * dx + dy * dy <= 1
        case .mask(let m)?:
            let x = Int(p.x.rounded(.down)), row = m.height - 1 - Int(p.y.rounded(.down))
            return x >= 0 && x < m.width && row >= 0 && row < m.height && m.bits[row * m.width + x] != 0
        case nil: return false
        }
    }

    /// Preview rounds image points to whole pixels (pixelAlignedImagePoint: floor(x + 0.5)).
    private func pixelAligned(_ p: NSPoint) -> NSPoint { NSPoint(x: (p.x + 0.5).rounded(.down), y: (p.y + 0.5).rounded(.down)) }

    private func updateAntsTimer() {
        if selection != nil, antsTimer == nil {
            antsTimer = Timer.scheduledTimer(withTimeInterval: 0.12, repeats: true) { [weak self] _ in
                self?.antsPhase += 1
                self?.needsDisplay = true
            }
        } else if selection == nil {
            antsTimer?.invalidate(); antsTimer = nil
        }
    }

    private func handlePoints(for s: MarkupShape) -> [CGPoint] {
        if s.kind.isLinear { return [s.start, s.end] }
        let r = s.bounds
        return [CGPoint(x: r.minX, y: r.minY), CGPoint(x: r.maxX, y: r.minY), CGPoint(x: r.minX, y: r.maxY), CGPoint(x: r.maxX, y: r.maxY)]
    }

    private func drawHandles(for s: MarkupShape, _ ctx: CGContext) {
        let w = pixelsPerPoint
        if !s.kind.isLinear {
            ctx.setStrokeColor(NSColor.controlAccentColor.cgColor)
            ctx.setLineWidth(w)
            ctx.stroke(s.frame)
        }
        for p in handlePoints(for: s) {
            let r = CGRect(x: p.x - 4 * w, y: p.y - 4 * w, width: 8 * w, height: 8 * w)
            ctx.setFillColor(CGColor(gray: 1, alpha: 1)); ctx.fillEllipse(in: r)
            ctx.setStrokeColor(NSColor.controlAccentColor.cgColor); ctx.setLineWidth(1.5 * w); ctx.strokeEllipse(in: r)
        }
    }

    private func drawMagnifier(at p: NSPoint, _ ctx: CGContext) {
        guard let img = displayImage else { return }
        let radius = 150 * pixelsPerPoint   // 100 x 100 pt region at 3x -> 300 pt loupe
        var loupe = MarkupShape(kind: .loupe, bounds: CGRect(x: p.x - radius, y: p.y - radius, width: radius * 2, height: radius * 2))
        loupe.magnification = loupeMagnification
        loupe.strokeColor = RGBAColor(0.3, 0.3, 0.3)
        loupe.lineWidth = 2 * pixelsPerPoint
        MarkupRenderer.draw(loupe, in: ctx, canvas: bounds, source: img)
    }

    // MARK: Cursor and tracking

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let t = tracking { removeTrackingArea(t) }
        tracking = NSTrackingArea(rect: bounds, options: [.mouseMoved, .mouseEnteredAndExited, .cursorUpdate, .activeInKeyWindow, .inVisibleRect], owner: self)
        addTrackingArea(tracking!)
    }

    override func mouseMoved(with event: NSEvent) {
        mouseLocation = convert(event.locationInWindow, from: nil)
        cursor(at: mouseLocation!)?.set()
        if magnifierOn { needsDisplay = true }
    }

    override func cursorUpdate(with event: NSEvent) {
        (cursor(at: convert(event.locationInWindow, from: nil)) ?? .arrow).set()
    }

    override func magnify(with event: NSEvent) {
        guard magnifierOn else { super.magnify(with: event); return }
        loupeMagnification = min(7.5, max(1.5, loupeMagnification * (1 + event.magnification)))
        needsDisplay = true
    }

    /// Marquee cursors (marqueeCursorForMouseLocation:): resize at handles, open hand inside a selection, crosshair otherwise.
    private func cursor(at p: NSPoint) -> NSCursor? {
        if eyedropperHandler != nil { return .crosshair }
        if selectedShape == nil, selection != nil {
            if let h = selectionHandle(at: p) {
                switch h { case 4, 5: return .resizeLeftRight; case 6, 7: return .resizeUpDown; default: return .crosshair }
            }
            if selectionContains(p) { return .openHand }
        }
        switch tools.tool {
        case .rectangularSelection, .ellipticalSelection, .instantAlpha, .lasso, .smartLasso, .shape, .sketch, .signature, .redact: return .crosshair
        default: return nil
        }
    }

    override func mouseExited(with event: NSEvent) { mouseLocation = nil; if magnifierOn { needsDisplay = true } }

    override func resetCursorRects() {
        // Cursors come from the tracking area (cursorUpdate/mouseMoved) so handles and the selection body can differ.
    }

    // MARK: Mouse

    override func mouseDown(with event: NSEvent) {
        window?.makeFirstResponder(self)
        guard let f = frameModel else { return }
        let p = convert(event.locationInWindow, from: nil)
        let tol = 5 * pixelsPerPoint

        if let handler = eyedropperHandler {
            eyedropperHandler = nil
            handler(p)
            return
        }

        // Existing markup: handles first, then bodies (topmost wins).
        if let id = selectedShape, let s = f.markup.first(where: { $0.id == id }),
           let h = handlePoints(for: s).firstIndex(where: { $0.distance(to: p) <= tol * 1.5 }) {
            trackResize(shape: s, handle: h, event: event)
            return
        }
        if let s = f.markup.last(where: { $0.hitTest(p, tolerance: tol) }) {
            selectedShape = s.id
            selection = nil
            if event.clickCount == 2, s.kind.hasText { beginTextEditing(s); return }
            trackMove(shape: s, from: p, event: event)
            return
        }
        selectedShape = nil
        endTextEditing()

        switch tools.tool {
        case .rectangularSelection, .textSelection, .redact:
            trackSelection(from: p, elliptical: false, event: event)
        case .ellipticalSelection:
            trackSelection(from: p, elliptical: true, event: event)
        case .instantAlpha:
            trackInstantAlpha(from: p, event: event)
        case .lasso, .smartLasso:
            if selection != nil, selectionContains(p) { trackSelection(from: p, elliptical: false, event: event) }
            else { trackLasso(from: p, smart: tools.tool == .smartLasso, event: event) }
        case .shape(let kind):
            trackNewShape(kind, from: p, event: event)
        case .sketch:
            trackSketch(from: p, event: event)
        case .signature(let i):
            placeSignature(i, at: p)
        case .note, .highlight:
            NSSound.beep()
        }
    }

    /// Runs a local drag loop until mouse-up, calling `drag` with each point.
    private func dragLoop(_ drag: (NSPoint, NSEvent) -> Void) -> NSPoint? {
        var last: NSPoint?
        while let e = window?.nextEvent(matching: [.leftMouseDragged, .leftMouseUp]) {
            let p = convert(e.locationInWindow, from: nil)
            last = p
            if e.type == .leftMouseUp { break }
            autoscroll(with: e)
            drag(p, e)
        }
        return last
    }

    private func clampToImage(_ p: NSPoint) -> NSPoint {
        NSPoint(x: min(max(p.x, 0), bounds.width), y: min(max(p.y, 0), bounds.height))
    }

    private func showDimensions(_ r: CGRect, at p: NSPoint) {
        dimensionLabel = (String(format: "%d x %d", Int(r.width.rounded()), Int(r.height.rounded())), p)
    }

    private func trackSelection(from start: NSPoint, elliptical: Bool, event: NSEvent) {
        let maxX = bounds.width, maxY = bounds.height
        // Drag a handle: resize (rectangle and ellipse selections have eight).
        if let handle = selectionHandle(at: start), let r0 = resizableSelectionRect {
            let isEllipse: Bool = { if case .ellipse? = selection { return true }; return false }()
            let h = [(-1, -1), (1, -1), (-1, 1), (1, 1), (-1, 0), (1, 0), (0, -1), (0, 1)][handle]
            _ = dragLoop { p, e in
                let q = clampToImage(pixelAligned(p))
                var minX = r0.minX, maxXr = r0.maxX, minY = r0.minY, maxYr = r0.maxY
                if h.0 < 0 { minX = q.x } else if h.0 > 0 { maxXr = q.x }
                if h.1 < 0 { minY = q.y } else if h.1 > 0 { maxYr = q.y }
                var r = CGRect(x: min(minX, maxXr), y: min(minY, maxYr), width: abs(maxXr - minX), height: abs(maxYr - minY))
                if e.modifierFlags.contains(.shift), h.0 != 0, h.1 != 0 {
                    let side = max(r.width, r.height)
                    let ax = h.0 < 0 ? r0.maxX : r0.minX, ay = h.1 < 0 ? r0.maxY : r0.minY
                    r = CGRect(corner: CGPoint(x: ax, y: ay), CGPoint(x: min(max(ax + (q.x < ax ? -side : side), 0), maxX),
                                                                    y: min(max(ay + (q.y < ay ? -side : side), 0), maxY)))
                }
                selection = isEllipse ? .ellipse(r) : .rectangle(r)
                showDimensions(r, at: p)
            }
            dimensionLabel = nil; needsDisplay = true
            controller.onPageChange?()
            return
        }
        // Drag inside an existing selection moves it (closed hand).
        if let original = selection, selectionContains(start) {
            NSCursor.closedHand.set()
            let base = original.bounds
            _ = dragLoop { p, _ in
                // Whole-pixel steps, kept inside the image.
                var dx = (p.x - start.x).rounded(), dy = (p.y - start.y).rounded()
                dx = min(max(dx, -base.minX), maxX - base.maxX)
                dy = min(max(dy, -base.minY), maxY - base.maxY)
                switch original {
                case .rectangle(let r): selection = .rectangle(r.offsetBy(dx: dx, dy: dy))
                case .ellipse(let r): selection = .ellipse(r.offsetBy(dx: dx, dy: dy))
                case .mask(let m): selection = .mask(m.shifted(dx: Int(dx), dy: Int(dy)))
                }
            }
            cursor(at: mouseLocation ?? start)?.set()
            controller.onPageChange?()
            return
        }
        selection = nil
        let a = clampToImage(pixelAligned(start))
        let end = dragLoop { p, e in
            var r = CGRect(corner: a, clampToImage(pixelAligned(p)))
            if e.modifierFlags.contains(.shift) { let s = max(r.width, r.height); r.size = CGSize(width: s, height: s) }
            selection = elliptical ? .ellipse(r) : .rectangle(r)
            showDimensions(r, at: p)
        }
        dimensionLabel = nil
        if let end, CGRect(corner: a, clampToImage(pixelAligned(end))).width < 1 || (selection?.bounds.height ?? 0) < 1 { selection = nil }
        needsDisplay = true
        controller.onPageChange?()
    }

    /// Snapshot-mode hook: runs a closed circular lasso (radius 1/4 of the shorter side) through the same finishing code as a drag,
    /// since the harness can only synthesise straight drags.
    func debugLasso(smart: Bool) {
        guard let f = frameModel else { return }
        let c = CGPoint(x: f.pixelSize.width / 2, y: f.pixelSize.height / 2), r = min(f.pixelSize.width, f.pixelSize.height) / 4
        let pts = (0..<90).map { CGPoint(x: c.x + r * cos(CGFloat($0) * .pi / 45), y: c.y + r * sin(CGFloat($0) * .pi / 45)) }
        finishLasso(pts, smart: smart, frame: f)
    }

    /// _trackSelectLasso: / _trackSelectSmartLasso: freehand path; mouse-up closes it. The Lasso fills the path, the Smart Lasso
    /// extracts the object along the pen stroke (SmartLasso in PreviewCore).
    private func trackLasso(from start: NSPoint, smart: Bool, event: NSEvent) {
        guard let f = frameModel else { return }
        selection = nil
        lassoIsSmart = smart
        lassoPoints = [clampToImage(start)]
        _ = dragLoop { p, _ in
            let q = clampToImage(p)
            if let l = lassoPoints.last, hypot(q.x - l.x, q.y - l.y) < Lasso.minPointDistance { return }
            lassoPoints.append(q)
            needsDisplay = true
        }
        let pts = lassoPoints
        lassoPoints = []
        needsDisplay = true
        finishLasso(pts, smart: smart, frame: f)
    }

    private func finishLasso(_ pts: [NSPoint], smart: Bool, frame f: ImageFrame) {
        let w = Int(f.pixelSize.width), h = Int(f.pixelSize.height)
        guard pts.count >= 3 else { return }
        let m: SelectionMask
        if smart {
            guard let buf = RGBABuffer(image: f.adjusted()) else { return }
            m = SmartLasso.mask(in: buf, stroke: pts, penSize: smartLassoPenSize * pixelsPerPoint)
        } else {
            m = Lasso.mask(points: pts, width: w, height: h)
        }
        if !m.isEmpty { selection = .mask(m) }
        controller.onPageChange?()
    }

    private func trackInstantAlpha(from start: NSPoint, event: NSEvent) {
        guard let f = frameModel, let buf = RGBABuffer(image: f.adjusted()) else { return }
        let windowStart = event.locationInWindow
        func update(_ e: NSEvent?) {
            let d = e.map { hypot($0.locationInWindow.x - windowStart.x, $0.locationInWindow.y - windowStart.y) } ?? 0
            let m = InstantAlpha.mask(in: buf, seed: start, tolerance: InstantAlpha.tolerance(forDragDistance: d))
            wandMask = m
            wandOverlay = m.makeImage()
            needsDisplay = true
        }
        update(nil)
        _ = dragLoop { _, e in update(e) }
        wandOverlay = nil
        if let m = wandMask, !m.isEmpty { selection = .mask(m) }
        wandMask = nil
    }

    private func trackNewShape(_ kind: MarkupKind, from start: NSPoint, event: NSEvent) {
        let base = frameModel?.markup ?? []
        var shape: MarkupShape
        if kind.isLinear {
            shape = MarkupShape(line: kind, from: start, to: start)
        } else {
            shape = MarkupShape(kind: kind, bounds: CGRect(origin: start, size: .zero))
        }
        tools.style(&shape)
        shape.lineWidth *= pixelsPerPoint
        shape.fontSize *= pixelsPerPoint
        if kind == .text || kind == .speechBubble {
            shape.textColor = RGBAColor(nsColor: tools.textColor == .black && kind == .text ? .systemRed : tools.textColor)
            shape.text = "Text"
        }
        if kind == .mask { shape.fillColor = .clear }
        var moved = false
        let end = dragLoop { p, e in
            moved = true
            if kind.isLinear {
                shape.end = p
                shape.bounds = CGRect(corner: start, p)
            } else {
                var r = CGRect(corner: start, p)
                if e.modifierFlags.contains(.shift) { let s = max(r.width, r.height); r.size = CGSize(width: s, height: s) }
                shape.bounds = r
            }
            pendingMarkup = base + [shape]
            needsDisplay = true
        }
        pendingMarkup = nil
        if !moved || shape.frame.width < 3 * pixelsPerPoint && shape.frame.height < 3 * pixelsPerPoint {
            // Click without drag: drop a default-sized shape like Preview does.
            let side = 120 * pixelsPerPoint
            let p = end ?? start
            if kind.isLinear {
                shape.start = CGPoint(x: p.x - side / 2, y: p.y); shape.end = CGPoint(x: p.x + side / 2, y: p.y)
                shape.bounds = CGRect(corner: shape.start, shape.end)
            } else {
                let h = kind == .text ? side / 3 : side
                shape.bounds = CGRect(x: p.x - side / 2, y: p.y - h / 2, width: side, height: h)
            }
        }
        let final = shape
        document.edit("Add \(kind.title)") { $0.markup.append(final); return true }
        selectedShape = final.id
        if kind.hasText { beginTextEditing(final) }
    }

    private func trackSketch(from start: NSPoint, event: NSEvent) {
        let base = frameModel?.markup ?? []
        var points = [start]
        var shape = MarkupShape(sketch: [points])
        tools.style(&shape)
        shape.lineWidth *= pixelsPerPoint
        _ = dragLoop { p, _ in
            points.append(p)
            shape.strokes = [points]
            pendingMarkup = base + [shape]
            needsDisplay = true
        }
        pendingMarkup = nil
        shape = { var s = MarkupShape(sketch: [points]); tools.style(&s); s.lineWidth *= pixelsPerPoint; s.id = shape.id; return s }()
        let final = shape
        document.edit("Add Sketch") { $0.markup.append(final); return true }
    }

    private func placeSignature(_ index: Int, at p: NSPoint) {
        guard SignatureStore.shared.signatures.indices.contains(index) else { return }
        let sig = SignatureStore.shared.signatures[index]
        let width = 200 * pixelsPerPoint
        var shape = MarkupShape(sketch: sig.strokes(fittingWidth: width, centeredAt: p))
        shape.strokeColor = RGBAColor(nsColor: .black)
        shape.lineWidth = max(1.5 * pixelsPerPoint, 1)
        document.edit("Add Signature") { $0.markup.append(shape); return true }
        selectedShape = shape.id
    }

    private func trackMove(shape: MarkupShape, from start: NSPoint, event: NSEvent) {
        guard let base = frameModel?.markup, let i = base.firstIndex(where: { $0.id == shape.id }) else { return }
        var moved = false
        _ = dragLoop { p, _ in
            moved = true
            var shapes = base
            shapes[i] = shape.applying(CGAffineTransform(translationX: p.x - start.x, y: p.y - start.y))
            pendingMarkup = shapes
            needsDisplay = true
        }
        if moved, let final = pendingMarkup {
            pendingMarkup = nil
            document.edit("Move") { $0.markup = final; return true }
        }
        pendingMarkup = nil
    }

    private func trackResize(shape: MarkupShape, handle: Int, event: NSEvent) {
        guard let base = frameModel?.markup, let i = base.firstIndex(where: { $0.id == shape.id }) else { return }
        let r = shape.bounds
        let anchors = [CGPoint(x: r.maxX, y: r.maxY), CGPoint(x: r.minX, y: r.maxY), CGPoint(x: r.maxX, y: r.minY), CGPoint(x: r.minX, y: r.minY)]
        _ = dragLoop { p, _ in
            var s = shape
            if shape.kind.isLinear {
                if handle == 0 { s.start = p } else { s.end = p }
                s.bounds = CGRect(corner: s.start, s.end)
            } else {
                s = shape.fitted(to: CGRect(corner: anchors[handle], p))
            }
            var shapes = base
            shapes[i] = s
            pendingMarkup = shapes
            needsDisplay = true
        }
        if let final = pendingMarkup {
            pendingMarkup = nil
            document.edit("Resize") { $0.markup = final; return true }
        }
    }

    // MARK: Keyboard

    override func keyDown(with event: NSEvent) {
        if let chars = event.charactersIgnoringModifiers, let c = chars.unicodeScalars.first {
            switch Int(c.value) {
            case NSDeleteCharacter, NSBackspaceCharacter, NSDeleteFunctionKey:
                deleteSelection(); return
            case 27:
                clearSelection(); return
            case NSLeftArrowFunctionKey, NSRightArrowFunctionKey, NSUpArrowFunctionKey, NSDownArrowFunctionKey:
                if nudge(Int(c.value), big: event.modifierFlags.contains(.shift)) { return }
            default: break
            }
        }
        super.keyDown(with: event)
    }

    private func nudge(_ key: Int, big: Bool) -> Bool {
        let step: CGFloat = big ? 10 : 1
        let dir: CGSize = [NSLeftArrowFunctionKey: CGSize(width: -1, height: 0), NSRightArrowFunctionKey: CGSize(width: 1, height: 0),
                           NSUpArrowFunctionKey: CGSize(width: 0, height: 1), NSDownArrowFunctionKey: CGSize(width: 0, height: -1)][key]!
        if selectedShape == nil, let sel = selection {
            // PVIKImageView2 keyDown:: arrows move the selection by one pixel (ten with Shift).
            let b = sel.bounds
            let dx = min(max(dir.width * step, -b.minX), bounds.width - b.maxX)
            let dy = min(max(dir.height * step, -b.minY), bounds.height - b.maxY)
            switch sel {
            case .rectangle(let r): selection = .rectangle(r.offsetBy(dx: dx, dy: dy))
            case .ellipse(let r): selection = .ellipse(r.offsetBy(dx: dx, dy: dy))
            case .mask(let m): selection = .mask(m.shifted(dx: Int(dx), dy: Int(dy)))
            }
            return true
        }
        if selectedShape == nil {
            // Without a selection the arrows scroll the image by 10 points.
            guard let clip = enclosingScrollView?.contentView else { return false }
            var o = clip.bounds.origin
            o.x += dir.width * 10 * clip.bounds.width / max(clip.frame.width, 1)
            o.y += dir.height * 10 * clip.bounds.height / max(clip.frame.height, 1)
            clip.scroll(to: clip.constrainBoundsRect(NSRect(origin: o, size: clip.bounds.size)).origin)
            enclosingScrollView?.reflectScrolledClipView(clip)
            return true
        }
        guard let id = selectedShape, var shapes = frameModel?.markup, let i = shapes.firstIndex(where: { $0.id == id }) else { return false }
        let d = (big ? 10 : 1) * pixelsPerPoint
        let v: CGSize = [NSLeftArrowFunctionKey: CGSize(width: -d, height: 0), NSRightArrowFunctionKey: CGSize(width: d, height: 0),
                         NSUpArrowFunctionKey: CGSize(width: 0, height: d), NSDownArrowFunctionKey: CGSize(width: 0, height: -d)][key]!
        shapes[i] = shapes[i].applying(CGAffineTransform(translationX: v.width, y: v.height))
        document.edit("Nudge") { $0.markup = shapes; return true }
        return true
    }

    /// Delete: removes the selected shape, or clears the selected pixels to transparent.
    func deleteSelection() {
        if let id = selectedShape {
            selectedShape = nil
            document.edit("Delete") { f in f.markup.removeAll { $0.id == id }; return true }
        } else if let sel = selection {
            selection = nil
            document.edit("Delete") { $0.clear(sel, inverted: false) }
        } else {
            NSSound.beep()
        }
    }

    // MARK: Text editing (inline, like AnnotationKit's text boxes)

    private func beginTextEditing(_ s: MarkupShape) {
        endTextEditing()
        editingShape = s.id
        let r = s.kind == .speechBubble
            ? s.bounds.insetBy(dx: s.bounds.width * 0.1, dy: s.bounds.height * 0.12).offsetBy(dx: 0, dy: s.bounds.height * 0.08)
            : s.bounds.insetBy(dx: 3, dy: 3)
        let tv = NSTextView(frame: r)
        tv.delegate = self
        tv.drawsBackground = false
        tv.isRichText = false
        tv.font = NSFont(name: s.fontName, size: s.fontSize) ?? .systemFont(ofSize: s.fontSize)
        tv.textColor = s.textColor.nsColor
        tv.string = s.text
        tv.textContainerInset = .zero
        tv.textContainer?.lineFragmentPadding = 0
        addSubview(tv)
        window?.makeFirstResponder(tv)
        tv.selectAll(nil)
        textEditor = tv
        needsDisplay = true
    }

    func textDidEndEditing(_ notification: Notification) { endTextEditing() }

    func textView(_ textView: NSTextView, doCommandBy sel: Selector) -> Bool {
        if sel == #selector(cancelOperation(_:)) { endTextEditing(); return true }
        return false
    }

    private func endTextEditing() {
        guard let tv = textEditor, let id = editingShape else { return }
        textEditor = nil
        editingShape = nil
        tv.removeFromSuperview()
        let text = tv.string
        if var shapes = frameModel?.markup, let i = shapes.firstIndex(where: { $0.id == id }), shapes[i].text != text {
            shapes[i].text = text
            document.edit("Text") { $0.markup = shapes; return true }
        }
        needsDisplay = true
    }
}
