import AppKit
import PDFKit
import PreviewCore
import UniformTypeIdentifiers

/// Tools > Show Inspector (Preview's PVInspectorWindowController). Labels follow PVInspector*.nib.
/// Panel sets per document type (showPanelSetForContentKind: / panelNibs): images = General Info, More Info, Keywords,
/// Annotations; PDF = General Info, Keywords, Encryption (lock), Crop (crop), Annotations. Window title = "<tab> Inspector".
final class InspectorController: NSWindowController, NSTableViewDataSource, NSTableViewDelegate, NSTextFieldDelegate, NSTextViewDelegate {
    static let shared = InspectorController()

    private enum Tab: String {
        case general = "General Info", more = "More Info", keywords = "Keywords", annotations = "Annotations", encryption = "Encryption", crop = "Crop"
        var symbol: String {
            switch self {
            case .general: return "info.circle"
            case .more: return "list.bullet.rectangle"
            case .keywords: return "tag"
            case .annotations: return "text.bubble"
            case .encryption: return "lock"
            case .crop: return "crop"
            }
        }
    }

    private let tabs = NSSegmentedControl()
    private var tabSet: [Tab] = []
    private var selected: Tab = .general
    private let table = NSTableView()
    /// More Info group tabs (PVInspectorImageMetaDataController: one tab per metadata dictionary, remembered in PVInspectorTabForMetaData).
    private let subTabs = NSSegmentedControl()
    private var subTabKeys: [String] = []
    private let emptyLabel = NSTextField(labelWithString: "No document")
    private let keywordHint = NSTextField(labelWithString: "No Keywords")
    private let actions = NSStackView()
    private let noteEditor = NSTextView()
    private let noteScroll = NSScrollView()
    private var rows: [[String]] = []
    private var keywords: [String] = []
    private var annotationRefs: [PDFAnnotation] = []
    private weak var wc: DocumentWindowController?

