import AppKit
import PDFKit
import PreviewCore
import UniformTypeIdentifiers

private let rowDragType = NSPasteboard.PasteboardType("com.openpreview.page-rows")

/// Sidebar (Preview's PVSidebarView with thumbnails, outline, highlights & notes, bookmarks and search results).
final class SidebarController: NSViewController, NSTableViewDataSource, NSTableViewDelegate,
    NSOutlineViewDataSource, NSOutlineViewDelegate, NSMenuItemValidation {

    weak var windowController: DocumentWindowController!
    var mode: SidebarMode = .thumbnails { didSet { if mode != oldValue { showMode() } } }

    private let scroll = NSScrollView()
    private let thumbs = KeyTableView()
    private let outline = NSOutlineView()
    private let list = KeyTableView()
    private let header = NSTextField(labelWithString: "")
    private var headerHeight: NSLayoutConstraint!
    private var thumbCache: [Int: NSImage] = [:]
    /// Thumbnail rows. A group window lists every member: a header row (file name), then one row per page/frame.
    /// A single-document window has no headers, so row == page.
    private struct ThumbRow { var member: Int; var page: Int? }
    private var thumbRows: [ThumbRow] = []
    private var pageRowOffset = 0
    private var members: [NSDocument] { windowController.members }
    private func pdfOf(_ d: NSDocument) -> PDFDocument? { (d as? PDFContainer)?.pdf }
    private func imageOf(_ d: NSDocument) -> ImageDocument? { d as? ImageDocument }

    private func rebuildThumbRows() {
        thumbRows = []
        let cur = windowController.currentIndex
        for (i, m) in members.enumerated() {
            if members.count > 1 { thumbRows.append(ThumbRow(member: i, page: nil)) }
            if i == cur { pageRowOffset = thumbRows.count }
            for p in 0..<DocumentWindowController.pageCount(of: m) { thumbRows.append(ThumbRow(member: i, page: p)) }
        }
    }

    /// Page of the current document shown in `row`, or nil for headers and other members' rows.
    private func currentPage(forRow row: Int) -> Int? {
        guard let r = thumbRows[safe: row], r.member == windowController.currentIndex else { return nil }
        return r.page
    }
    private var selectedCurrentPages: [Int] { thumbs.selectedRowIndexes.compactMap { currentPage(forRow: $0) } }

    /// Test hook: select a thumbnail row as a click would.
    func debugSelectRow(_ row: Int) {
        thumbs.selectRowIndexes([row], byExtendingSelection: false)
    }
    private var listRows: [SidebarRow] = []
    private var syncingSelection = false
    /// Lines of note/markup content shown per row (Preview: "Sidebar Annotations Options", default 3).
    private let contentLines = 3

    init(windowController: DocumentWindowController) {
        self.windowController = windowController
        super.init(nibName: nil, bundle: nil)
    }

    required init?(coder: NSCoder) { fatalError() }

    private var pdf: PDFDocument? { windowController.pdfDocument?.pdf }
    private var image: ImageDocument? { windowController.imageDocument }

    override func loadView() {
        let root = NSView(frame: NSRect(x: 0, y: 0, width: 180, height: 600))
        header.font = .systemFont(ofSize: 12, weight: .semibold)
        header.lineBreakMode = .byTruncatingTail
        header.textColor = .secondaryLabelColor
        header.translatesAutoresizingMaskIntoConstraints = false
        scroll.translatesAutoresizingMaskIntoConstraints = false
        scroll.hasVerticalScroller = true
        scroll.autohidesScrollers = true
        scroll.drawsBackground = false
        root.addSubview(header)
        root.addSubview(scroll)
        headerHeight = header.heightAnchor.constraint(equalToConstant: 0)
        NSLayoutConstraint.activate([
            headerHeight,
            header.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -8),
            header.topAnchor.constraint(equalTo: root.safeAreaLayoutGuide.topAnchor, constant: 6),
            header.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 12),
            scroll.topAnchor.constraint(equalTo: header.bottomAnchor, constant: 4),
            scroll.leadingAnchor.constraint(equalTo: root.leadingAnchor),
            scroll.trailingAnchor.constraint(equalTo: root.trailingAnchor),
            scroll.bottomAnchor.constraint(equalTo: root.bottomAnchor),
        ])

        for t in [thumbs, list] {
            let col = NSTableColumn(identifier: .init("c"))
            t.addTableColumn(col)
            t.headerView = nil
            t.style = .sourceList
            t.dataSource = self
            t.delegate = self
            t.target = self
            t.allowsMultipleSelection = t === thumbs
        }
        thumbs.intercellSpacing = NSSize(width: 0, height: 8)
        thumbs.registerForDraggedTypes([rowDragType, .fileURL])
        thumbs.setDraggingSourceOperationMask([.copy, .move], forLocal: true)
        thumbs.setDraggingSourceOperationMask(.copy, forLocal: false)
        thumbs.onDelete = { [weak self] in self?.deletePages(nil) }
        thumbs.menuProvider = { [weak self] in self?.contextMenu(delete: "Delete") }
        list.onDelete = { [weak self] in self?.deleteListSelection() }
        list.menuProvider = { [weak self] in self?.mode == .search ? nil : self?.contextMenu(delete: "Delete") }
        list.action = #selector(listClicked(_:))
        list.usesAutomaticRowHeights = false

        let ocol = NSTableColumn(identifier: .init("o"))
        outline.addTableColumn(ocol)
        outline.outlineTableColumn = ocol
        outline.headerView = nil
        outline.style = .sourceList
        outline.dataSource = self
        outline.delegate = self
        outline.target = self
        outline.action = #selector(outlineClicked(_:))
        outline.indentationPerLevel = 12

        view = root
        showMode()
    }

    override func viewDidLayout() {
        super.viewDidLayout()
        if mode == .thumbnails { thumbs.noteHeightOfRows(withIndexesChanged: IndexSet(0..<thumbs.numberOfRows)) }
    }

    private func showMode() {
        guard isViewLoaded else { return }
        switch mode {
        case .thumbnails: scroll.documentView = thumbs; setHeader("")
        case .outline: scroll.documentView = outline; setHeader("")
        case .annotations: scroll.documentView = list; setHeader("Highlights and Notes")
        case .bookmarks: scroll.documentView = list; setHeader("Bookmarks")
        case .search: scroll.documentView = list; setHeader(listRows.isEmpty && !lastQuery.isEmpty ? "No Results Found" : "")
        }
        reload()
    }

    private var lastQuery = ""

    private func setHeader(_ t: String) {
        header.stringValue = t
        headerHeight.constant = t.isEmpty ? 0 : 16
    }

    func reload() {
        guard isViewLoaded else { return }
        thumbCache.removeAll()
        rebuildThumbRows()
        switch mode {
        case .thumbnails: thumbs.reloadData(); selectPage(windowController.content.currentPage)
        case .outline: outline.reloadData(); outline.expandItem(nil, expandChildren: false); selectPage(windowController.content.currentPage)
        case .annotations: buildAnnotationRows(); list.reloadData()
        case .bookmarks: buildBookmarkRows(); list.reloadData()
        case .search: list.reloadData()
        }
    }

    func selectPage(_ index: Int) {
        if isViewLoaded, mode == .outline { syncOutlineSelection(to: index); return }
        let row = index + pageRowOffset
        guard isViewLoaded, mode == .thumbnails, index >= 0, row < thumbs.numberOfRows,
              !thumbs.selectedRowIndexes.contains(row) || thumbs.selectedRowIndexes.count > 1 else { return }
        syncingSelection = true
        thumbs.selectRowIndexes([row], byExtendingSelection: false)
        thumbs.scrollRowToVisible(index == 0 && row > 0 ? row - 1 : row)
        syncingSelection = false
    }

    var debugSummary: String {
        "mode=\(mode) rows=\(thumbs.numberOfRows) table=\(thumbs.frame) scroll=\(scroll.frame) doc=\(String(describing: scroll.documentView.map { type(of: $0) })) view=\(view.frame) cols=\(thumbs.tableColumns.map(\.width))"
    }

    var selectedPageIndexes: [Int] { mode == .thumbnails ? selectedCurrentPages : [] }

    // MARK: Thumbnails

    private var headerRowHeight: CGFloat { 26 }

    /// Preview sizes thumbnails to the sidebar: (width - 28) * 0.86.
    private var thumbWidth: CGFloat { max(40, (scroll.contentSize.width - 28) * 0.86) }

    private func aspect(_ d: NSDocument, _ i: Int) -> CGFloat {
        if let p = pdfOf(d)?.page(at: i) {
            let b = p.bounds(for: .cropBox)
            let rotated = p.rotation % 180 != 0
            return rotated ? b.width / max(b.height, 1) : b.height / max(b.width, 1)
        }
        if let f = imageOf(d)?.frames[safe: i] { return f.pixelSize.height / max(f.pixelSize.width, 1) }
        return 1.3
    }

    private func thumbnail(at i: Int) -> NSImage? { thumbnail(member: windowController.currentIndex, page: i) }

    private func thumbnail(member: Int, page i: Int) -> NSImage? {
        guard let d = members[safe: member] else { return nil }
        let key = member << 24 | i
        if let t = thumbCache[key] { return t }
        let w = thumbWidth * 2, h = w * aspect(d, i)
        var img: NSImage?
        if let p = pdfOf(d)?.page(at: i) {
            img = p.thumbnail(of: NSSize(width: w, height: h), for: .cropBox)
        } else if let f = imageOf(d)?.frames[safe: i] {
            let r = f.rendered()
            if let (small, _) = ImageOps.resize(r, to: CGSize(width: w, height: h)) { img = NSImage(cgImage: small, size: .zero) }
        }
        thumbCache[key] = img
        return img
    }

    func numberOfRows(in tableView: NSTableView) -> Int { tableView === thumbs ? thumbRows.count : listRows.count }

    func tableView(_ tableView: NSTableView, heightOfRow row: Int) -> CGFloat {
        guard tableView === thumbs else { return listRowHeight(row) }
        guard let r = thumbRows[safe: row], let page = r.page, let d = members[safe: r.member] else { return headerRowHeight }
        return thumbWidth * aspect(d, page) + 22
    }

    private var listTextWidth: CGFloat { max(60, (list.tableColumns.first?.width ?? scroll.contentSize.width - 47) - 14) }

    private func listRowHeight(_ row: Int) -> CGFloat {
        guard let r = listRows[safe: row] else { return 38 }
        var h: CGFloat = 10
        if !r.title.isEmpty || !r.right.isEmpty { h += 17 }
        func lines(_ a: NSAttributedString, _ max: Int, _ font: NSFont) -> CGFloat {
            guard a.length > 0 else { return 0 }
            let w = a.boundingRect(with: NSSize(width: listTextWidth - (r.color != nil ? 8 : 0), height: 10000),
                                   options: [.usesLineFragmentOrigin, .usesFontLeading]).height
            return min(ceil(w), CGFloat(max) * ceil(font.boundingRectForFont.height)) + 2
        }
        h += lines(r.body, contentLines, SidebarRow.bodyFont)
        h += lines(NSAttributedString(string: r.note, attributes: [.font: SidebarRow.bodyFont]), contentLines, SidebarRow.bodyFont)
        return h
    }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        if tableView === thumbs {
            guard let r = thumbRows[safe: row], let page = r.page else {
                let cell = (tableView.makeView(withIdentifier: .init("docHeader"), owner: nil) as? NSTableCellView) ?? Self.makeHeaderCell()
                cell.textField?.stringValue = thumbRows[safe: row].flatMap { members[safe: $0.member]?.displayName } ?? ""
                return cell
            }
            let cell = (tableView.makeView(withIdentifier: .init("thumb"), owner: nil) as? ThumbnailCell) ?? ThumbnailCell()
            cell.identifier = .init("thumb")
            cell.imageView?.image = thumbnail(member: r.member, page: page)
            let label: String = {
                if let p = members[safe: r.member].flatMap({ pdfOf($0) })?.page(at: page), Prefs.defaults.bool(forKey: Prefs.pdfLogicalPages), let l = p.label { return l }
                return "\(page + 1)"
            }()
            cell.textField?.stringValue = label
            return cell
        }
        let cell = (tableView.makeView(withIdentifier: .init("row"), owner: nil) as? SidebarListCell) ?? SidebarListCell()
        cell.identifier = .init("row")
        if let r = listRows[safe: row] { cell.configure(r, lines: contentLines) }
        return cell
    }

    private static func makeHeaderCell() -> NSTableCellView {
        let cell = NSTableCellView()
        cell.identifier = .init("docHeader")
        let tf = NSTextField(labelWithString: "")
        tf.font = .systemFont(ofSize: 12, weight: .semibold)
        tf.lineBreakMode = .byTruncatingMiddle
        tf.translatesAutoresizingMaskIntoConstraints = false
        cell.addSubview(tf)
        NSLayoutConstraint.activate([
            tf.leadingAnchor.constraint(equalTo: cell.leadingAnchor, constant: 4),
            tf.trailingAnchor.constraint(equalTo: cell.trailingAnchor, constant: -4),
            tf.centerYAnchor.constraint(equalTo: cell.centerYAnchor),
        ])
        cell.textField = tf
        return cell
    }

    func tableView(_ tableView: NSTableView, shouldSelectRow row: Int) -> Bool {
        tableView !== thumbs || thumbRows[safe: row]?.page != nil
    }

    func tableViewSelectionDidChange(_ n: Notification) {
        if (n.object as? NSTableView) === list { return }
        guard (n.object as? NSTableView) === thumbs, !syncingSelection, thumbs.selectedRowIndexes.count == 1,
              let r = thumbRows[safe: thumbs.selectedRow], let page = r.page else { return }
        if r.member != windowController.currentIndex {
            // Another document's thumbnail: switch to it, then go to that page.
            windowController.switchTo(r.member, page: page)
        } else {
            windowController.content.goToPage(page)
        }
    }

    // Drag pages out (as PDF data) and reorder within the sidebar.
    func tableView(_ tableView: NSTableView, pasteboardWriterForRow row: Int) -> NSPasteboardWriting? {
        guard tableView === thumbs else { return nil }
        let item = NSPasteboardItem()
        guard let pageIndex = currentPage(forRow: row) else { return nil }
        item.setString(String(pageIndex), forType: rowDragType)
        if let page = pdf?.page(at: pageIndex), let d = page.dataRepresentation { item.setData(d, forType: .pdf) }
        if let t = thumbnail(at: pageIndex)?.tiffRepresentation { item.setData(t, forType: .tiff) }
        return item
    }

    func tableView(_ tableView: NSTableView, validateDrop info: NSDraggingInfo, proposedRow row: Int,
                   proposedDropOperation op: NSTableView.DropOperation) -> NSDragOperation {
        guard tableView === thumbs else { return [] }
        let count = DocumentWindowController.pageCount(of: windowController.model)
        guard row >= pageRowOffset, row <= pageRowOffset + count else { return [] }
        tableView.setDropRow(row, dropOperation: .above)
        if info.draggingSource as? NSTableView === thumbs { return .move }
        if pdf != nil, info.draggingPasteboard.data(forType: .pdf) != nil || info.draggingPasteboard.pasteboardItems?.contains(where: { $0.data(forType: .pdf) != nil }) == true { return .copy }
        return pdf != nil && info.draggingPasteboard.canReadObject(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) ? .copy : []
    }

    func tableView(_ tableView: NSTableView, acceptDrop info: NSDraggingInfo, row: Int,
                   dropOperation: NSTableView.DropOperation) -> Bool {
        let row = row - pageRowOffset
        let pb = info.draggingPasteboard
        if info.draggingSource as? NSTableView === thumbs {
            let rows = (pb.pasteboardItems ?? []).compactMap { $0.string(forType: rowDragType).flatMap(Int.init) }.sorted()
            guard !rows.isEmpty else { return false }
            if let doc = windowController.pdfDocument {
                // Move each dragged page to sit just before the anchor page (or at the end), keeping order.
                let moving = rows.compactMap { doc.pdf.page(at: $0) }
                let anchor = (row..<doc.pdf.pageCount).lazy.compactMap { doc.pdf.page(at: $0) }.first { p in !moving.contains { $0 === p } }
                doc.undoManager?.beginUndoGrouping()
                for page in moving {
                    let from = doc.pdf.index(for: page)
                    let to = anchor.map { doc.pdf.index(for: $0) } ?? doc.pdf.pageCount
                    doc.movePage(from: from, to: to)
                }
                doc.undoManager?.endUndoGrouping()
            } else if let img = image, rows.count == 1 {
                img.moveFrame(from: rows[0], to: rows[0] < row ? row - 1 : row)
            }
            return true
        }
        if let doc = windowController.pdfDocument, insertPDFData(from: pb, into: doc, at: row) { return true }
        guard let doc = windowController.pdfDocument,
              let urls = pb.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL] else { return false }
        var at = row
        for url in urls {
            let before = doc.pdf.pageCount
            do { try doc.insertPages(fromFile: url, at: at) } catch { presentError(error); return false }
            at += doc.pdf.pageCount - before
        }
        return true
    }

    @objc func deletePages(_ sender: Any?) {
        let rows = IndexSet(selectedCurrentPages)
        guard !rows.isEmpty else { NSSound.beep(); return }
        if let doc = windowController.pdfDocument {
            guard rows.count < doc.pdf.pageCount else { NSSound.beep(); return }
            doc.undoManager?.beginUndoGrouping()
            rows.reversed().forEach { doc.removePage(at: $0) }
            doc.undoManager?.endUndoGrouping()
        } else if let img = image {
            img.deleteFrames(rows)
        }
    }

    /// Pages dropped or pasted as PDF data (from another window or app): each pasteboard item is one or more pages.
    @discardableResult
    private func insertPDFData(from pb: NSPasteboard, into doc: PDFContainer, at index: Int) -> Bool {
        var datas = (pb.pasteboardItems ?? []).compactMap { $0.data(forType: .pdf) }
        if datas.isEmpty, let d = pb.data(forType: .pdf) { datas = [d] }
        let pages = datas.compactMap { PDFDocument(data: $0) }.flatMap { d in (0..<d.pageCount).compactMap { d.page(at: $0)?.copy() as? PDFPage } }
        guard !pages.isEmpty else { return false }
        doc.undoManager?.beginUndoGrouping()
        for (k, p) in pages.enumerated() { doc.insert(p, at: min(index + k, doc.pdf.pageCount)) }
        doc.undoManager?.endUndoGrouping()
        return true
    }

    /// Cmd-C with thumbnails focused: all selected pages as one PDF (plus a TIFF of the first), as Preview's copyCurrentSelectionToPasteboard:.
    @objc func copy(_ sender: Any?) {
        guard mode == .thumbnails, let pdf else { NSSound.beep(); return }
        let rows = selectedCurrentPages
        guard !rows.isEmpty else { NSSound.beep(); return }
        let out = PDFDocument()
        for r in rows { if let p = pdf.page(at: r)?.copy() as? PDFPage { out.insert(p, at: out.pageCount) } }
        guard let data = out.dataRepresentation() else { NSSound.beep(); return }
        let pb = NSPasteboard.general
        pb.clearContents()
        let item = NSPasteboardItem()
        item.setData(data, forType: .pdf)
        if let first = rows.first, let t = thumbnail(at: first)?.tiffRepresentation { item.setData(t, forType: .tiff) }
        pb.writeObjects([item])
    }

    /// Cmd-V with thumbnails focused: insert copied pages after the last selected page.
    @objc func paste(_ sender: Any?) {
        guard mode == .thumbnails, let doc = windowController.pdfDocument else { NSSound.beep(); return }
        let at = (selectedCurrentPages.last ?? (doc.pdf.pageCount - 1)) + 1
        if !insertPDFData(from: .general, into: doc, at: at) { NSSound.beep() }
    }

    @objc func delete(_ sender: Any?) {
        if mode == .thumbnails { deletePages(sender) } else { deleteListSelection() }
    }

    private func contextMenu(delete title: String) -> NSMenu {
        let m = NSMenu()
        m.addItem(withTitle: title, action: #selector(delete(_:)), keyEquivalent: "").target = self
        return m
    }

    /// Delete in the Highlights and Notes list removes the annotation; in Bookmarks it removes the bookmark.
    private func deleteListSelection() {
        let rows = list.selectedRowIndexes
        guard !rows.isEmpty else { NSSound.beep(); return }
        if mode == .annotations, let doc = windowController.pdfDocument {
            let anns = rows.compactMap { listRows[safe: $0]?.payload as? PDFAnnotation }
            doc.undoManager?.beginUndoGrouping()
            anns.forEach { doc.remove($0) }
            doc.undoManager?.endUndoGrouping()
        } else if mode == .bookmarks, let url = windowController.pdfDocument?.fileURL {
            rows.compactMap { listRows[safe: $0]?.page }.forEach { BookmarkStore.toggle(page: $0, for: url) }
            (windowController.content as? PDFContentController)?.pdfView.refreshBookmarkRibbons()
            reload()
        }
    }

    func validateMenuItem(_ item: NSMenuItem) -> Bool {
        switch item.action {
        case #selector(copy(_:)): return mode == .thumbnails && !thumbs.selectedRowIndexes.isEmpty
        case #selector(paste(_:)):
            return mode == .thumbnails && windowController.pdfDocument != nil
                && (NSPasteboard.general.data(forType: .pdf) != nil)
        case #selector(delete(_:)): return mode == .thumbnails ? !thumbs.selectedRowIndexes.isEmpty : !list.selectedRowIndexes.isEmpty
        default: return true
        }
    }

    // MARK: Outline

    func outlineView(_ ov: NSOutlineView, numberOfChildrenOfItem item: Any?) -> Int {
        ((item as? PDFOutline) ?? pdf?.outlineRoot)?.numberOfChildren ?? 0
    }

    func outlineView(_ ov: NSOutlineView, child index: Int, ofItem item: Any?) -> Any {
        ((item as? PDFOutline) ?? pdf!.outlineRoot!).child(at: index)!
    }

    func outlineView(_ ov: NSOutlineView, isItemExpandable item: Any) -> Bool { ((item as? PDFOutline)?.numberOfChildren ?? 0) > 0 }

    func outlineView(_ ov: NSOutlineView, viewFor tableColumn: NSTableColumn?, item: Any) -> NSView? {
        let c = NSTableCellView()
        let t = NSTextField(labelWithString: ((item as? PDFOutline)?.label ?? "")
            .components(separatedBy: .newlines).joined(separator: " "))
        t.font = .systemFont(ofSize: 11)
        t.lineBreakMode = .byTruncatingTail
        t.translatesAutoresizingMaskIntoConstraints = false
        c.addSubview(t)
        c.textField = t
        NSLayoutConstraint.activate([t.leadingAnchor.constraint(equalTo: c.leadingAnchor, constant: 2),
                                     t.trailingAnchor.constraint(lessThanOrEqualTo: c.trailingAnchor),
                                     t.centerYAnchor.constraint(equalTo: c.centerYAnchor)])
        return c
    }

    @objc private func outlineClicked(_ sender: Any?) { openOutlineItem(at: outline.clickedRow) }

    private func openOutlineItem(at row: Int) {
        guard let item = outline.item(atRow: row) as? PDFOutline,
              let pv = (windowController.content as? PDFContentController)?.pdfView else { return }
        if let d = item.destination { pv.go(to: d) } else if let a = item.action { pv.perform(a) }
    }

    func outlineViewSelectionDidChange(_ n: Notification) {
        guard !syncingSelection, outline.selectedRow >= 0 else { return }
        openOutlineItem(at: outline.selectedRow)
    }

    func outlineViewItemDidExpand(_ n: Notification) { syncOutlineSelection(to: windowController.content.currentPage) }

    /// Preview keeps the outline row of the section containing the current page selected.
    private func syncOutlineSelection(to page: Int) {
        guard let pdf, outline.numberOfRows > 0 else { return }
        var best = -1
        for r in 0..<outline.numberOfRows {
            guard let p = (outline.item(atRow: r) as? PDFOutline)?.destination?.page else { continue }
            if pdf.index(for: p) <= page { best = r }
        }
        guard best >= 0, outline.selectedRow != best else { return }
        syncingSelection = true
        outline.selectRowIndexes([best], byExtendingSelection: false)
        outline.scrollRowToVisible(best)
        syncingSelection = false
    }

    // MARK: Lists

    private func pageLabel(_ i: Int) -> String {
        if let l = pdf?.page(at: i)?.label, !l.isEmpty { return l }
        return "\(i + 1)"
    }

    /// Highlights and Notes: text-markup and note annotations only, ordered by page then position, with author,
    /// page, the marked text, and the note.
    private func buildAnnotationRows() {
        listRows = []
        guard let pdf else { return }
        for i in 0..<pdf.pageCount {
            guard let page = pdf.page(at: i) else { continue }
            let anns = page.annotations.filter { a in
                let t = (a.type ?? "").trimmingCharacters(in: CharacterSet(charactersIn: "/"))
                return ["Highlight", "Underline", "StrikeOut", "Text"].contains(t)
            }.sorted { a, b in
                abs(a.bounds.maxY - b.bounds.maxY) > 1 ? a.bounds.maxY > b.bounds.maxY : a.bounds.minX < b.bounds.minX
            }
            for a in anns {
                let t = (a.type ?? "").trimmingCharacters(in: CharacterSet(charactersIn: "/"))
                var r = SidebarRow(page: i, payload: a)
                r.title = a.userName ?? ""
                r.right = pageLabel(i)
                let note = (a.contents ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                if t == "Text" {
                    r.body = NSAttributedString(string: note, attributes: SidebarRow.bodyAttrs)
                } else {
                    let marked = (page.selection(for: a.bounds)?.string ?? "")
                        .components(separatedBy: .whitespacesAndNewlines).filter { !$0.isEmpty }.joined(separator: " ")
                    r.body = NSAttributedString(string: marked, attributes: SidebarRow.bodyAttrs)
                    r.note = note == marked ? "" : note
                }
                r.color = a.color
                if r.title.isEmpty && r.body.length == 0 && r.note.isEmpty { r.title = t == "Text" ? "Note" : t }
                listRows.append(r)
            }
        }
    }

    /// Bookmarks: page number or label plus a one-line-ish summary of the page text (whitespace collapsed, <=128 chars),
    /// "No Content" for pages without text.
    private func buildBookmarkRows() {
        listRows = []
        guard let url = windowController.pdfDocument?.fileURL, let pdf else { return }
        for i in BookmarkStore.pages(for: url).sorted() where i < pdf.pageCount {
            let raw = String((pdf.page(at: i)?.string ?? "").prefix(1536))
            var text = raw.components(separatedBy: .whitespacesAndNewlines).filter { !$0.isEmpty }.joined(separator: " ")
            if text.count > 128 { text = String(text.prefix(128)) }
            if text.isEmpty { text = "No Content" }
            var r = SidebarRow(page: i, payload: nil)
            r.right = pageLabel(i)
            r.body = NSAttributedString(string: text, attributes: SidebarRow.bodyAttrs)
            listRows.append(r)
        }
    }

    /// Search results: one row per page (in page order) titled "Page <label>", with the match count and the first
    /// match in context with the query terms in bold.
    func showSearchResults(_ results: [PDFSelection], query: String) {
        lastQuery = query
        var order: [Int] = []
        var byPage: [Int: [PDFSelection]] = [:]
        for sel in results {
            let page = sel.pages.first.map { pdf?.index(for: $0) ?? 0 } ?? 0
            if byPage[page] == nil { order.append(page) }
            byPage[page, default: []].append(sel)
        }
        listRows = order.sorted().map { page in
            let sels = byPage[page]!
            var r = SidebarRow(page: page, payload: sels)
            r.title = "Page \(pageLabel(page))"
            r.right = sels.count == 1 ? "1 match" : "\(sels.count) matches"
            let ctx = sels[0].copy() as! PDFSelection
            ctx.extendForLineBoundaries()
            let line = (ctx.string ?? sels[0].string ?? "").components(separatedBy: .whitespacesAndNewlines)
                .filter { !$0.isEmpty }.joined(separator: " ")
            let att = NSMutableAttributedString(string: line, attributes: SidebarRow.bodyAttrs)
            let ns = line as NSString
            var from = 0
            while query.count > 0, from < ns.length {
                let rg = ns.range(of: query, options: [.caseInsensitive, .diacriticInsensitive], range: NSRange(location: from, length: ns.length - from))
                if rg.location == NSNotFound { break }
                att.addAttribute(.font, value: NSFont.boldSystemFont(ofSize: 11), range: rg)
                from = rg.location + max(rg.length, 1)
            }
            r.body = att
            return r
        }
        setHeader(results.isEmpty ? "No Results Found" : "")
        if mode != .search { mode = .search } else { list.reloadData() }
    }

    @objc private func listClicked(_ sender: Any?) {
        let row = list.clickedRow
        guard listRows.indices.contains(row) else { return }
        let r = listRows[row]
        if let sels = r.payload as? [PDFSelection], let sel = sels.first, let pc = windowController.content as? PDFContentController {
            // Preview: highlight every match on the page and focus the first.
            pc.pdfView.setCurrentSelection(sel, animate: true)
            pc.pdfView.go(to: sel)
        } else if let a = r.payload as? PDFAnnotation, let pc = windowController.content as? PDFContentController, let page = a.page {
            pc.pdfView.go(to: a.bounds, on: page)
            pc.pdfView.selectedAnnotation = a
        } else {
            windowController.content.goToPage(r.page)
        }
    }
}

/// Table cell showing a page thumbnail with its number underneath.
final class ThumbnailCell: NSTableCellView {
    init() {
        super.init(frame: .zero)
        let iv = NSImageView()
        iv.imageScaling = .scaleProportionallyUpOrDown
        iv.wantsLayer = true
        iv.layer?.shadowOpacity = 0.25
        iv.layer?.shadowRadius = 2
        iv.layer?.shadowOffset = CGSize(width: 0, height: -1)
        let tf = NSTextField(labelWithString: "")
        tf.font = .systemFont(ofSize: 11)
        tf.alignment = .center
        for v in [iv, tf] as [NSView] { v.translatesAutoresizingMaskIntoConstraints = false; addSubview(v) }
        NSLayoutConstraint.activate([
            iv.topAnchor.constraint(equalTo: topAnchor, constant: 2),
            iv.centerXAnchor.constraint(equalTo: centerXAnchor),
            iv.widthAnchor.constraint(equalTo: widthAnchor, multiplier: 0.86),
            iv.bottomAnchor.constraint(equalTo: tf.topAnchor, constant: -2),
            tf.leadingAnchor.constraint(equalTo: leadingAnchor),
            tf.trailingAnchor.constraint(equalTo: trailingAnchor),
            tf.bottomAnchor.constraint(equalTo: bottomAnchor),
        ])
        imageView = iv
        textField = tf
    }

    required init?(coder: NSCoder) { fatalError() }
}

/// Table view that reports Delete presses.
final class KeyTableView: NSTableView {
    var onDelete: (() -> Void)?
    var menuProvider: (() -> NSMenu?)?

    override func menu(for event: NSEvent) -> NSMenu? {
        let row = self.row(at: convert(event.locationInWindow, from: nil))
        guard row >= 0, let m = menuProvider?() else { return nil }
        if !selectedRowIndexes.contains(row) { selectRowIndexes([row], byExtendingSelection: false) }
        return m
    }

    override func keyDown(with event: NSEvent) {
        if let c = event.charactersIgnoringModifiers?.unicodeScalars.first,
           [NSDeleteCharacter, NSBackspaceCharacter, NSDeleteFunctionKey].contains(Int(c.value)) {
            onDelete?(); return
        }
        super.keyDown(with: event)
    }
}

/// Bookmarked pages per file (Preview keeps them in its own view state, not in the PDF).
enum BookmarkStore {
    static func pages(for url: URL) -> Set<Int> {
        Set((Prefs.defaults.dictionary(forKey: Prefs.bookmarks)?[url.path] as? [Int]) ?? [])
    }

    static func toggle(page: Int, for url: URL) {
        var all = Prefs.defaults.dictionary(forKey: Prefs.bookmarks) ?? [:]
        var set = pages(for: url)
        if set.contains(page) { set.remove(page) } else { set.insert(page) }
        all[url.path] = Array(set)
        Prefs.defaults.set(all, forKey: Prefs.bookmarks)
    }
}

extension Array {
    subscript(safe i: Int) -> Element? { indices.contains(i) ? self[i] : nil }
}

struct SidebarRow {
    static let bodyFont = NSFont.systemFont(ofSize: 11)
    static let bodyAttrs: [NSAttributedString.Key: Any] = [.font: bodyFont]
    var title = ""
    var right = ""
    var body = NSAttributedString()
    var note = ""
    var color: NSColor?
    var page: Int
    var payload: Any?
}

/// Row for Highlights and Notes / Bookmarks / Search Results: title and right-aligned page, colour bar, content, note.
final class SidebarListCell: NSTableCellView {
    private let right = NSTextField(labelWithString: "")
    private let bar = NSView()
    private let body = NSTextField(wrappingLabelWithString: "")
    private let note = NSTextField(wrappingLabelWithString: "")

    init() {
        super.init(frame: .zero)
        let t = NSTextField(labelWithString: "")
        t.font = .systemFont(ofSize: 11, weight: .semibold)
        t.lineBreakMode = .byTruncatingTail
        right.font = .systemFont(ofSize: 10)
        right.textColor = .secondaryLabelColor
        right.setContentHuggingPriority(.required, for: .horizontal)
        right.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        t.setContentCompressionResistancePriority(.required, for: .horizontal)
        for l in [body, note] {
            l.maximumNumberOfLines = 3
            l.lineBreakMode = .byTruncatingTail
            l.font = SidebarRow.bodyFont
            l.isSelectable = false
        }
        note.textColor = .secondaryLabelColor
        bar.wantsLayer = true
        bar.layer?.cornerRadius = 1.5
        for v in [t, right, bar, body, note] as [NSView] { v.translatesAutoresizingMaskIntoConstraints = false; addSubview(v) }
        NSLayoutConstraint.activate([
            t.topAnchor.constraint(equalTo: topAnchor, constant: 5),
            t.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 4),
            right.leadingAnchor.constraint(greaterThanOrEqualTo: t.trailingAnchor, constant: 4),
            right.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -4),
            right.firstBaselineAnchor.constraint(equalTo: t.firstBaselineAnchor),
            bar.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 4),
            bar.widthAnchor.constraint(equalToConstant: 3),
            bar.topAnchor.constraint(equalTo: body.topAnchor),
            bar.bottomAnchor.constraint(equalTo: body.bottomAnchor),
            body.topAnchor.constraint(equalTo: t.bottomAnchor, constant: 2),
            body.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 4),
            body.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -4),
            note.topAnchor.constraint(equalTo: body.bottomAnchor, constant: 1),
            note.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 4),
            note.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -4),
        ])
        textField = t
    }

    required init?(coder: NSCoder) { fatalError() }

    private var bodyLeading: NSLayoutConstraint?

    func configure(_ r: SidebarRow, lines: Int) {
        textField?.stringValue = r.title
        right.stringValue = r.right
        body.attributedStringValue = r.body
        body.maximumNumberOfLines = lines
        note.maximumNumberOfLines = lines
        note.stringValue = r.note
        bar.isHidden = r.color == nil
        bar.layer?.backgroundColor = r.color?.cgColor
        body.isHidden = r.body.length == 0
        note.isHidden = r.note.isEmpty
        // Indent the text past the colour bar.
        constraints.filter { ($0.firstItem === body || $0.firstItem === note) && $0.firstAttribute == .leading }
            .forEach { $0.constant = r.color == nil ? 4 : 11 }
    }
}
