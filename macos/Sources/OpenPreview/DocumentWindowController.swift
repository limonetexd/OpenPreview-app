import AppKit
import PDFKit
import PreviewCore
import UniformTypeIdentifiers

/// What the window needs from the PDF or image content view controller.
protocol ContentController: NSViewController {
    var toolState: ToolState! { get set }
    var onPageChange: (() -> Void)? { get set }
    var pageCount: Int { get }
    var currentPage: Int { get }
    var subtitle: String { get }
    func goToPage(_ index: Int)
    func toolChanged()
    func styleChanged()
    func reloadContent()
    func viewState() -> [String: Any]
    func restore(viewState: [String: Any])
}

enum SidebarMode: Int { case thumbnails = 2, outline = 3, annotations = 4, bookmarks = 5, search = 9 }

/// One document window (Preview's PVWindowController): toolbar, sidebar, content and markup bar.
final class DocumentWindowController: NSWindowController, NSWindowDelegate, NSToolbarDelegate, NSMenuItemValidation,
    NSToolbarItemValidation, NSSharingServicePickerToolbarItemDelegate, NSSearchFieldDelegate {

    let toolState = ToolState()
    private(set) var content: ContentController!
    private(set) var sidebar: SidebarController!
    private let split = NSSplitViewController()
    private var sidebarItem: NSSplitViewItem!
    private var contentItem: NSSplitViewItem!
    private var markupBar: MarkupBarController!
    private var searchField: NSSearchField?
    private var stateObserver: NSObjectProtocol?

    /// The current document (NSWindowController.document is only set after init). In a group window this is the
    /// selected member; every member is listed in the sidebar (Preview: PVWindowController's containers).
    private(set) var model: NSDocument
    /// Documents shown in this window, in sidebar order.
    private(set) var members: [NSDocument]
    var currentIndex: Int { members.firstIndex { $0 === model } ?? 0 }
    var isGroup: Bool { members.count > 1 }
    private var contents: [ObjectIdentifier: ContentController] = [:]
    private var savedViewStates: [ObjectIdentifier: [String: Any]] = [:]
    private var pendingZoom: [ObjectIdentifier: Selector] = [:]
    private var queuedClose: [NSDocument] = []
    var imageDocument: ImageDocument? { model as? ImageDocument }
    var pdfDocument: PDFContainer? { model as? PDFContainer }
    var isPDF: Bool { pdfDocument != nil }

    convenience init(document: NSDocument) { self.init(documents: [document]) }

    init(documents: [NSDocument]) {
        let document = documents[0]
        model = document
        members = documents
        let win = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 960, height: 720),
                           styleMask: [.titled, .closable, .miniaturizable, .resizable],
                           backing: .buffered, defer: false)
        win.toolbarStyle = .unified
        // Preview windows enter native full screen (Preview: -[PVWindowController window:willUseFullScreenPresentationOptions:]).
        win.collectionBehavior.insert(.fullScreenPrimary)
        win.titlebarSeparatorStyle = .automatic
        win.minSize = NSSize(width: 420, height: 300)
        super.init(window: win)
        shouldCascadeWindows = true
        win.delegate = self

        toolState.tool = document is PDFContainer ? .textSelection : .rectangularSelection
        content = makeContent(for: document)
        sidebar = SidebarController(windowController: self)

        sidebarItem = NSSplitViewItem(sidebarWithViewController: sidebar)
        sidebarItem.minimumThickness = 120
        sidebarItem.maximumThickness = 400
        sidebarItem.canCollapse = true
        split.addSplitViewItem(sidebarItem)
        contentItem = NSSplitViewItem(viewController: content)
        contentItem.minimumThickness = 240
        split.addSplitViewItem(contentItem)
        split.splitView.autosaveName = "OPSidebar"
        win.contentViewController = split
        win.setContentSize(NSSize(width: 960, height: 720))

        markupBar = MarkupBarController(windowController: self)
        markupBar.isHidden = true
        win.addTitlebarAccessoryViewController(markupBar)

        let toolbar = NSToolbar(identifier: members.contains { $0 is PDFContainer } ? "OPToolbarPDF" : "OPToolbarImage")
        toolbar.delegate = self
        toolbar.displayMode = .iconOnly
        toolbar.allowsUserCustomization = true
        toolbar.autosavesConfiguration = true
        win.toolbar = toolbar

        toolState.observe { [weak self] change in
            switch change {
            case .tool: self?.content.toolChanged()
            case .style: self?.content.styleChanged()
            case .sync: break
            }
            self?.markupBar.refresh()
        }
        stateObserver = NotificationCenter.default.addObserver(forName: .documentContentChanged, object: nil, queue: .main) { [weak self] note in
            guard let self, let d = note.object as? NSDocument else { return }
            if d === self.model { self.contentChanged() } else if self.members.contains(where: { $0 === d }) { self.sidebar.reload() }
        }
        // Collapse the sidebar for single-page documents, like Preview.
        sidebarItem.isCollapsed = !isGroup && content.pageCount <= 1
        win.center()
    }

    required init?(coder: NSCoder) { fatalError() }

    /// Main document window, or the frontmost one when the app is inactive.
    static var frontmost: DocumentWindowController? {
        if let wc = NSApp.mainWindow?.windowController as? DocumentWindowController { return wc }
        return NSApp.orderedWindows.lazy.compactMap { $0.windowController as? DocumentWindowController }.first
    }

    deinit { if let o = stateObserver { NotificationCenter.default.removeObserver(o) } }

    override func windowDidLoad() { super.windowDidLoad() }

    func didOpen() {
        sidebar.reload()
        sidebarItem.isCollapsed = !isGroup && content.pageCount <= 1
        content.restore(viewState: Prefs.viewState(for: model.fileURL))
        pageChanged()
        window?.makeFirstResponder(content.view)
    }

    override func showWindow(_ sender: Any?) {
        let first = window?.isVisible == false
        super.showWindow(sender)
        if first { didOpen() }
    }

    /// Full screen hides the menu bar and, unless kPVFullscreenAutohidesToolbarOption is off, auto-hides the toolbar.
    func window(_ window: NSWindow, willUseFullScreenPresentationOptions proposed: NSApplication.PresentationOptions)
        -> NSApplication.PresentationOptions {
        var o = proposed
        if Prefs.fullscreenAutohidesToolbar { o.insert(.autoHideToolbar) } else { o.remove(.autoHideToolbar) }
        return o
    }

    func windowWillClose(_ notification: Notification) {
        Prefs.setViewState(content.viewState(), for: model.fileURL)
        for m in members where m !== model {
            if let c = contents[ObjectIdentifier(m)] { Prefs.setViewState(c.viewState(), for: m.fileURL) }
        }
        SlideshowController.stopIfShowing(for: self)
        // Closing a group window closes every member (a single-document window leaves that to AppKit).
        if isGroup {
            let all = members
            members = [model]
            for m in all { m.removeWindowController(self) }
            for m in all { m.close() }
        }
    }

    /// Only group windows take over the close decision (to ask every member about unsaved changes);
    /// single-document windows keep AppKit's own document-close flow.
    override func responds(to aSelector: Selector!) -> Bool {
        if aSelector == #selector(NSWindowDelegate.windowShouldClose(_:)) { return isGroup }
        return super.responds(to: aSelector)
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        guard isGroup else { return true }
        queuedClose = members
        closeNextQueued()
        return false
    }

    private func closeNextQueued() {
        guard let d = queuedClose.first else { return }
        queuedClose.removeFirst()
        d.canClose(withDelegate: self, shouldClose: #selector(document(_:shouldClose:contextInfo:)), contextInfo: nil)
    }

    @objc func document(_ doc: NSDocument, shouldClose: Bool, contextInfo: UnsafeMutableRawPointer?) {
        guard shouldClose else { queuedClose.removeAll(); return }
        removeMember(doc)
        doc.close()
        closeNextQueued()
    }

    // MARK: Group members

    private func makeContent(for doc: NSDocument) -> ContentController {
        if let c = contents[ObjectIdentifier(doc)] { return c }
        let c: ContentController
        if let pdf = doc as? PDFContainer { c = PDFContentController(document: pdf) }
        else { c = ImageContentController(document: doc as! ImageDocument) }
        c.toolState = toolState
        c.onPageChange = { [weak self, weak c] in if let c, c === self?.content { self?.pageChanged() } }
        contents[ObjectIdentifier(doc)] = c
        return c
    }

    func switchTo(_ index: Int, page: Int? = nil) {
        guard members.indices.contains(index) else { return }
        let next = members[index]
        if next !== model { show(next) }
        if let page { content.goToPage(page) }
    }

    private func show(_ next: NSDocument) {
        let wasPDF = isPDF
        savedViewStates[ObjectIdentifier(model)] = content.viewState()
        model = next
        if !next.windowControllers.contains(self) { next.addWindowController(self) }
        document = next
        let first = contents[ObjectIdentifier(next)] == nil
        content = makeContent(for: next)
        split.removeSplitViewItem(contentItem)
        contentItem = NSSplitViewItem(viewController: content)
        contentItem.minimumThickness = 240
        split.addSplitViewItem(contentItem)
        content.view.layoutSubtreeIfNeeded()
        if first { content.restore(viewState: Prefs.viewState(for: next.fileURL)) }
        else if let st = savedViewStates[ObjectIdentifier(next)] { content.restore(viewState: st) }
        if wasPDF != isPDF { toolState.tool = isPDF ? .textSelection : .rectangularSelection }
        content.toolChanged()
        content.styleChanged()
        if let sel = pendingZoom.removeValue(forKey: ObjectIdentifier(next)) { (content as NSObject).perform(sel, with: nil) }
        window?.isDocumentEdited = next.isDocumentEdited
        window?.representedURL = next.fileURL
        window?.makeFirstResponder(content.view)
        sidebar.reload()
        markupBar.refresh()
        pageChanged()
        InspectorController.shared.refresh()
    }

    /// Takes a member out of the group without closing the document. Closes the window when it was the last one.
    func removeMember(_ doc: NSDocument) {
        guard let i = members.firstIndex(where: { $0 === doc }) else { return }
        doc.removeWindowController(self)
        savedViewStates[ObjectIdentifier(doc)] = nil
        contents[ObjectIdentifier(doc)] = nil
        if members.count == 1 {
            members = []
            window?.close()
            return
        }
        if doc === model {
            let neighbour = members[i + 1 < members.count ? i + 1 : i - 1]
            members.remove(at: i)
            show(neighbour)
        } else {
            members.remove(at: i)
            sidebar.reload()
            pageChanged()
        }
    }

    @objc func switchDocument(_ sender: Any?) {
        if let tag = (sender as? NSMenuItem)?.tag { switchTo(tag) }
    }

    @objc func goToPreviousDocument(_ sender: Any?) { switchTo(currentIndex - 1) }
    @objc func goToNextDocument(_ sender: Any?) { switchTo(currentIndex + 1) }

    /// Previous/Next Item walk pages and continue into the neighbouring document.
    @objc func goToPreviousItem(_ sender: Any?) {
        if content.currentPage > 0 { content.goToPage(content.currentPage - 1) }
        else if currentIndex > 0 {
            switchTo(currentIndex - 1)
            content.goToPage(max(content.pageCount - 1, 0))
        }
    }

    @objc func goToNextItem(_ sender: Any?) {
        if content.currentPage < content.pageCount - 1 { content.goToPage(content.currentPage + 1) }
        else if currentIndex < members.count - 1 { switchTo(currentIndex + 1); content.goToPage(0) }
    }

    /// File > Close Selected: closes only the current member of a group (Close Window for a single document).
    @objc func closeSelected(_ sender: Any?) {
        guard isGroup else { window?.performClose(sender); return }
        queuedClose = []
        model.canClose(withDelegate: self, shouldClose: #selector(document(_:shouldClose:contextInfo:)), contextInfo: nil)
    }

    @objc func zoomAllIn(_ sender: Any?) { zoomAll("zoomIn:") }
    @objc func zoomAllOut(_ sender: Any?) { zoomAll("zoomOut:") }
    @objc func zoomAllToFit(_ sender: Any?) { zoomAll("zoomToFit:") }
    @objc func zoomAllToActualSize(_ sender: Any?) { zoomAll("zoomToActualSize:") }

    /// View > Zoom All: the current member zooms now, the others when they are next shown.
    private func zoomAll(_ name: String) {
        let sel = NSSelectorFromString(name)
        for m in members {
            if m === model { (content as NSObject).perform(sel, with: nil) } else { pendingZoom[ObjectIdentifier(m)] = sel }
        }
    }

    // MARK: State updates

    private func contentChanged() {
        content.reloadContent()
        sidebar.reload()
        pageChanged()
        InspectorController.shared.refresh()
    }

    func pageChanged() {
        if isGroup {
            let pages = members.reduce(0) { $0 + (contents[ObjectIdentifier($1)]?.pageCount ?? Self.pageCount(of: $1)) }
            window?.subtitle = "\(members.count) documents, \(pages) total pages"
        } else {
            window?.subtitle = content.subtitle
        }
        sidebar.selectPage(content.currentPage)
        InspectorController.shared.refresh()
        AdjustColorController.shared.windowControllerChanged()
    }

    static func pageCount(of doc: NSDocument) -> Int {
        (doc as? PDFContainer)?.pdf.pageCount ?? (doc as? ImageDocument)?.frames.count ?? 0
    }

    override func windowTitle(forDocumentDisplayName displayName: String) -> String { displayName }

    // MARK: Action routing

    /// Content and sidebar receive menu actions the window controller doesn't implement itself.
    override func supplementalTarget(forAction action: Selector, sender: Any?) -> Any? {
        if content.responds(to: action) { return content }
        if sidebar.responds(to: action) { return sidebar }
        return super.supplementalTarget(forAction: action, sender: sender)
    }

    func validateMenuItem(_ item: NSMenuItem) -> Bool {
        guard let action = item.action else { return false }
        switch action {
        case #selector(toggleSidebarVisibility(_:)):
            item.title = sidebarItem.isCollapsed ? "Show Sidebar" : "Hide Sidebar"
            return true
        case #selector(setSidebarMode(_:)):
            guard let mode = SidebarMode(rawValue: item.tag) else { return false }
            item.state = (!sidebarItem.isCollapsed && sidebar.mode == mode) ? .on : .off
            return isPDF || mode == .thumbnails
        case #selector(toggleMarkupToolbar(_:)):
            item.title = markupBar.isHidden ? "Show Markup Toolbar" : "Hide Markup Toolbar"
            return true
        case #selector(selectTextMarkupTool(_:)), #selector(selectNoteTool(_:)), #selector(selectRedactTool(_:)),
             #selector(selectTextSelectionTool(_:)), #selector(enterPassword(_:)), #selector(editPermissions(_:)),
             #selector(insertBlankPage(_:)), #selector(insertPageFromFile(_:)):
            if action == #selector(enterPassword(_:)) { return pdfDocument?.pdf.isLocked ?? false }
            return isPDF
        case #selector(selectInstantAlphaTool(_:)), #selector(selectEllipticalSelectionTool(_:)), NSSelectorFromString("selectLassoTool:"), NSSelectorFromString("selectSmartLassoTool:"):
            return !isPDF
        case #selector(showInspector(_:)):
            item.title = (InspectorController.shared.window?.isVisible ?? false) ? "Hide Inspector" : "Show Inspector"
            return true
        case #selector(moveDocumentToTrash(_:)):
            // Preview: enabled only for files that exist on disk.
            guard let url = model.fileURL else { return false }
            return FileManager.default.fileExists(atPath: url.path)
        case #selector(goToPreviousDocument(_:)): return currentIndex > 0
        case #selector(goToNextDocument(_:)): return currentIndex < members.count - 1
        case #selector(goToPreviousItem(_:)): return content.currentPage > 0 || currentIndex > 0
        case #selector(goToNextItem(_:)): return content.currentPage < content.pageCount - 1 || currentIndex < members.count - 1
        case #selector(closeSelected(_:)): return true
        case #selector(selectShapeTool(_:)):
            let kind = MarkupKind.allCases[item.tag]
            item.state = toolState.tool == .shape(kind) ? .on : .off
            return !isPDF || ![.mask, .loupe].contains(kind)
        default:
            return responds(to: action)
        }
    }

    func validateToolbarItem(_ item: NSToolbarItem) -> Bool {
        switch item.itemIdentifier {
        case .opHighlight, .opSearch, .opFormFilling: return isPDF
        case .opMarkup:
            // Preview shows the Markup button pressed while the markup toolbar is installed.
            item.image = symbol(markupBar.isHidden ? "pencil.tip.crop.circle" : "pencil.tip.crop.circle.fill", "Markup")
            return true
        default: return true
        }
    }

    // MARK: Sidebar and bars

    @objc func toggleSidebarVisibility(_ sender: Any?) {
        sidebarItem.animator().isCollapsed.toggle()
    }

    @objc func setSidebarMode(_ sender: Any?) {
        guard let tag = (sender as? NSMenuItem)?.tag, let mode = SidebarMode(rawValue: tag) else { return }
        showSidebar(mode)
    }

    func showSidebar(_ mode: SidebarMode) {
        sidebar.mode = mode
        if sidebarItem.isCollapsed { sidebarItem.animator().isCollapsed = false }
    }

    @objc func toggleMarkupToolbar(_ sender: Any?) {
        markupBar.isHidden.toggle()
        if markupBar.isHidden { toolState.tool = isPDF ? .textSelection : .rectangularSelection }
    }

    func ensureMarkupBarVisible() { if markupBar.isHidden { markupBar.isHidden = false } }

    // MARK: Tools

    private func choose(_ tool: Tool) {
        ensureMarkupBarVisible()
        toolState.tool = (toolState.tool == tool && tool.isCreation) ? (isPDF ? .textSelection : .rectangularSelection) : tool
    }

    @objc func selectShapeTool(_ sender: Any?) {
        guard let tag = (sender as? NSMenuItem)?.tag ?? (sender as? NSControl)?.tag,
              MarkupKind.allCases.indices.contains(tag) else { return }
        let kind = MarkupKind.allCases[tag]
        choose(kind == .sketch ? .sketch : .shape(kind))
    }

    @objc func selectTextMarkupTool(_ sender: Any?) {
        let tag = (sender as? NSMenuItem)?.tag ?? 0
        choose(.highlight(PDFMarkupStyle(rawValue: tag) ?? .highlight))
    }

    @objc func selectNoteTool(_ sender: Any?) { choose(.note) }
    @objc func selectRedactTool(_ sender: Any?) {
        RedactionWarning.showIfNeeded(for: window)
        choose(.redact)
    }
    @objc func selectTextSelectionTool(_ sender: Any?) { toolState.tool = .textSelection }
    @objc func selectRectangularSelectionTool(_ sender: Any?) { toolState.tool = .rectangularSelection }
    @objc func selectEllipticalSelectionTool(_ sender: Any?) { toolState.tool = .ellipticalSelection }
    @objc func selectInstantAlphaTool(_ sender: Any?) { ensureMarkupBarVisible(); toolState.tool = .instantAlpha }
    @objc func selectSignatureTool(_ sender: Any?) {
        let tag = (sender as? NSMenuItem)?.tag ?? 0
        guard SignatureStore.shared.signatures.indices.contains(tag) else { return }
        choose(.signature(tag))
    }
    @objc func createSignature(_ sender: Any?) {
        SignaturePanel.run(on: window) { [weak self] index in
            if let index { self?.choose(.signature(index)) }
        }
    }
    @objc func manageSignatures(_ sender: Any?) { SignaturePanel.manage(on: window) }

    // MARK: File

    @objc func exportDocument(_ sender: Any?) { ExportController.runExport(for: self, pdfOnly: false) }
    @objc func exportAsPDF(_ sender: Any?) { ExportController.runExport(for: self, pdfOnly: true) }

    @objc func enterPassword(_ sender: Any?) {
        guard let doc = pdfDocument, let win = window else { return }
        PasswordSheet.ask(on: win, message: "“\(doc.displayName ?? "")” is locked.") { [weak self] pw in
            guard let pw else { return }
            if doc.unlock(with: pw) { self?.contentChanged() } else { NSSound.beep(); self?.enterPassword(nil) }
        }
    }

    @objc func editPermissions(_ sender: Any?) {
        guard let doc = pdfDocument, let win = window else { return }
        PermissionsSheet.run(on: win, document: doc)
    }

    @objc func moveDocumentToTrash(_ sender: Any?) {
        let doc = model
        guard let url = doc.fileURL else { NSSound.beep(); return }
        if isGroup { removeMember(doc) }
        doc.close()
        NSWorkspace.shared.recycle([url])
    }

    @objc func insertBlankPage(_ sender: Any?) {
        guard let doc = pdfDocument else { return }
        let at = content.currentPage + 1
        doc.insert(PDFTools.blankPage(like: doc.pdf.page(at: content.currentPage)), at: at, name: "Insert Blank Page")
        content.goToPage(at)
    }

    @objc func insertPageFromFile(_ sender: Any?) {
        guard let doc = pdfDocument, let win = window else { return }
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.pdf, .image]
        panel.allowsMultipleSelection = true
        panel.beginSheetModal(for: win) { [weak self] r in
            guard r == .OK, let self else { return }
            var at = self.content.currentPage + 1
            for url in panel.urls {
                let before = doc.pdf.pageCount
                do { try doc.insertPages(fromFile: url, at: at) } catch { self.presentError(error) }
                at += doc.pdf.pageCount - before
            }
        }
    }

    @objc func startSlideshow(_ sender: Any?) { SlideshowController.start(for: self) }

    @objc func showInspector(_ sender: Any?) { InspectorController.shared.toggle() }

    @objc func showAdjustColor(_ sender: Any?) {
        guard imageDocument != nil else { NSSound.beep(); return }
        AdjustColorController.shared.show()
    }

    @objc func showAdjustSize(_ sender: Any?) {
        guard let doc = imageDocument, let win = window else { NSSound.beep(); return }
        AdjustSizeSheet.run(on: win, document: doc)
    }

    @objc func assignProfile(_ sender: Any?) {
        guard let doc = imageDocument, let win = window else { NSSound.beep(); return }
        AssignProfileSheet.run(on: win, document: doc)
    }

    @objc func showLocationInfo(_ sender: Any?) {
        guard let props = imageDocument?.currentFrame?.properties,
              let gps = props[kCGImagePropertyGPSDictionary as String] as? [String: Any],
              var lat = gps[kCGImagePropertyGPSLatitude as String] as? Double,
              var lon = gps[kCGImagePropertyGPSLongitude as String] as? Double else {
            let a = NSAlert(); a.messageText = "This image has no location information."
            if let w = window { a.beginSheetModal(for: w) }
            return
        }
        if (gps[kCGImagePropertyGPSLatitudeRef as String] as? String) == "S" { lat = -lat }
        if (gps[kCGImagePropertyGPSLongitudeRef as String] as? String) == "W" { lon = -lon }
        if let url = URL(string: "maps://?ll=\(lat),\(lon)&q=\(lat),\(lon)") { NSWorkspace.shared.open(url) }
    }

    // MARK: Toolbar

    func toolbarDefaultItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] {
        members.contains { $0 is PDFContainer }
            ? [.opView, .opInspector, .opZoom, .opShare, .flexibleSpace, .opHighlight, .opRotate, .opMarkup, .opFormFilling, .opSearch]
            : [.opView, .opInspector, .opZoom, .opShare, .flexibleSpace, .opRotate, .opMarkup]
    }

    func toolbarAllowedItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] {
        // Preview's CommonToolbar.proplist allowedItems, minus the percent-scale field.
        var all = toolbarDefaultItemIdentifiers(toolbar)
        for id in [.opZoomAndActual, .opZoomToFit, .opActualSize, .opPrevNext, .opBackForward, .opGotoPage, .opSlideshow,
                   .opLoupe, .opSelection, .opPrint, .opHighlight, .opFormFilling, .opSearch] as [NSToolbarItem.Identifier]
        where !all.contains(id) { all.append(id) }
        return all + [.space, .flexibleSpace]
    }

    func toolbar(_ toolbar: NSToolbar, itemForItemIdentifier id: NSToolbarItem.Identifier,
                 willBeInsertedIntoToolbar flag: Bool) -> NSToolbarItem? {
        switch id {
        case .opView:
            let item = NSMenuToolbarItem(itemIdentifier: id)
            item.image = symbol("sidebar.leading", "View")
            item.label = "View"
            item.toolTip = "Change how the document is displayed"
            let m = NSMenu()
            m.addItem(MainMenu.item("Hide Sidebar", "toggleSidebarVisibility:"))
            for (t, tag) in [("Thumbnails", 2), ("Table of Contents", 3), ("Highlights and Notes", 4), ("Bookmarks", 5)] {
                let it = MainMenu.item(t, "setSidebarMode:"); it.tag = tag; m.addItem(it)
            }
            m.addItem(MainMenu.item("Contact Sheet", "toggleContactSheet:"))
            m.addItem(.separator())
            for (t, tag) in [("Continuous Scroll", 1), ("Single Page", 2), ("Two Pages", 3)] {
                let it = MainMenu.item(t, "setPageViewMode:"); it.tag = tag; m.addItem(it)
            }
            item.menu = m
            item.showsIndicator = true
            return item
        case .opZoom:
            let group = NSToolbarItemGroup(itemIdentifier: id, images: [symbol("minus.magnifyingglass", "Zoom Out"), symbol("plus.magnifyingglass", "Zoom In")],
                                           selectionMode: .momentary, labels: ["Zoom Out", "Zoom In"],
                                           target: self, action: #selector(zoomSegment(_:)))
            group.label = "Zoom"
            return group
        case .opHighlight:
            // PVMarkupToolbarItem: click toggles highlighting, the menu picks colour or underline/strike-through.
            let item = NSMenuToolbarItem(itemIdentifier: id)
            item.image = symbol("highlighter", "Highlight")
            item.label = "Highlight"
            item.toolTip = "Highlight"
            item.target = self
            item.action = #selector(toolbarHighlight(_:))
            let m = NSMenu()
            for (i, (t, c)) in Self.highlightColors.enumerated() {
                let it = NSMenuItem(title: t, action: #selector(pickHighlightColor(_:)), keyEquivalent: "")
                it.tag = i; it.target = self
                it.image = NSImage(size: NSSize(width: 12, height: 12), flipped: false) { r in c.setFill(); NSBezierPath(ovalIn: r).fill(); return true }
                m.addItem(it)
            }
            m.addItem(.separator())
            for (t, style) in [("Underline", PDFMarkupStyle.underline), ("Strikethrough", .strikeOut)] {
                let it = NSMenuItem(title: t, action: #selector(pickTextMarkupStyle(_:)), keyEquivalent: "")
                it.tag = style.rawValue; it.target = self
                m.addItem(it)
            }
            item.menu = m
            item.showsIndicator = true
            return item
        case .opZoomAndActual:
            let group = NSToolbarItemGroup(itemIdentifier: id, images: [symbol("minus.magnifyingglass", "Zoom Out"), symbol("1.magnifyingglass", "Actual Size"), symbol("plus.magnifyingglass", "Zoom In")],
                                           selectionMode: .momentary, labels: ["Zoom Out", "Actual Size", "Zoom In"],
                                           target: self, action: #selector(zoomAndActualSegment(_:)))
            group.label = "Zoom"
            return group
        case .opBackForward:
            let group = NSToolbarItemGroup(itemIdentifier: id, images: [symbol("chevron.backward", "Back"), symbol("chevron.forward", "Forward")],
                                           selectionMode: .momentary, labels: ["Back", "Forward"],
                                           target: self, action: #selector(backForwardSegment(_:)))
            group.label = "Page History"
            return group
        case .opSelection:
            let item = NSMenuToolbarItem(itemIdentifier: id)
            item.image = symbol("square.dashed", "Selection")
            item.label = "Selection"
            let m = NSMenu()
            for (t, sel) in [("Text Selection", "selectTextSelectionTool:"), ("Rectangular Selection", "selectRectangularSelectionTool:"),
                             ("Elliptical Selection", "selectEllipticalSelectionTool:"), ("Instant Alpha", "selectInstantAlphaTool:")] {
                m.addItem(MainMenu.item(t, sel))
            }
            item.menu = m
            item.showsIndicator = true
            return item
        case .opShare:
            let item = NSSharingServicePickerToolbarItem(itemIdentifier: id)
            item.delegate = self
            item.label = "Share"
            return item
        case .opSearch:
            let item = NSSearchToolbarItem(itemIdentifier: id)
            item.searchField.delegate = self
            item.searchField.target = self
            item.searchField.action = #selector(searchFieldChanged(_:))
            item.searchField.sendsSearchStringImmediately = false
            searchField = item.searchField
            return item
        default:
            let specs: [NSToolbarItem.Identifier: (String, String, Selector)] = [
                .opInspector: ("info.circle", "Inspector", #selector(showInspector(_:))),
                .opRotate: ("rotate.left", "Rotate", NSSelectorFromString("rotateLeft:")),
                .opMarkup: ("pencil.tip.crop.circle", "Markup", #selector(toggleMarkupToolbar(_:))),
                .opHighlight: ("highlighter", "Highlight", #selector(toolbarHighlight(_:))),
                .opFormFilling: ("rectangle.and.pencil.and.ellipsis", "Form Filling", #selector(toolbarFormFilling(_:))),
                .opActualSize: ("1.magnifyingglass", "Actual Size", NSSelectorFromString("zoomToActualSize:")),
                .opZoomToFit: ("arrow.up.left.and.down.right.magnifyingglass", "Zoom to Fit", NSSelectorFromString("zoomToFit:")),
                .opSlideshow: ("play.rectangle", "Slideshow", #selector(startSlideshow(_:))),
                .opPrint: ("printer", "Print", NSSelectorFromString("printDocument:")),
                .opPrevNext: ("arrow.up.doc", "Previous", NSSelectorFromString("goToPreviousPage:")),
                .opGotoPage: ("number", "Page", NSSelectorFromString("goToPageNumber:")),
                .opLoupe: ("loupe", "Magnify", NSSelectorFromString("toggleMagnifier:")),
            ]
            guard let (sym, label, action) = specs[id] else { return nil }
            let item = NSToolbarItem(itemIdentifier: id)
            item.image = symbol(sym, label)
            item.label = label
            item.toolTip = label
            item.action = action
            item.isBordered = true
            return item
        }
    }

    @objc private func zoomSegment(_ sender: NSToolbarItemGroup) {
        NSApp.sendAction(NSSelectorFromString(sender.selectedIndex == 0 ? "zoomOut:" : "zoomIn:"), to: nil, from: self)
    }

    @objc private func zoomAndActualSegment(_ sender: NSToolbarItemGroup) {
        let sel = ["zoomOut:", "zoomToActualSize:", "zoomIn:"][min(max(sender.selectedIndex, 0), 2)]
        NSApp.sendAction(NSSelectorFromString(sel), to: nil, from: self)
    }

    @objc private func backForwardSegment(_ sender: NSToolbarItemGroup) {
        NSApp.sendAction(NSSelectorFromString(sender.selectedIndex == 0 ? "goBackInHistory:" : "goForwardInHistory:"), to: nil, from: self)
    }

    static let highlightColors: [(String, NSColor)] = [
        ("Yellow", .systemYellow), ("Green", .systemGreen), ("Blue", .systemBlue), ("Pink", .systemPink), ("Purple", .systemPurple),
    ]

    @objc private func pickHighlightColor(_ sender: NSMenuItem) {
        guard Self.highlightColors.indices.contains(sender.tag) else { return }
        toolState.highlightColor = Self.highlightColors[sender.tag].1
        toolState.tool = .highlight(.highlight)
    }

    @objc private func pickTextMarkupStyle(_ sender: NSMenuItem) {
        toolState.tool = .highlight(PDFMarkupStyle(rawValue: sender.tag) ?? .highlight)
    }

    @objc private func toolbarHighlight(_ sender: Any?) {
        if case .highlight = toolState.tool { toolState.tool = .textSelection } else { toolState.tool = .highlight(.highlight) }
    }

    @objc private func toolbarFormFilling(_ sender: Any?) { toolState.tool = .textSelection }

    func items(for pickerToolbarItem: NSSharingServicePickerToolbarItem) -> [Any] {
        if let url = model.fileURL { return [url] }
        if let img = imageDocument?.currentFrame?.rendered() { return [NSImage(cgImage: img, size: .zero)] }
        return []
    }

    // MARK: Search

    @objc func searchFieldChanged(_ sender: NSSearchField) {
        (content as? PDFContentController)?.search(sender.stringValue)
        if !sender.stringValue.isEmpty { showSidebar(.search) }
    }

    func focusSearchField() -> Bool {
        guard let f = searchField else { return false }
        window?.makeFirstResponder(f)
        return true
    }
}

extension NSToolbarItem.Identifier {
    static let opView = Self("view")
    static let opInspector = Self("inspector")
    static let opZoom = Self("zoom")
    static let opShare = Self("share")
    static let opHighlight = Self("markup")
    static let opRotate = Self("rotate")
    static let opMarkup = Self("edit_banner")
    static let opFormFilling = Self("form_filling")
    static let opSearch = Self("search")
    static let opActualSize = Self("actual_size")
    static let opZoomToFit = Self("zoom_to_fit")
    static let opSlideshow = Self("slideshow")
    static let opPrint = Self("print")
    static let opPrevNext = Self("previous_next")
    static let opZoomAndActual = Self("zoom_and_actual")
    static let opBackForward = Self("back_forward")
    static let opGotoPage = Self("goto_page")
    static let opLoupe = Self("loupe")
    static let opSelection = Self("selection")
}

/// Warns once that redaction is permanent (Preview: PVPDFSupressPDFRedactionAlertKey).
enum RedactionWarning {
    static let key = "PVPDFSupressPDFRedactionAlertKey"

    static func showIfNeeded(for window: NSWindow?) {
        guard !UserDefaults.standard.bool(forKey: key) else { return }
        let a = NSAlert()
        a.messageText = "Redacted content is permanently removed."
        a.informativeText = "Any content marked for redaction will be permanently deleted when the document is closed."
        a.showsSuppressionButton = true
        a.addButton(withTitle: "OK")
        let done: (NSApplication.ModalResponse) -> Void = { _ in
            if a.suppressionButton?.state == .on { UserDefaults.standard.set(true, forKey: key) }
        }
        if let window { a.beginSheetModal(for: window, completionHandler: done) } else { done(a.runModal()) }
    }
}
