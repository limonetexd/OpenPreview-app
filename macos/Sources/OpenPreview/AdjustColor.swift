import AppKit
import PreviewCore

/// Tools > Adjust Color… (Preview's PVAdjustColor). Sliders, ranges and transformers follow PVAdjustColor.nib.
final class AdjustColorController: NSWindowController, NSWindowDelegate {
    static let shared = AdjustColorController()

    private struct Row {
        let label: String
        let undo: String
        let range: ClosedRange<Double>
        let get: (ColorAdjustments) -> Double     // model -> slider
        let set: (inout ColorAdjustments, Double) -> Void
        var slider: NSSlider!
    }

    private var rows: [Row] = []
    private let histogram = HistogramLevelsView()
    private weak var target: ImageDocument?
    private var dragStart: ColorAdjustments?

    private init() {
        let panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 318, height: 470),
                            styleMask: [.titled, .closable, .utilityWindow, .nonactivatingPanel], backing: .buffered, defer: true)
        panel.title = "Adjust Color"
        panel.isFloatingPanel = true
        panel.hidesOnDeactivate = true
        panel.becomesKeyOnlyIfNeeded = true
        super.init(window: panel)
        panel.delegate = self
        panel.setFrameAutosaveName("OPAdjustColor")
        build()
    }

    required init?(coder: NSCoder) { fatalError() }

    private func build() {
        let c = RangeTransformer.contrast, s = RangeTransformer.smoothScalar
        rows = [
            Row(label: "Exposure:", undo: "Exposure Change", range: -2...2, get: { $0.exposure }, set: { $0.exposure = $1 }),
            Row(label: "Contrast:", undo: "Contrast Change", range: -1...1, get: { c.toUI($0.contrast) }, set: { $0.contrast = c.toModel($1) }),
            // Preview's highlights slider runs -1...-0.3 and is negated into inputHighlightAmount 1...0.3.
            Row(label: "Highlights:", undo: "Highlights Change", range: -1 ... -0.3, get: { -$0.highlights }, set: { $0.highlights = -$1 }),
            Row(label: "Shadows:", undo: "Shadows Change", range: 0...1, get: { $0.shadows }, set: { $0.shadows = $1 }),
            Row(label: "Saturation:", undo: "Saturation Change", range: 0...2, get: { $0.saturation }, set: { $0.saturation = $1 }),
            Row(label: "Temperature:", undo: "Temperature Change", range: 3500...6500, get: { $0.temperature }, set: { $0.temperature = $1 }),
            Row(label: "Tint:", undo: "Tint Change", range: -150...150, get: { $0.tint }, set: { $0.tint = $1 }),
            Row(label: "Sepia:", undo: "Sepia Change", range: 0...1, get: { $0.sepia }, set: { $0.sepia = $1 }),
            Row(label: "Sharpness:", undo: "Sharpness Change", range: -1...1, get: { s.toUI($0.sharpness) }, set: { $0.sharpness = s.toModel($1) }),
        ]
        let grid = NSGridView()
        grid.rowSpacing = 4
        grid.columnSpacing = 8
        for i in rows.indices {
            let sl = NSSlider(value: 0, minValue: rows[i].range.lowerBound, maxValue: rows[i].range.upperBound,
                              target: self, action: #selector(sliderMoved(_:)))
            sl.numberOfTickMarks = 3
            sl.tag = i
            sl.controlSize = .small
            sl.isContinuous = true
            sl.widthAnchor.constraint(equalToConstant: 170).isActive = true
            rows[i].slider = sl
            let l = NSTextField(labelWithString: rows[i].label)
            l.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
            l.alignment = .right
            grid.addRow(with: [l, sl])
        }
        grid.column(at: 0).xPlacement = .trailing

        histogram.onChange = { [weak self] lo, mid, hi, done in self?.levelsChanged(lo: lo, mid: mid, hi: hi, done: done) }
        let auto = NSButton(title: "Auto Levels", target: self, action: #selector(autoLevels(_:)))
        let reset = NSButton(title: "Reset All", target: self, action: #selector(resetAll(_:)))
        let dropper = NSButton(image: symbol("eyedropper", "White Point Dropper"), target: self, action: #selector(whitePointDropper(_:)))
        dropper.bezelStyle = .texturedRounded
        dropper.toolTip = "Click a neutral part of the image to set the white point"
        let buttons = NSStackView(views: [dropper, auto, NSView(), reset])
        buttons.distribution = .fill

        let stack = NSStackView(views: [histogram, grid, buttons])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 12
        stack.edgeInsets = NSEdgeInsets(top: 14, left: 14, bottom: 14, right: 14)
        histogram.translatesAutoresizingMaskIntoConstraints = false
        histogram.widthAnchor.constraint(equalToConstant: 286).isActive = true
        histogram.heightAnchor.constraint(equalToConstant: 110).isActive = true
        buttons.widthAnchor.constraint(equalTo: histogram.widthAnchor).isActive = true
        grid.setContentHuggingPriority(.required, for: .vertical)
        stack.setHuggingPriority(.required, for: .vertical)
        window?.contentView = stack
        window?.setContentSize(stack.fittingSize)
    }

    func show() {
        windowControllerChanged()
        showWindow(nil)
    }

    /// Re-targets the panel at the frontmost image window.
    func windowControllerChanged() {
        let wc = DocumentWindowController.frontmost
        target = wc?.imageDocument
        window?.title = "Adjust Color"   // Preview keeps a fixed title (PVAdjustColor.nib)
        syncControls()
    }

    /// PVAdjustColor's _inputLevelsTransformer is a PVExponentiationTransformer(2.2): model = knob^2.2, knob = model^(1/2.2)
    /// (levelsShadowThreshold / levelsHighlightThreshold are stored in linear light, the histogram knobs are display-referred).
    static func threshold(_ knob: Double) -> Double { pow(min(max(knob, 0), 1), 2.2) }
    static func knob(_ model: Double) -> Double { pow(min(max(model, 0), 1), 1 / 2.2) }

    private func syncControls() {
        let a = target?.currentFrame?.adjustments ?? ColorAdjustments.neutral
        let enabled = target != nil
        for r in rows {
            r.slider.doubleValue = r.get(a)
            r.slider.isEnabled = enabled
        }
        histogram.image = target?.currentFrame.map { $0.adjustments.apply(to: ImageOps.resize($0.base, to: CGSize(width: 256, height: 256 * $0.pixelSize.height / max($0.pixelSize.width, 1)))?.0 ?? $0.base) }
        histogram.setLevels(lo: Self.knob(a.levelsLow), mid: RangeTransformer.gamma.toUI(a.gamma), hi: Self.knob(a.levelsHigh))
    }

    private var isMouseUp: Bool { NSApp.currentEvent?.type == .leftMouseUp || NSApp.currentEvent?.type == .keyDown }

    @objc private func sliderMoved(_ s: NSSlider) {
        guard let doc = target, var a = doc.currentFrame?.adjustments else { return }
        if dragStart == nil { dragStart = a }
        rows[s.tag].set(&a, s.doubleValue)
        doc.setAdjustmentsLive(a)
        if isMouseUp, let start = dragStart {
            doc.commitAdjustments(from: start, name: rows[s.tag].undo)
            dragStart = nil
            syncControls()
        }
    }

    private func levelsChanged(lo: Double, mid: Double, hi: Double, done: Bool) {
        guard let doc = target, var a = doc.currentFrame?.adjustments else { return }
        if dragStart == nil { dragStart = a }
        a.levelsLow = Self.threshold(lo)
        a.levelsHigh = Self.threshold(hi)
        a.gamma = RangeTransformer.gamma.toModel(mid)
        doc.setAdjustmentsLive(a)
        if done, let start = dragStart {
            doc.commitAdjustments(from: start, name: "Levels Change")
            dragStart = nil
            syncControls()
        }
    }

    /// whitePointDropper: arms a one-shot sample on the front image canvas; the clicked pixel (5x5 average, like
    /// -[PVImageElement setWhiteBalanceFromPoint:]) becomes neutral by solving temperature and tint.
    @objc func whitePointDropper(_ sender: Any?) {
        guard let doc = target, let canvas = (DocumentWindowController.frontmost?.content as? ImageContentController)?.canvas else { NSSound.beep(); return }
        NSApp.activate(ignoringOtherApps: true)
        canvas.window?.makeKeyAndOrderFront(nil)
        canvas.eyedropperHandler = { [weak self, weak doc] p in
            guard let doc, let f = doc.currentFrame else { return }
            self?.setWhiteBalance(from: p, in: doc, frame: f)
        }
    }

    func setWhiteBalance(from p: NSPoint, in doc: ImageDocument, frame f: ImageFrame) {
        var neutral = f
        neutral.adjustments.temperature = 5000
        neutral.adjustments.tint = 0
        guard let buf = RGBABuffer(image: neutral.adjusted()) else { return }
        let cx = Int(p.x.rounded(.down)), cy = buf.height - 1 - Int(p.y.rounded(.down))
        var sum = (0.0, 0.0, 0.0), n = 0.0
        for y in max(0, cy - 2)...min(buf.height - 1, cy + 2) where cy >= -2 && cy < buf.height + 2 {
            for x in max(0, cx - 2)...min(buf.width - 1, cx + 2) where cx >= -2 && cx < buf.width + 2 {
                let o = (y * buf.width + x) * 4
                guard buf.pixels[o + 3] > 0 else { continue }
                sum.0 += WhiteBalance.linear(Double(buf.pixels[o]) / 255)
                sum.1 += WhiteBalance.linear(Double(buf.pixels[o + 1]) / 255)
                sum.2 += WhiteBalance.linear(Double(buf.pixels[o + 2]) / 255)
                n += 1
            }
        }
        guard n > 0 else { NSSound.beep(); return }
        let (t, tint) = WhiteBalance.solve(linearRGB: (sum.0 / n, sum.1 / n, sum.2 / n))
        doc.edit("White Balance Change") { fr in
            fr.adjustments.temperature = t
            fr.adjustments.tint = tint
            return true
        }
        syncControls()
    }

    @objc private func autoLevels(_ sender: Any?) {
        guard let doc = target, let f = doc.currentFrame else { return }
        let (lo, hi) = ColorAdjustments.autoLevels(for: f.base)   // bin / 255 = knob position
        doc.edit("Auto Levels Change") { fr in fr.adjustments.levelsLow = Self.threshold(lo); fr.adjustments.levelsHigh = Self.threshold(hi); return true }
        syncControls()
    }

    @objc private func resetAll(_ sender: Any?) {
        guard let doc = target else { return }
        doc.edit("Reset All") { fr in
            guard !fr.adjustments.isNeutral else { return false }
            fr.adjustments = .neutral
            return true
        }
        syncControls()
    }
}

/// Histogram with black point, midtone and white point knobs (Preview's PVHistogramSlider + HistView).
final class HistogramLevelsView: NSView {
    var image: CGImage? { didSet { computeHistogram(); needsDisplay = true } }
    var onChange: ((Double, Double, Double, Bool) -> Void)?
    private var bins: [[Double]] = []
    private var lo = 0.0, mid = 0.5, hi = 1.0
    private var dragging: Int?
    private var focused = 0     // knob that arrow keys move (PVHistogramSlider: tab / shift-tab cycle, step 0.01)

    override var acceptsFirstResponder: Bool { true }
    override var needsPanelToBecomeKey: Bool { true }
    override func becomeFirstResponder() -> Bool { needsDisplay = true; return true }
    override func resignFirstResponder() -> Bool { needsDisplay = true; return true }

    override func keyDown(with event: NSEvent) {
        guard let c = event.charactersIgnoringModifiers?.unicodeScalars.first else { return }
        let step: Double
        switch Int(c.value) {
        case NSLeftArrowFunctionKey, NSDownArrowFunctionKey: step = -0.01
        case NSRightArrowFunctionKey, NSUpArrowFunctionKey: step = 0.01
        case 9: focused = (focused + 1) % 3; needsDisplay = true; return
        case 25: focused = (focused + 2) % 3; needsDisplay = true; return
        default: super.keyDown(with: event); return
        }
        switch focused {
        case 0: lo = min(max(lo + step, 0), hi - 0.01)
        case 2: hi = max(min(hi + step, 1), lo + 0.01)
        default: mid = min(max(mid + step, 0.01), 0.99)
        }
        needsDisplay = true
        onChange?(lo, mid, hi, true)
    }

    func setLevels(lo: Double, mid: Double, hi: Double) {
        self.lo = lo; self.mid = mid; self.hi = hi; needsDisplay = true
    }

    private func computeHistogram() {
        guard let img = image, let buf = RGBABuffer(image: img) else { bins = []; return }
        var h = [[Double]](repeating: [Double](repeating: 0, count: 256), count: 3)
        for i in stride(from: 0, to: buf.pixels.count, by: 4) where buf.pixels[i + 3] > 0 {
            for c in 0..<3 { h[c][Int(buf.pixels[i + c])] += 1 }
        }
        let peak = max(h.flatMap { $0 }.max() ?? 1, 1)
        bins = h.map { $0.map { sqrt($0 / peak) } }
    }

    private var plot: NSRect { bounds.insetBy(dx: 6, dy: 0).divided(atDistance: 14, from: .minYEdge).remainder }
    private func x(_ v: Double) -> CGFloat { plot.minX + CGFloat(v) * plot.width }

    override func draw(_ dirtyRect: NSRect) {
        NSColor.black.withAlphaComponent(0.85).setFill()
        NSBezierPath(roundedRect: plot, xRadius: 3, yRadius: 3).fill()
        let colors: [NSColor] = [.systemRed, .systemGreen, .systemBlue]
        for (c, b) in bins.enumerated() {
            let p = NSBezierPath()
            p.move(to: NSPoint(x: plot.minX, y: plot.minY))
            for (i, v) in b.enumerated() {
                p.line(to: NSPoint(x: plot.minX + CGFloat(i) / 255 * plot.width, y: plot.minY + CGFloat(v) * (plot.height - 4)))
            }
            p.line(to: NSPoint(x: plot.maxX, y: plot.minY))
            p.close()
            colors[c].withAlphaComponent(0.45).setFill()
            p.fill()
        }
        let midPos = lo + (hi - lo) * mid
        for (i, v) in [lo, midPos, hi].enumerated() {
            let px = x(v)
            let tri = NSBezierPath()
            tri.move(to: NSPoint(x: px, y: plot.minY))
            tri.line(to: NSPoint(x: px - 6, y: bounds.minY + 2))
            tri.line(to: NSPoint(x: px + 6, y: bounds.minY + 2))
            tri.close()
            [NSColor.black, NSColor.gray, NSColor.white][i].setFill()
            tri.fill()
            (window?.firstResponder === self && focused == i ? NSColor.keyboardFocusIndicatorColor : NSColor.secondaryLabelColor).setStroke()
            tri.lineWidth = window?.firstResponder === self && focused == i ? 2 : 1
            tri.stroke()
        }
    }

    override func mouseDown(with event: NSEvent) {
        let p = convert(event.locationInWindow, from: nil)
        let midPos = lo + (hi - lo) * mid
        let candidates = [lo, midPos, hi].map { abs(x($0) - p.x) }
        dragging = candidates.enumerated().min { $0.1 < $1.1 }.map { $0.0 }
        window?.makeFirstResponder(self)
        focused = dragging ?? focused
        drag(event, done: false)
    }

    override func mouseDragged(with event: NSEvent) { drag(event, done: false) }
    override func mouseUp(with event: NSEvent) { drag(event, done: true); dragging = nil }

    private func drag(_ event: NSEvent, done: Bool) {
        guard let d = dragging else { return }
        let v = Double(min(max((convert(event.locationInWindow, from: nil).x - plot.minX) / plot.width, 0), 1))
        switch d {
        case 0: lo = min(v, hi - 0.01)
        case 2: hi = max(v, lo + 0.01)
        default: mid = min(max((v - lo) / max(hi - lo, 0.01), 0.01), 0.99)
        }
        needsDisplay = true
        onChange?(lo, mid, hi, done)
    }
}