    private init() {
        let panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 320, height: 440),
                            styleMask: [.titled, .closable, .resizable, .utilityWindow], backing: .buffered, defer: true)
        panel.title = "Inspector"
        panel.isFloatingPanel = true
        panel.hidesOnDeactivate = true
        super.init(window: panel)
        // PVInspectorWindowController restores the previous tab selection.
        if let r = UserDefaults.standard.string(forKey: "OPInspectorSelectedTab"), let t = Tab(rawValue: r) { selected = t }
        panel.setFrameAutosaveName("OPInspector")
        build()
        NotificationCenter.default.addObserver(forName: NSWindow.didBecomeMainNotification, object: nil, queue: .main) { [weak self] _ in self?.refresh() }
    }

    required init?(coder: NSCoder) { fatalError() }

    private func build() {
        tabs.segmentStyle = .texturedRounded
        tabs.trackingMode = .selectOne
        tabs.target = self
        tabs.action = #selector(tabChanged)
        table.dataSource = self
        table.delegate = self
        table.usesAlternatingRowBackgroundColors = true
        table.rowSizeStyle = .small
        let scroll = NSScrollView()
        scroll.documentView = table
        scroll.hasVerticalScroller = true
        actions.orientation = .horizontal
        keywordHint.textColor = .secondaryLabelColor
        noteEditor.isRichText = false
        noteEditor.delegate = self
        noteEditor.font = .systemFont(ofSize: 12)
        noteScroll.documentView = noteEditor
        noteScroll.borderType = .bezelBorder
        noteScroll.hasVerticalScroller = true
        noteScroll.isHidden = true
        noteScroll.heightAnchor.constraint(equalToConstant: 70).isActive = true
        subTabs.segmentStyle = .smallSquare
        subTabs.trackingMode = .selectOne
        subTabs.target = self
        subTabs.action = #selector(subTabChanged)
        subTabs.isHidden = true
        let stack = NSStackView(views: [tabs, subTabs, scroll, noteScroll, actions, keywordHint, emptyLabel])
        stack.orientation = .vertical
        stack.alignment = .centerX
        stack.edgeInsets = NSEdgeInsets(top: 10, left: 10, bottom: 10, right: 10)
        scroll.widthAnchor.constraint(equalTo: stack.widthAnchor, constant: -20).isActive = true
        noteScroll.widthAnchor.constraint(equalTo: stack.widthAnchor, constant: -20).isActive = true
        scroll.heightAnchor.constraint(greaterThanOrEqualToConstant: 250).isActive = true
        window?.contentView = stack
    }

    func toggle() {
        if window?.isVisible == true { close() } else { showWindow(nil); refresh() }
    }

    @objc private func tabChanged() {
        if tabs.selectedSegment >= 0, tabSet.indices.contains(tabs.selectedSegment) {
            selected = tabSet[tabs.selectedSegment]
            UserDefaults.standard.set(selected.rawValue, forKey: "OPInspectorSelectedTab")
        }
        refresh()
    }

    @objc private func subTabChanged() {
        guard subTabs.selectedSegment >= 0, subTabKeys.indices.contains(subTabs.selectedSegment) else { return }
        UserDefaults.standard.set(subTabKeys[subTabs.selectedSegment], forKey: "PVInspectorTabForMetaData")
        refresh()
    }

    private func setTabs(_ set: [Tab]) {
        if set != tabSet {
            tabSet = set
            tabs.segmentCount = set.count
            for (i, t) in set.enumerated() {
                tabs.setImage(symbol(t.symbol, t.rawValue), forSegment: i)
                tabs.setWidth(44, forSegment: i)
                (tabs.cell as? NSSegmentedCell)?.setToolTip(t.rawValue, forSegment: i)
            }
        }
        if !set.contains(selected) { selected = .general }
        tabs.selectedSegment = set.firstIndex(of: selected) ?? 0
    }

    private func setColumns(_ cols: [(String, String, CGFloat)], header: Bool) {
        for c in table.tableColumns { table.removeTableColumn(c) }
        for (id, title, w) in cols {
            let c = NSTableColumn(identifier: .init(id)); c.width = w; c.title = title; table.addTableColumn(c)
        }
        table.headerView = header ? NSTableHeaderView() : nil
    }

    func refresh() {
        guard window?.isVisible == true else { return }
        wc = DocumentWindowController.frontmost
        rows = []
        annotationRefs = []
        actions.arrangedSubviews.forEach { $0.removeFromSuperview() }
        emptyLabel.isHidden = wc != nil
        keywordHint.isHidden = true
        noteScroll.isHidden = true
        subTabs.isHidden = true
        guard let wc, let doc = wc.document as? NSDocument else {
            tabs.isHidden = true
            window?.title = "Inspector"
            table.reloadData(); return
        }
        tabs.isHidden = false
        setTabs(wc.isPDF ? [.general, .keywords, .encryption, .crop, .annotations] : [.general, .more, .keywords, .annotations])
        window?.title = "\(selected.rawValue) Inspector"
        switch selected {
        case .general: setColumns([("k", "", 110), ("v", "", 170)], header: false); general(doc, wc)
        case .more: setColumns([("k", "", 110), ("v", "", 170)], header: false); moreInfo(wc)
        case .keywords: setColumns([("kw", "", 280)], header: false); loadKeywords(wc)
        case .annotations: annotations(wc)
        case .encryption: setColumns([("k", "", 110), ("v", "", 170)], header: false); encryption(wc)
        case .crop: setColumns([("k", "", 110), ("v", "", 170)], header: false); crop(wc)
        }
        table.reloadData()
    }

    private func fileAttributes(_ doc: NSDocument) {
        rows.append(["File name:", doc.fileURL?.lastPathComponent ?? doc.displayName ?? "-"])
        rows.append(["Document type:", doc.fileType.flatMap { UTTypeDescription($0) } ?? "-"])
        if let url = doc.fileURL, let a = try? FileManager.default.attributesOfItem(atPath: url.path) {
            let size = (a[.size] as? Int64) ?? 0
            rows.append(["File size:", ByteCountFormatter.string(fromByteCount: size, countStyle: .file)])
            let df = DateFormatter(); df.dateStyle = .medium; df.timeStyle = .short
            if let c = a[.creationDate] as? Date { rows.append(["Creation date:", df.string(from: c)]) }
            if let m = a[.modificationDate] as? Date { rows.append(["Modification date:", df.string(from: m)]) }
        }
    }

    private func general(_ doc: NSDocument, _ wc: DocumentWindowController) {
        fileAttributes(doc)
        if let f = wc.imageDocument?.currentFrame {
            rows.append(["Image size:", "\(Int(f.pixelSize.width)) × \(Int(f.pixelSize.height)) pixels"])
            rows.append(["Image DPI:", "\(Int(f.dpi.rounded())) pixels/inch"])
            rows.append(["Colour model:", (f.properties[kCGImagePropertyColorModel as String] as? String) ?? colorModel(f.base)])
            rows.append(["ColorSync profile:", (f.properties[kCGImagePropertyProfileName as String] as? String) ?? (f.base.colorSpace?.name as String? ?? "-")])
        } else if let pdf = wc.pdfDocument?.pdf {
            let attrs = pdf.documentAttributes ?? [:]
            rows.append(["Title:", attrs[PDFDocumentAttribute.titleAttribute] as? String ?? "-"])
            rows.append(["Author:", attrs[PDFDocumentAttribute.authorAttribute] as? String ?? "-"])
            rows.append(["Subject:", attrs[PDFDocumentAttribute.subjectAttribute] as? String ?? "-"])
            rows.append(["Content creator:", attrs[PDFDocumentAttribute.creatorAttribute] as? String ?? "-"])
            rows.append(["PDF Producer:", attrs[PDFDocumentAttribute.producerAttribute] as? String ?? "-"])
            rows.append(["PDF version:", "\(pdf.majorVersion).\(pdf.minorVersion)"])
            rows.append(["Page count:", "\(pdf.pageCount)"])
            if let p = pdf.page(at: wc.content.currentPage) {
                let s = p.bounds(for: .mediaBox).size
                rows.append(["Page size:", String(format: "%.2f × %.2f cm (%d × %d pt)", s.width / 72 * 2.54, s.height / 72 * 2.54, Int(s.width), Int(s.height))])
            }
            rows.append(["Encrypted:", pdf.isEncrypted ? (pdf.isLocked ? "Yes (locked)" : "Yes") : "No"])
            if pdf.isEncrypted {
                rows.append(["Printing:", pdf.allowsPrinting ? "Allowed" : "Not allowed"])
                rows.append(["Copying:", pdf.allowsCopying ? "Allowed" : "Not allowed"])
            }
        }
    }

    private func colorModel(_ img: CGImage) -> String {
        switch img.colorSpace?.model {
        case .rgb: return "RGB"
        case .monochrome: return "Gray"
        case .cmyk: return "CMYK"
        default: return "-"
        }
    }

    /// More Info: one sub-tab per metadata dictionary ("General" holds the top-level keys), as in
    /// -[PVInspectorImageMetaDataController updateTabs]; the GPS tab offers Show in Maps / Remove Location Info (updateGPS).
    private func moreInfo(_ wc: DocumentWindowController) {
        if let props = wc.imageDocument?.currentFrame?.properties {
            var groups: [String: [(String, String)]] = [:]
            var order: [String] = []
            func add(_ g: String, _ k: String, _ v: String) { if groups[g] == nil { order.append(g) }; groups[g, default: []].append((k, v)) }
            for (k, v) in props.sorted(by: { $0.key < $1.key }) {
                if let d = v as? [String: Any] {
                    let g = k.trimmingCharacters(in: CharacterSet(charactersIn: "{}"))
                    for (k2, v2) in d.sorted(by: { $0.key < $1.key }) { add(g, k2, describe(v2)) }
                } else {
                    add("General", k, describe(v))
                }
            }
            let preferred = ["General", "Exif", "TIFF", "GPS", "IPTC"]
            subTabKeys = order.sorted { (preferred.firstIndex(of: $0) ?? 99, $0) < (preferred.firstIndex(of: $1) ?? 99, $1) }
            subTabs.isHidden = subTabKeys.isEmpty
            subTabs.segmentCount = subTabKeys.count
            for (i, g) in subTabKeys.enumerated() { subTabs.setLabel(g, forSegment: i); subTabs.setWidth(0, forSegment: i) }
            let saved = UserDefaults.standard.string(forKey: "PVInspectorTabForMetaData") ?? "General"
            let cur = subTabKeys.contains(saved) ? saved : (subTabKeys.first ?? "General")
            subTabs.selectedSegment = subTabKeys.firstIndex(of: cur) ?? 0
            for (k, v) in groups[cur] ?? [] { rows.append([k, v]) }
            if cur == "GPS", props[kCGImagePropertyGPSDictionary as String] != nil {
                let show = NSButton(title: "Show in Maps", target: nil, action: NSSelectorFromString("showLocationInfo:"))
                let remove = NSButton(title: "Remove Location Info", target: self, action: #selector(removeLocation))
                actions.addArrangedSubview(show)
                actions.addArrangedSubview(remove)
            }
        } else if let pdf = wc.pdfDocument?.pdf {
            for (k, v) in (pdf.documentAttributes ?? [:]) { rows.append(["\(k)", describe(v)]) }
        }
    }

    @objc private func removeLocation() {
        wc?.imageDocument?.edit("Remove Location Info") { f in
            guard f.properties[kCGImagePropertyGPSDictionary as String] != nil else { return false }
            f.properties.removeValue(forKey: kCGImagePropertyGPSDictionary as String)
            return true
        }
        refresh()
    }

    // MARK: Keywords (PVInspectorKeywordsController: "Add Keyword" / "Remove Keyword" / "Rename Keyword" undo names)

    private func loadKeywords(_ wc: DocumentWindowController) {
        if let f = wc.imageDocument?.currentFrame {
            keywords = ((f.properties[kCGImagePropertyIPTCDictionary as String] as? [String: Any])?[kCGImagePropertyIPTCKeywords as String] as? [String]) ?? []
        } else if let pdf = wc.pdfDocument?.pdf {
            keywords = (pdf.documentAttributes?[PDFDocumentAttribute.keywordsAttribute] as? [Any])?.compactMap { $0 as? String } ?? []
        }
        rows = keywords.map { [$0] }
        keywordHint.isHidden = !keywords.isEmpty
        let add = NSButton(image: symbol("plus", "Add Keyword"), target: self, action: #selector(addKeyword))
        let remove = NSButton(image: symbol("minus", "Remove Keyword"), target: self, action: #selector(removeKeyword))
        add.bezelStyle = .smallSquare; remove.bezelStyle = .smallSquare
        actions.addArrangedSubview(add); actions.addArrangedSubview(remove)
    }

    private func setKeywords(_ list: [String], undoName: String) {
        guard let wc else { return }
        let old = keywords
        if let img = wc.imageDocument {
            img.edit(undoName) { f in
                var iptc = (f.properties[kCGImagePropertyIPTCDictionary as String] as? [String: Any]) ?? [:]
                if list.isEmpty { iptc.removeValue(forKey: kCGImagePropertyIPTCKeywords as String) } else { iptc[kCGImagePropertyIPTCKeywords as String] = list }
                f.properties[kCGImagePropertyIPTCDictionary as String] = iptc
                return true
            }
        } else if let doc = wc.pdfDocument {
            var attrs = doc.pdf.documentAttributes ?? [:]
            if list.isEmpty { attrs.removeValue(forKey: PDFDocumentAttribute.keywordsAttribute) } else { attrs[PDFDocumentAttribute.keywordsAttribute] = list }
            doc.pdf.documentAttributes = attrs
            doc.undoManager?.registerUndo(withTarget: self) { t in t.setKeywords(old, undoName: undoName) }
            doc.undoManager?.setActionName(undoName)
            doc.updateChangeCount(.changeDone)
        }
        refresh()
    }

    @objc private func addKeyword() {
        var list = keywords
        list.append("")
        keywords = list
        rows = list.map { [$0] }
        keywordHint.isHidden = true
        table.reloadData()
        table.editColumn(0, row: list.count - 1, with: nil, select: true)
    }

    @objc private func removeKeyword() {
        let sel = table.selectedRowIndexes
        guard !sel.isEmpty else { return }
        var list = keywords
        for i in sel.reversed() where list.indices.contains(i) { list.remove(at: i) }
        setKeywords(list, undoName: sel.count > 1 ? "Remove Keywords" : "Remove Keyword")
    }

    func controlTextDidEndEditing(_ n: Notification) {
        guard selected == .keywords, let tf = n.object as? NSTextField else { return }
        let row = table.row(for: tf)
        guard keywords.indices.contains(row) else { return }
        let new = tf.stringValue.trimmingCharacters(in: .whitespaces)
        var list = keywords
        let wasNew = list[row].isEmpty
        if new.isEmpty { list.remove(at: row); if wasNew { keywords = list; refresh(); return } }
        else if list.enumerated().contains(where: { $0.offset != row && $0.element == new }) {
            let a = NSAlert(); a.messageText = "Keyword “\(new)” already exists."
            if wasNew { list.remove(at: row); keywords = list }
            if let w = window { a.beginSheetModal(for: w) { _ in self.refresh() } }
            return
        } else { list[row] = new }
        if list != keywords.filter({ !$0.isEmpty }) || wasNew { setKeywords(list, undoName: wasNew ? "Add Keyword" : "Rename Keyword") }
    }

    // MARK: Encryption (PVInspectorPDFEncryptionController; permissions shown with PermissionView/Print/NoPrint strings)

    private func encryption(_ wc: DocumentWindowController) {
        guard let doc = wc.pdfDocument else { return }
        let pdf = doc.pdf
        rows.append(["Encrypt:", pdf.isEncrypted ? "Yes" : "No"])
        if pdf.isEncrypted {
            rows.append(["Viewing:", pdf.isLocked ? "Password required" : "Allowed"])
            rows.append(["Printing:", pdf.allowsPrinting ? "Allowed" : "Not allowed"])
            rows.append(["Copying:", pdf.allowsCopying ? "Allowed" : "Not allowed"])
        }
        let b = NSButton(title: "Permissions…", target: self, action: #selector(editPermissions))
        actions.addArrangedSubview(b)
    }

    @objc private func editPermissions() {
        guard let wc, let win = wc.window, let doc = wc.pdfDocument else { return }
        PermissionsSheet.run(on: win, document: doc)
    }

    // MARK: Annotations (columns Page / Type / Author / Date + note editor "Click to add note")

    private static func typeName(_ t: String?) -> String {
        switch t ?? "" {
        case "Square": return "Rectangle"
        case "Circle": return "Oval"
        case "StrikeOut": return "Strike Through"
        case "FreeText": return "Text"
        case "Text": return "Note"
        case "Ink": return "Sketch"
        case let x: return x
        }
    }

    private func annotations(_ wc: DocumentWindowController) {
        setColumns([("page", "Page", 44), ("type", "Type", 90), ("author", "Author", 80), ("date", "Date", 80)], header: true)
        let df = DateFormatter(); df.dateStyle = .short; df.timeStyle = .none
        if let pdf = wc.pdfDocument?.pdf {
            for i in 0..<pdf.pageCount {
                for a in pdf.page(at: i)?.annotations ?? [] where !["Widget", "Link", "Popup"].contains(a.type ?? "") {
                    rows.append(["\(i + 1)", Self.typeName(a.type), a.userName ?? "", a.modificationDate.map { df.string(from: $0) } ?? ""])
                    annotationRefs.append(a)
                }
            }
            noteScroll.isHidden = false
            noteEditor.string = ""
            noteEditor.isEditable = false
        } else if let f = wc.imageDocument?.currentFrame {
            for s in f.markup { rows.append(["", s.kind.title, "", s.text]) }
        }
        if rows.isEmpty { rows.append(["", "No annotations", "", ""]) }
    }

    func tableViewSelectionDidChange(_ notification: Notification) {
        guard selected == .annotations, !noteScroll.isHidden else { return }
        let r = table.selectedRow
        noteEditor.isEditable = annotationRefs.indices.contains(r)
        noteEditor.string = noteEditor.isEditable ? (annotationRefs[r].contents ?? "") : ""
    }

    func textDidEndEditing(_ notification: Notification) {
        let r = table.selectedRow
        guard selected == .annotations, annotationRefs.indices.contains(r), annotationRefs[r].contents ?? "" != noteEditor.string else { return }
        annotationRefs[r].contents = noteEditor.string
        wc?.pdfDocument?.updateChangeCount(.changeDone)
    }

    /// PDF metrics: media and crop boxes of the current page.
    private func crop(_ wc: DocumentWindowController) {
        guard let p = wc.pdfDocument?.pdf.page(at: wc.content.currentPage) else { return }
        for (name, box) in [("Media Box:", PDFDisplayBox.mediaBox), ("Crop Box:", .cropBox)] {
            let r = p.bounds(for: box)
            rows.append([name, ""])
            rows.append(["  Left:", String(format: "%.1f pt", r.minX)])
            rows.append(["  Top:", String(format: "%.1f pt", r.maxY)])
            rows.append(["  Width:", String(format: "%.1f pt", r.width)])
            rows.append(["  Height:", String(format: "%.1f pt", r.height)])
        }
        if let m = (wc.content as? PDFContentController)?.pdfView.marquee {
            rows.append(["Selection", String(format: "%.0f × %.0f pt at (%.0f, %.0f)", m.width, m.height, m.minX, m.minY)])
        }
    }

    private func describe(_ v: Any) -> String {
        if let a = v as? [Any] { return a.map { describe($0) }.joined(separator: ", ") }
        return "\(v)"
    }

    func numberOfRows(in tableView: NSTableView) -> Int { rows.count }

    func tableView(_ tableView: NSTableView, viewFor col: NSTableColumn?, row: Int) -> NSView? {
        guard rows.indices.contains(row), let id = col?.identifier.rawValue else { return nil }
        let idx = tableView.tableColumns.firstIndex { $0 === col } ?? 0
        let text = rows[row].indices.contains(idx) ? rows[row][idx] : ""
        let t = NSTextField(labelWithString: text)
        t.font = .systemFont(ofSize: 11, weight: id == "k" ? .medium : .regular)
        t.lineBreakMode = .byTruncatingMiddle
        t.toolTip = text
        if id == "k" { t.alignment = .right }
        if id == "kw" {
            t.isEditable = true; t.isSelectable = true; t.delegate = self
            t.placeholderString = "untitled keyword"
        }
        return t
    }
}

func UTTypeDescription(_ id: String) -> String? { UTType(id)?.localizedDescription ?? id }

// MARK: - Slideshow (View > Slideshow; autoplay every 5 s, controls 32 pt above the bottom, as observed)

final class SlideshowController: NSWindowController {
    private static var current: SlideshowController?
    private weak var source: DocumentWindowController?
    private let imageView = NSImageView()
    private var index = 0
    private var timer: Timer?
    private var hideControls: Timer?
    private let controls = NSStackView()
    private let playButton = NSButton()

    static func start(for wc: DocumentWindowController) {
        current?.stop()
        guard let screen = wc.window?.screen ?? NSScreen.main else { return }
        let s = SlideshowController(source: wc, screen: screen)
        current = s
        s.showWindow(nil)
        s.index = wc.content.currentPage
        s.show()
        NSCursor.setHiddenUntilMouseMoves(true)
    }

    static func stopIfShowing(for wc: DocumentWindowController) { if current?.source === wc { current?.stop() } }

    private init(source: DocumentWindowController, screen: NSScreen) {
        self.source = source
        let w = SlideshowWindow(contentRect: screen.frame, styleMask: .borderless, backing: .buffered, defer: false)
        w.level = .screenSaver
        w.backgroundColor = .black
        w.isOpaque = true
        w.collectionBehavior = [.fullScreenAuxiliary, .canJoinAllSpaces]
        super.init(window: w)
        w.onKey = { [weak self] e in self?.key(e) }
        imageView.imageScaling = .scaleProportionallyUpOrDown
        imageView.frame = w.contentView!.bounds
        imageView.autoresizingMask = [.width, .height]
        w.contentView?.addSubview(imageView)

        func btn(_ sym: String, _ sel: Selector) -> NSButton {
            let b = NSButton(image: symbol(sym, ""), target: self, action: sel)
            b.isBordered = false
            b.contentTintColor = .white
            b.symbolConfiguration = .init(pointSize: 20, weight: .regular)
            return b
        }
        playButton.image = symbol("play.fill", "Play")
        playButton.isBordered = false; playButton.contentTintColor = .white; playButton.target = self; playButton.action = #selector(togglePlay)
        playButton.symbolConfiguration = .init(pointSize: 20, weight: .regular)
        [btn("backward.fill", #selector(prev)), playButton, btn("forward.fill", #selector(next)), btn("xmark.circle", #selector(stop))].forEach { controls.addArrangedSubview($0) }
        controls.spacing = 24
        controls.edgeInsets = NSEdgeInsets(top: 10, left: 20, bottom: 10, right: 20)
        controls.wantsLayer = true
        controls.layer?.backgroundColor = NSColor(white: 0.15, alpha: 0.85).cgColor
        controls.layer?.cornerRadius = 12
        controls.translatesAutoresizingMaskIntoConstraints = false
        w.contentView?.addSubview(controls)
        NSLayoutConstraint.activate([controls.centerXAnchor.constraint(equalTo: w.contentView!.centerXAnchor),
                                     controls.bottomAnchor.constraint(equalTo: w.contentView!.bottomAnchor, constant: -32)])
        w.acceptsMouseMovedEvents = true
        w.onMouseMove = { [weak self] in self?.revealControls() }
        revealControls()
    }

    required init?(coder: NSCoder) { fatalError() }

    private var count: Int { source?.content.pageCount ?? 0 }

    private func show() {
        guard let wc = source else { return }
        let size = window!.frame.size
        if let pdf = wc.pdfDocument?.pdf, let page = pdf.page(at: index) {
            let b = page.bounds(for: .cropBox)
            let k = min(size.width / b.width, size.height / b.height) * (window?.backingScaleFactor ?? 2)
            imageView.image = PDFTools.render(page, scale: k).map { NSImage(cgImage: $0, size: .zero) }
        } else if let f = wc.imageDocument?.frames[safe: index] {
            imageView.image = NSImage(cgImage: f.rendered(), size: .zero)
        }
    }

    @objc private func next() { if index < count - 1 { index += 1; show() } else { timer?.invalidate(); timer = nil; updatePlay() } }
    @objc private func prev() { if index > 0 { index -= 1; show() } }

    @objc private func togglePlay() {
        if timer != nil { timer?.invalidate(); timer = nil } else {
            timer = Timer.scheduledTimer(withTimeInterval: 5, repeats: true) { [weak self] _ in self?.next() }
            hideControls?.fire()
        }
        updatePlay()
    }

    private func updatePlay() { playButton.image = symbol(timer == nil ? "play.fill" : "pause.fill", "Play") }

    private func revealControls() {
        controls.animator().alphaValue = 1
        hideControls?.invalidate()
        hideControls = Timer.scheduledTimer(withTimeInterval: 1, repeats: false) { [weak self] _ in
            self?.controls.animator().alphaValue = 0
            NSCursor.setHiddenUntilMouseMoves(true)
        }
    }

    private func key(_ e: NSEvent) {
        guard let c = e.charactersIgnoringModifiers?.unicodeScalars.first else { return }
        switch Int(c.value) {
        case 27: stop()
        case 32: togglePlay()
        case NSRightArrowFunctionKey, NSDownArrowFunctionKey, NSPageDownFunctionKey: next()
        case NSLeftArrowFunctionKey, NSUpArrowFunctionKey, NSPageUpFunctionKey: prev()
        default: break
        }
    }

    @objc func stop() {
        timer?.invalidate(); hideControls?.invalidate()
        if let wc = source, index != wc.content.currentPage { wc.content.goToPage(index) }
        close()
        if Self.current === self { Self.current = nil }
    }
}

private final class SlideshowWindow: NSWindow {
    var onKey: ((NSEvent) -> Void)?
    var onMouseMove: (() -> Void)?
    override var canBecomeKey: Bool { true }
    override func keyDown(with event: NSEvent) { onKey?(event) }
    override func mouseMoved(with event: NSEvent) { onMouseMove?() }
}

// MARK: - Contact sheet (View > Contact Sheet: thumbnail grid, default 120 pt, zoom steps x1.3)

enum ContactSheet {
    private static var sheets: [ObjectIdentifier: NSScrollView] = [:]

    static func toggle(in wc: DocumentWindowController) {
        guard let content = wc.content.view.superview else { return }
        let key = ObjectIdentifier(wc)
        if let existing = sheets[key] { existing.removeFromSuperview(); sheets[key] = nil; return }
        guard let pdf = wc.pdfDocument?.pdf else { return }
        let flow = NSCollectionViewFlowLayout()
        flow.minimumInteritemSpacing = 16
        flow.minimumLineSpacing = 16
        flow.sectionInset = NSEdgeInsets(top: 20, left: 20, bottom: 20, right: 20)
        let grid = ContactGrid(pdf: pdf) { [weak wc] i in
            wc?.content.goToPage(i)
            if let wc { toggle(in: wc) }
        }
        grid.collectionViewLayout = flow
        grid.flow = flow
        grid.applySize(reload: false)
        let scroll = NSScrollView(frame: content.bounds)
        scroll.autoresizingMask = [.width, .height]
        scroll.documentView = grid
        scroll.hasVerticalScroller = true
        content.addSubview(scroll)
        sheets[key] = scroll
        scroll.window?.makeFirstResponder(grid)
    }
}

private final class ContactGrid: NSCollectionView, NSCollectionViewDataSource {
    let pdf: PDFDocument
    let pick: (Int) -> Void
    var flow: NSCollectionViewFlowLayout?
    /// -[PVThumbnailSidebarController contactSheetThumbnailDefaultSize] (default 120 pt); zoomContactSheetIn/Out scale it by 1.3.
    private var size: CGFloat = {
        let v = UserDefaults.standard.double(forKey: "PVContactSheetThumbnailSize")
        return v >= 30 ? CGFloat(v) : 120
    }()
    private static let step: CGFloat = 1.3

    override var acceptsFirstResponder: Bool { true }

    func applySize(reload: Bool = true) {
        flow?.itemSize = NSSize(width: size, height: size * 1.3 + 18)
        UserDefaults.standard.set(Double(size), forKey: "PVContactSheetThumbnailSize")
        if reload { reloadData() }
    }

    @objc func zoomIn(_ sender: Any?) { size = min(size * Self.step, 600); applySize() }
    @objc func zoomOut(_ sender: Any?) { size = max(size / Self.step, 40); applySize() }

    override func magnify(with event: NSEvent) {
        guard event.phase == .ended else { return }
        if event.magnification > 0 { zoomIn(nil) } else if event.magnification < 0 { zoomOut(nil) }
    }

    override func keyDown(with event: NSEvent) {
        switch event.charactersIgnoringModifiers {
        case "\r", "\u{3}":
            if let i = selectionIndexPaths.sorted().first { pick(i.item) } else { super.keyDown(with: event) }
        case "+", "=": zoomIn(nil)
        case "-": zoomOut(nil)
        default: super.keyDown(with: event)
        }
    }

    init(pdf: PDFDocument, pick: @escaping (Int) -> Void) {
        self.pdf = pdf
        self.pick = pick
        super.init(frame: .zero)
        dataSource = self
        isSelectable = true
        backgroundColors = [.underPageBackgroundColor]
        register(ContactItem.self, forItemWithIdentifier: .init("i"))
    }

    required init?(coder: NSCoder) { fatalError() }

    func collectionView(_ cv: NSCollectionView, numberOfItemsInSection s: Int) -> Int { pdf.pageCount }

    func collectionView(_ cv: NSCollectionView, itemForRepresentedObjectAt ip: IndexPath) -> NSCollectionViewItem {
        let it = ContactItem(); _ = it.view
        let page = pdf.page(at: ip.item)
        it.imageView?.image = page?.thumbnail(of: NSSize(width: size * 2, height: size * 2.6), for: .cropBox)
        it.textField?.stringValue = "\(ip.item + 1)"
        it.onDoubleClick = { [weak self] in self?.pick(ip.item) }
        return it
    }
}

@objc(OPContactItem) private final class ContactItem: NSCollectionViewItem {
    var onDoubleClick: (() -> Void)?

    override func loadView() {
        let v = NSView()
        let iv = NSImageView(); iv.imageScaling = .scaleProportionallyUpOrDown
        let tf = NSTextField(labelWithString: ""); tf.alignment = .center; tf.font = .systemFont(ofSize: 11)
        for s in [iv, tf] as [NSView] { s.translatesAutoresizingMaskIntoConstraints = false; v.addSubview(s) }
        NSLayoutConstraint.activate([
            iv.topAnchor.constraint(equalTo: v.topAnchor), iv.leadingAnchor.constraint(equalTo: v.leadingAnchor),
            iv.trailingAnchor.constraint(equalTo: v.trailingAnchor), iv.bottomAnchor.constraint(equalTo: tf.topAnchor),
            tf.leadingAnchor.constraint(equalTo: v.leadingAnchor), tf.trailingAnchor.constraint(equalTo: v.trailingAnchor),
            tf.bottomAnchor.constraint(equalTo: v.bottomAnchor),
        ])
        view = v
        imageView = iv
        textField = tf
    }

    override func mouseDown(with event: NSEvent) {
        if event.clickCount == 2 { onDoubleClick?() } else { super.mouseDown(with: event) }
    }
}
