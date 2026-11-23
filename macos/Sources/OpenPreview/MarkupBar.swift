import AppKit
import PreviewCore

/// Markup toolbar shown under the window toolbar (AnnotationKit's AKToolbarView in Preview).
final class MarkupBarController: NSTitlebarAccessoryViewController {
    private weak var wc: DocumentWindowController!
    private var toolButtons: [(Tool, NSButton)] = []
    private let shapesButton = NSPopUpButton(frame: .zero, pullsDown: true)
    private let selectionButton = NSPopUpButton(frame: .zero, pullsDown: true)
    private let shapeStyleButton = NSButton()
    private let borderButton = NSButton()
    private let fillButton = NSButton()
    private let textStyleButton = NSButton()
    private var popover: NSPopover?
    fileprivate static weak var latest: MarkupBarController?

    static let widths: [CGFloat] = [0.5, 1, 2, 3, 4, 6, 8, 12]
    static let fonts = ["Helvetica", "Helvetica Neue", "Arial", "Avenir Next", "Georgia", "Times New Roman", "Courier New", "Menlo", "Marker Felt", "Noteworthy"]
    static let sizes: [CGFloat] = [9, 10, 12, 14, 18, 24, 36, 48, 64, 72, 96]

    init(windowController: DocumentWindowController) {
        wc = windowController
        super.init(nibName: nil, bundle: nil)
        layoutAttribute = .bottom
        Self.latest = self
    }

    required init?(coder: NSCoder) { fatalError() }

    private var tools: ToolState { wc.toolState }

    override func loadView() {
        let stack = NSStackView()
        stack.orientation = .horizontal
        stack.spacing = 4
        stack.edgeInsets = NSEdgeInsets(top: 4, left: 10, bottom: 4, right: 10)

        func toolButton(_ sym: String, _ tip: String, _ tool: Tool) -> NSButton {
            let b = NSButton(image: symbol(sym, tip), target: self, action: #selector(toolPressed(_:)))
            b.setButtonType(.pushOnPushOff)
            b.bezelStyle = .texturedRounded
            b.toolTip = tip
            b.tag = toolButtons.count
            toolButtons.append((tool, b))
            return b
        }
        func action(_ sym: String, _ tip: String, _ sel: String) -> NSButton {
            let b = NSButton(image: symbol(sym, tip), target: nil, action: NSSelectorFromString(sel))
            b.bezelStyle = .texturedRounded
            b.toolTip = tip
            return b
        }

        var views: [NSView] = []
        if wc.isPDF {
            views += [toolButton("character.cursor.ibeam", "Text Selection", .textSelection),
                      toolButton("rectangle.dashed", "Rectangular Selection", .rectangularSelection),
                      toolButton("rectangle.inset.filled", "Redact", .redact)]
        } else {
            // Selection tools pull-down like Preview's (Rectangular, Elliptical, Lasso, Smart Lasso); Instant Alpha stays its own button.
            selectionButton.bezelStyle = .texturedRounded
            selectionButton.toolTip = "Selection Tools"
            let menu = NSMenu()
            let head = NSMenuItem(title: "", action: nil, keyEquivalent: ""); menu.addItem(head)
            for (i, t) in Self.selectionTools.enumerated() {
                let it = NSMenuItem(title: t.title, action: #selector(selectionToolPicked(_:)), keyEquivalent: "")
                it.target = self; it.tag = i; it.image = symbol(t.symbol, t.title)
                menu.addItem(it)
            }
            selectionButton.menu = menu
            views += [selectionButton, toolButton("wand.and.stars", "Instant Alpha", .instantAlpha)]
        }
        views.append(toolButton("scribble", "Sketch", .sketch))

        shapesButton.bezelStyle = .texturedRounded
        shapesButton.toolTip = "Shapes"
        let shapeMenu = NSMenu()
        let title = NSMenuItem(title: "", action: nil, keyEquivalent: "")
        title.image = symbol("square.on.circle", "Shapes")
        shapeMenu.addItem(title)
        let kinds: [MarkupKind] = wc.isPDF ? [.line, .arrow, .rectangle, .oval, .speechBubble, .star]
                                           : [.line, .arrow, .rectangle, .roundedRectangle, .oval, .speechBubble, .star, .loupe, .mask]
        for k in kinds {
            let it = NSMenuItem(title: k.title, action: #selector(shapePicked(_:)), keyEquivalent: "")
            it.target = self
            it.tag = MarkupKind.allCases.firstIndex(of: k)!
            shapeMenu.addItem(it)
        }
        shapesButton.menu = shapeMenu
        views.append(shapesButton)
        views.append(toolButton("textformat", "Text", .shape(.text)))

        let sign = NSPopUpButton(frame: .zero, pullsDown: true)
        sign.bezelStyle = .texturedRounded
        sign.toolTip = "Sign"
        let sm = NSMenu()
        let st = NSMenuItem(title: "", action: nil, keyEquivalent: ""); st.image = symbol("signature", "Sign"); sm.addItem(st)
        sm.delegate = SignatureMenuDelegateWithTitle.shared
        sign.menu = sm
        views.append(sign)
        if wc.isPDF { views.append(toolButton("note.text", "Note", .note)) }

        views.append(separator())
        if !wc.isPDF {
            views += [action("slider.horizontal.3", "Adjust Color", "showAdjustColor:"),
                      action("arrow.up.left.and.down.right.and.arrow.up.right.and.down.left", "Adjust Size", "showAdjustSize:")]
            views.append(separator())
        }

        for (b, tip, sel) in [(shapeStyleButton, "Shape Style", #selector(showShapeStyle(_:))),
                              (borderButton, "Border Color", #selector(showBorderColor(_:))),
                              (fillButton, "Fill Color", #selector(showFillColor(_:))),
                              (textStyleButton, "Text Style", #selector(showTextStyle(_:)))] {
            b.bezelStyle = .texturedRounded
            b.imagePosition = .imageOnly
            b.toolTip = tip
            b.target = self; b.action = sel
            b.setAccessibilityLabel(tip)
        }
        views += [shapeStyleButton, borderButton, fillButton, textStyleButton]

        views.forEach { stack.addArrangedSubview($0) }
        view = stack
        refresh()
    }

    private func separator() -> NSView {
        let b = NSBox(); b.boxType = .separator
        b.heightAnchor.constraint(equalToConstant: 20).isActive = true
        return b
    }

    static let selectionTools: [(title: String, symbol: String, tool: Tool)] = [
        ("Rectangular Selection", "rectangle.dashed", .rectangularSelection),
        ("Elliptical Selection", "circle.dashed", .ellipticalSelection),
        ("Lasso Selection", "lasso", .lasso),
        ("Smart Lasso Selection", "lasso.badge.sparkles", .smartLasso),
    ]

    func refresh() {
        guard isViewLoaded else { return }
        for (tool, b) in toolButtons { b.state = tool == tools.tool ? .on : .off }
        if case .shape(let k) = tools.tool, k != .text { shapesButton.item(at: 0)?.image = symbol("square.on.circle.fill", k.title) }
        else { shapesButton.item(at: 0)?.image = symbol("square.on.circle", "Shapes") }
        if let cur = Self.selectionTools.first(where: { $0.tool == tools.tool }) {
            selectionButton.menu?.items.first?.image = symbol(cur.symbol, cur.title)
        } else if selectionButton.menu?.items.first?.image == nil {
            selectionButton.menu?.items.first?.image = symbol("rectangle.dashed", "Rectangular Selection")
        }
        selectionButton.state = Self.selectionTools.contains { $0.tool == tools.tool } ? .on : .off
        shapeStyleButton.image = Self.lineImage(width: tools.lineWidth)
        borderButton.image = Self.swatch(tools.strokeColor, ring: true)
        fillButton.image = Self.swatch(tools.fillColor, ring: false)
        textStyleButton.image = Self.textImage(color: tools.textColor)
        (popover?.contentViewController as? StylePopoverController)?.reload()
    }

    // MARK: Popovers (AnnotationKit shows Shape Style, Border Color, Fill Color and Text Style as popover buttons)

    private func show(_ content: StylePopoverController, from button: NSButton) {
        popover?.close()
        let p = NSPopover()
        p.behavior = .transient
        p.contentViewController = content
        popover = p
        p.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
    }

    func debugShow(_ which: Int) {
        let b = [shapeStyleButton, borderButton, fillButton, textStyleButton][which]
        [showShapeStyle, showBorderColor, showFillColor, showTextStyle][which](b)
    }

    @objc private func showShapeStyle(_ b: NSButton) {
        show(StylePopoverController(sections: [.widths(Self.widths, get: { [unowned self] in tools.lineWidth }, set: { [unowned self] in tools.lineWidth = $0 })]), from: b)
    }

    @objc private func showBorderColor(_ b: NSButton) {
        show(StylePopoverController(sections: [.colors(allowsNone: false, get: { [unowned self] in tools.strokeColor }, set: { [unowned self] in tools.strokeColor = $0 })]), from: b)
    }

    @objc private func showFillColor(_ b: NSButton) {
        show(StylePopoverController(sections: [.colors(allowsNone: true, get: { [unowned self] in tools.fillColor }, set: { [unowned self] in tools.fillColor = $0 })]), from: b)
    }

    @objc private func showTextStyle(_ b: NSButton) {
        show(StylePopoverController(sections: [
            .font(Self.fonts, get: { [unowned self] in tools.fontName }, set: { [unowned self] in tools.fontName = $0 }),
            .size(Self.sizes, get: { [unowned self] in tools.fontSize }, set: { [unowned self] in tools.fontSize = $0 }),
            .colors(allowsNone: false, get: { [unowned self] in tools.textColor }, set: { [unowned self] in tools.textColor = $0 }),
        ]), from: b)
    }

    @objc private func selectionToolPicked(_ item: NSMenuItem) {
        tools.tool = Self.selectionTools[item.tag].tool
        refresh()
    }

    // MARK: Button images (drawn, no Apple assets)

    static func swatch(_ color: NSColor, ring: Bool) -> NSImage {
        NSImage(size: NSSize(width: 22, height: 16), flipped: false) { r in
            let box = r.insetBy(dx: 3, dy: 1.5)
            let path = NSBezierPath(roundedRect: box, xRadius: 3, yRadius: 3)
            if ring {
                path.lineWidth = 3
                color.setStroke(); path.stroke()
            } else if color.alphaComponent == 0 {
                NSColor.secondaryLabelColor.setStroke()
                path.lineWidth = 1; path.stroke()
                let slash = NSBezierPath(); slash.move(to: NSPoint(x: box.minX, y: box.minY)); slash.line(to: NSPoint(x: box.maxX, y: box.maxY))
                NSColor.systemRed.setStroke(); slash.stroke()
            } else {
                color.setFill(); path.fill()
                NSColor.separatorColor.setStroke(); path.lineWidth = 1; path.stroke()
            }
            return true
        }
    }

    static func lineImage(width: CGFloat) -> NSImage {
        NSImage(size: NSSize(width: 22, height: 16), flipped: false) { r in
            let p = NSBezierPath(); p.move(to: NSPoint(x: 3, y: 8)); p.line(to: NSPoint(x: r.maxX - 3, y: 8))
            p.lineWidth = min(max(width, 1), 8)
            NSColor.labelColor.setStroke(); p.stroke()
            return true
        }
    }

    static func textImage(color: NSColor) -> NSImage {
        NSImage(size: NSSize(width: 22, height: 16), flipped: false) { r in
            let s = NSAttributedString(string: "Aa", attributes: [.font: NSFont.systemFont(ofSize: 12, weight: .semibold), .foregroundColor: color])
            let sz = s.size()
            s.draw(at: NSPoint(x: (r.width - sz.width) / 2, y: (r.height - sz.height) / 2))
            return true
        }
    }

    @objc private func toolPressed(_ b: NSButton) {
        let tool = toolButtons[b.tag].0
        if case .redact = tool { RedactionWarning.showIfNeeded(for: wc.window) }
        tools.tool = (tools.tool == tool && tool.isCreation) ? (wc.isPDF ? .textSelection : .rectangularSelection) : tool
        refresh()
    }

    @objc private func shapePicked(_ item: NSMenuItem) {
        tools.tool = .shape(MarkupKind.allCases[item.tag])
    }

}

/// Content of a markup-bar popover. ToolState stays the source of truth: every control reads and writes it through closures.
final class StylePopoverController: NSViewController {
    enum Section {
        case widths([CGFloat], get: () -> CGFloat, set: (CGFloat) -> Void)
        case colors(allowsNone: Bool, get: () -> NSColor, set: (NSColor) -> Void)
        case font([String], get: () -> String, set: (String) -> Void)
        case size([CGFloat], get: () -> CGFloat, set: (CGFloat) -> Void)
    }

    static let palette: [[NSColor]] = {
        let hues: [CGFloat] = [0, 0.06, 0.12, 0.17, 0.33, 0.5, 0.6, 0.75, 0.88]
        let grays = (0..<9).map { NSColor(white: CGFloat(8 - $0) / 8, alpha: 1) }
        let vivid = hues.map { NSColor(hue: $0, saturation: 0.85, brightness: 0.95, alpha: 1) }
        let soft = hues.map { NSColor(hue: $0, saturation: 0.4, brightness: 1, alpha: 1) }
        let dark = hues.map { NSColor(hue: $0, saturation: 0.9, brightness: 0.55, alpha: 1) }
        return [grays, vivid, soft, dark]
    }()

    private let sections: [Section]
    private var refreshers: [() -> Void] = []
    private var colorSetter: ((NSColor) -> Void)?
    private var colorGetter: (() -> NSColor)?

    init(sections: [Section]) {
        self.sections = sections
        super.init(nibName: nil, bundle: nil)
    }

    required init?(coder: NSCoder) { fatalError() }

    func reload() { refreshers.forEach { $0() } }

    override func loadView() {
        let stack = NSStackView()
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 8
        stack.edgeInsets = NSEdgeInsets(top: 10, left: 12, bottom: 10, right: 12)
        for s in sections {
            switch s {
            case .widths(let ws, let get, let set): stack.addArrangedSubview(widthList(ws, get, set))
            case .colors(let none, let get, let set): stack.addArrangedSubview(colorGrid(none, get, set))
            case .font(let fonts, let get, let set):
                let p = NSPopUpButton(frame: .zero, pullsDown: false)
                p.addItems(withTitles: fonts)
                let h = ClosureTarget { _ in if let t = p.titleOfSelectedItem { set(t) } }
                p.target = h; p.action = #selector(ClosureTarget.fire(_:))
                objc_setAssociatedObject(p, &Self.key, h, .OBJC_ASSOCIATION_RETAIN)
                refreshers.append { p.selectItem(withTitle: get()) }
                stack.addArrangedSubview(row("Font", p))
            case .size(let sizes, let get, let set):
                let p = NSPopUpButton(frame: .zero, pullsDown: false)
                p.addItems(withTitles: sizes.map { "\(Int($0)) pt" })
                let h = ClosureTarget { _ in set(sizes[p.indexOfSelectedItem]) }
                p.target = h; p.action = #selector(ClosureTarget.fire(_:))
                objc_setAssociatedObject(p, &Self.key, h, .OBJC_ASSOCIATION_RETAIN)
                refreshers.append { p.selectItem(at: sizes.enumerated().min { abs($0.1 - get()) < abs($1.1 - get()) }!.0) }
                stack.addArrangedSubview(row("Size", p))
            }
        }
        view = stack
        reload()
        preferredContentSize = stack.fittingSize
    }

    private static var key = 0

    private func row(_ title: String, _ v: NSView) -> NSView {
        let l = NSTextField(labelWithString: title)
        l.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        l.widthAnchor.constraint(equalToConstant: 34).isActive = true
        return NSStackView(views: [l, v])
    }

    // Line widths: one row per width, drawn sample line, check mark on the current one.
    private func widthList(_ ws: [CGFloat], _ get: @escaping () -> CGFloat, _ set: @escaping (CGFloat) -> Void) -> NSView {
        let list = NSStackView()
        list.orientation = .vertical
        list.alignment = .leading
        list.spacing = 2
        var buttons: [NSButton] = []
        for w in ws {
            let b = NSButton(title: w == 0.5 ? "\u{00BD} pt" : "\(Int(w)) pt", target: nil, action: nil)
            b.image = MarkupBarController.lineImage(width: w)
            b.imagePosition = .imageLeft
            b.alignment = .left
            b.bezelStyle = .recessed
            b.setButtonType(.pushOnPushOff)
            b.widthAnchor.constraint(equalToConstant: 110).isActive = true
            let h = ClosureTarget { _ in set(w) }
            b.target = h; b.action = #selector(ClosureTarget.fire(_:))
            objc_setAssociatedObject(b, &Self.key, h, .OBJC_ASSOCIATION_RETAIN)
            buttons.append(b); list.addArrangedSubview(b)
        }
        refreshers.append {
            let near = ws.enumerated().min { abs($0.1 - get()) < abs($1.1 - get()) }!.0
            for (i, b) in buttons.enumerated() { b.state = i == near ? .on : .off }
        }
        return list
    }

    // Colour grid plus "No Color" and "Show Colors…" (opens the system colour panel bound to this property).
    private func colorGrid(_ allowsNone: Bool, _ get: @escaping () -> NSColor, _ set: @escaping (NSColor) -> Void) -> NSView {
        let grid = NSGridView()
        grid.rowSpacing = 3; grid.columnSpacing = 3
        var cells: [(NSButton, NSColor)] = []
        for rowColors in Self.palette {
            let views: [NSView] = rowColors.map { c in
                let b = SwatchButton(color: c)
                let h = ClosureTarget { _ in set(c) }
                b.target = h; b.action = #selector(ClosureTarget.fire(_:))
                objc_setAssociatedObject(b, &Self.key, h, .OBJC_ASSOCIATION_RETAIN)
                cells.append((b, c))
                return b
            }
            grid.addRow(with: views)
        }
        refreshers.append {
            let cur = get().usingColorSpace(.sRGB)
            for (b, c) in cells {
                let d = c.usingColorSpace(.sRGB)
                (b as? SwatchButton)?.isCurrent = cur != nil && d != nil && cur!.alphaComponent > 0
                    && abs(cur!.redComponent - d!.redComponent) < 0.01 && abs(cur!.greenComponent - d!.greenComponent) < 0.01
                    && abs(cur!.blueComponent - d!.blueComponent) < 0.01
            }
        }
        let col = NSStackView(views: [grid])
        col.orientation = .vertical
        col.alignment = .leading
        col.spacing = 6
        if allowsNone {
            let none = NSButton(title: "No Fill", target: nil, action: nil)
            none.bezelStyle = .rounded; none.controlSize = .small
            let h = ClosureTarget { _ in set(.clear) }
            none.target = h; none.action = #selector(ClosureTarget.fire(_:))
            objc_setAssociatedObject(none, &Self.key, h, .OBJC_ASSOCIATION_RETAIN)
            col.addArrangedSubview(none)
        }
        let show = NSButton(title: "Show Colors\u{2026}", target: nil, action: nil)
        show.bezelStyle = .rounded; show.controlSize = .small
        let h = ClosureTarget { [weak self] _ in
            self?.colorSetter = set; self?.colorGetter = get
            let panel = NSColorPanel.shared
            panel.showsAlpha = true
            panel.color = get().alphaComponent == 0 ? .white : get()
            panel.setTarget(self); panel.setAction(#selector(StylePopoverController.panelColorChanged(_:)))
            panel.orderFront(nil)
            self?.view.window?.close()
        }
        show.target = h; show.action = #selector(ClosureTarget.fire(_:))
        objc_setAssociatedObject(show, &Self.key, h, .OBJC_ASSOCIATION_RETAIN)
        col.addArrangedSubview(show)
        return col
    }

    @objc func panelColorChanged(_ panel: NSColorPanel) { colorSetter?(panel.color) }
}

/// Target/action adapter so popover controls can call closures.
final class ClosureTarget: NSObject {
    let body: (Any?) -> Void
    init(_ body: @escaping (Any?) -> Void) { self.body = body }
    @objc func fire(_ sender: Any?) { body(sender) }
}

/// Square colour cell with a selection ring.
final class SwatchButton: NSButton {
    let color: NSColor
    var isCurrent = false { didSet { needsDisplay = true } }

    init(color: NSColor) {
        self.color = color
        super.init(frame: NSRect(x: 0, y: 0, width: 18, height: 18))
        isBordered = false
        title = ""
        widthAnchor.constraint(equalToConstant: 18).isActive = true
        heightAnchor.constraint(equalToConstant: 18).isActive = true
        setAccessibilityLabel("Color")
    }

    required init?(coder: NSCoder) { fatalError() }

    override func draw(_ dirtyRect: NSRect) {
        let r = bounds.insetBy(dx: 1.5, dy: 1.5)
        color.setFill(); NSBezierPath(roundedRect: r, xRadius: 3, yRadius: 3).fill()
        NSColor.separatorColor.setStroke(); NSBezierPath(roundedRect: r, xRadius: 3, yRadius: 3).stroke()
        if isCurrent {
            let ring = NSBezierPath(roundedRect: bounds.insetBy(dx: 0.5, dy: 0.5), xRadius: 4, yRadius: 4)
            ring.lineWidth = 2; NSColor.controlAccentColor.setStroke(); ring.stroke()
        }
    }
}

/// Same as the Annotate > Signature menu but keeps the pull-down's title item.
final class SignatureMenuDelegateWithTitle: NSObject, NSMenuDelegate {
    static let shared = SignatureMenuDelegateWithTitle()

    func menuNeedsUpdate(_ menu: NSMenu) {
        let title = menu.items.first
        SignatureMenuDelegate.shared.menuNeedsUpdate(menu)
        if let title { menu.insertItem(title, at: 0) }
    }
}

/// Tools > Select actions for the new selection tools (defined here so the menu can wire them without touching the controller).
extension DocumentWindowController {
    @objc func selectLassoTool(_ sender: Any?) { ensureMarkupBarVisible(); toolState.tool = .lasso }
    @objc func selectSmartLassoTool(_ sender: Any?) { ensureMarkupBarVisible(); toolState.tool = .smartLasso }
}

/// Snapshot-mode (`--do`) helpers for checking the new tools headlessly.
extension DocumentWindowController {
    @objc func debugLassoCircle(_ sender: Any?) { (content as? ImageContentController)?.canvas.debugLasso(smart: false) }
    @objc func debugSmartLassoCircle(_ sender: Any?) { (content as? ImageContentController)?.canvas.debugLasso(smart: true) }
    @objc func debugArmWhitePointDropper(_ sender: Any?) {
        AdjustColorController.shared.windowControllerChanged()
        AdjustColorController.shared.whitePointDropper(nil)
    }
}

extension DocumentWindowController {
    @objc func debugShowShapeStylePopover(_ sender: Any?) { MarkupBarController.latest?.debugShow(0) }
    @objc func debugShowFillPopover(_ sender: Any?) { MarkupBarController.latest?.debugShow(2) }
    @objc func debugShowTextStylePopover(_ sender: Any?) { MarkupBarController.latest?.debugShow(3) }
}
