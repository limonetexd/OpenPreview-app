import AppKit
import PDFKit
import PreviewCore
import UniformTypeIdentifiers

/// PDF document (Preview's PVPDFPageContainer).
@objc(OPPDFDocument)
final class PDFContainer: NSDocument {
    private(set) var pdf = PDFDocument()
    /// Owner/user passwords and permissions applied on the next save (Edit Permissions…).
    var writeOptions: [PDFDocumentWriteOption: Any] = [:]
    /// Password the file was unlocked with, reused when saving so it stays encrypted.
    private var unlockPassword: String?

    override class var autosavesInPlace: Bool { true }

    convenience init(pdf: PDFDocument, displayName: String? = nil) {
        self.init()
        self.pdf = pdf
        fileType = UTType.pdf.identifier
        if let displayName { self.displayName = displayName }
    }

    override func makeWindowControllers() {
        addWindowController(DocumentWindowController(document: self))
    }

    override func read(from data: Data, ofType typeName: String) throws {
        guard let doc = PDFDocument(data: data) else {
            throw PreviewError.unreadable("The file isn't a PDF document, or it might be damaged.")
        }
        PDFTools.adoptRedactions(in: doc)
        pdf = doc
    }

    func unlock(with password: String) -> Bool {
        guard pdf.unlock(withPassword: password) else { return false }
        unlockPassword = password
        if pdf.isEncrypted, writeOptions.isEmpty {
            // Keep the file protected the way it was when saved again.
            writeOptions[.userPasswordOption] = password
            writeOptions[.ownerPasswordOption] = password
        }
        NotificationCenter.default.post(name: .documentContentChanged, object: self)
        return true
    }

    override func write(to url: URL, ofType typeName: String) throws {
        if pdf.isLocked { throw PreviewError.unwritable("Enter the document's password before saving it.") }
        // Redaction happens inside PDFKit's writer for every /Redact annotation (see PDFTools.makeRedaction).
        PDFTools.adoptRedactions(in: pdf)
        var opts = writeOptions
        if opts[.ownerPasswordOption] == nil, opts[.userPasswordOption] == nil { opts = [:] }
        if opts.isEmpty {
            guard let data = pdf.dataRepresentation() else { throw PreviewError.unwritable("The PDF couldn't be saved.") }
            try data.write(to: url, options: .atomic)
        } else if !pdf.write(to: url, withOptions: opts) {
            throw PreviewError.unwritable("The PDF couldn't be saved.")
        }
    }

    var hasPendingRedactions: Bool {
        (0..<pdf.pageCount).contains { pdf.page(at: $0)?.annotations.contains(where: PDFTools.isRedaction) ?? false }
    }

    /// Preview keeps redaction marks reversible until the document closes, then deletes the content for good:
    /// the final save goes through PDFKit's writer, which strips everything under /Redact annotations.
    override func close() {
        if hasPendingRedactions, let url = fileURL, let type = fileType {
            do { try writeSafely(to: url, ofType: type, for: .saveOperation) } catch { NSLog("OpenPreview: final redaction save failed: %@", "\(error)") }
        }
        super.close()
    }

    override func writableTypes(for saveOperation: NSDocument.SaveOperationType) -> [String] { [UTType.pdf.identifier] }

    func exportCopy(to url: URL, options: [PDFDocumentWriteOption: Any]) throws {
        let data = pdf.dataRepresentation() ?? Data()
        guard let copy = PDFDocument(data: data) else { throw PreviewError.unwritable("The PDF couldn't be exported.") }
        if let pw = unlockPassword { copy.unlock(withPassword: pw) }
        PDFTools.adoptRedactions(in: copy)
        if options.isEmpty {
            guard let d = copy.dataRepresentation() else { throw PreviewError.unwritable("The PDF couldn't be exported.") }
            try d.write(to: url, options: .atomic)
        } else if !copy.write(to: url, withOptions: options) {
            throw PreviewError.unwritable("The PDF couldn't be exported.")
        }
    }

    // MARK: Undoable mutations

    private func posted() { NotificationCenter.default.post(name: .documentContentChanged, object: self) }

    func add(_ annotation: PDFAnnotation, to page: PDFPage, name: String) {
        // PDFKit fills userName with the account's full name by default; only keep a name when the user opted in
        // (Settings > PDF > "Add name to annotations", like Preview's PVGeneralUseUserName).
        annotation.userName = Prefs.annotationAuthor
        if annotation.modificationDate == nil { annotation.modificationDate = Date() }
        page.addAnnotation(annotation)
        undoManager?.registerUndo(withTarget: self) { $0.remove(annotation, name: name) }
        undoManager?.setActionName(name)
        posted()
    }

    func remove(_ annotation: PDFAnnotation, name: String = "Delete") {
        guard let page = annotation.page else { return }
        if let popup = annotation.popup { page.removeAnnotation(popup) }
        page.removeAnnotation(annotation)
        undoManager?.registerUndo(withTarget: self) { $0.add(annotation, to: page, name: name) }
        undoManager?.setActionName(name)
        posted()
    }

    func setBounds(_ rect: CGRect, of annotation: PDFAnnotation, name: String = "Move") {
        let old = annotation.bounds
        guard old != rect else { return }
        annotation.bounds = rect
        undoManager?.registerUndo(withTarget: self) { $0.setBounds(old, of: annotation, name: name) }
        undoManager?.setActionName(name)
        posted()
    }

    /// Generic undoable property change on an annotation.
    func change<T>(_ annotation: PDFAnnotation, _ keyPath: ReferenceWritableKeyPath<PDFAnnotation, T>, to value: T, name: String) {
        let old = annotation[keyPath: keyPath]
        annotation[keyPath: keyPath] = value
        undoManager?.registerUndo(withTarget: self) { $0.change(annotation, keyPath, to: old, name: name) }
        undoManager?.setActionName(name)
        posted()
    }

    func insert(_ page: PDFPage, at index: Int, name: String = "Insert Page") {
        pdf.insert(page, at: min(index, pdf.pageCount))
        undoManager?.registerUndo(withTarget: self) { doc in
            if let i = doc.pdf.index(for: page) as Int?, i < doc.pdf.pageCount { doc.removePage(at: i, name: name) }
        }
        undoManager?.setActionName(name)
        posted()
    }

    func removePage(at index: Int, name: String = "Delete Page") {
        guard pdf.pageCount > 1, let page = pdf.page(at: index) else { return }
        pdf.removePage(at: index)
        undoManager?.registerUndo(withTarget: self) { $0.insert(page, at: index, name: name) }
        undoManager?.setActionName(name)
        posted()
    }

    func movePage(from: Int, to: Int) {
        guard let page = pdf.page(at: from), from != to else { return }
        pdf.removePage(at: from)
        let dest = min(to > from ? to - 1 : to, pdf.pageCount)
        pdf.insert(page, at: dest)
        undoManager?.registerUndo(withTarget: self) { doc in
            let now = doc.pdf.index(for: page)
            doc.movePage(from: now, to: from > now ? from + 1 : from)
        }
        undoManager?.setActionName("Move Page")
        posted()
    }

    func rotate(pages: [PDFPage], by degrees: Int) {
        for p in pages { p.rotation = ((p.rotation + degrees) % 360 + 360) % 360 }
        undoManager?.registerUndo(withTarget: self) { $0.rotate(pages: pages, by: -degrees) }
        undoManager?.setActionName(degrees < 0 ? "Rotate Left" : "Rotate Right")
        posted()
    }

    /// Inserts every page of a PDF or image file after `index`.
    func insertPages(fromFile url: URL, at index: Int) throws {
        var pages: [PDFPage] = []
        if let doc = PDFDocument(url: url), doc.pageCount > 0 {
            pages = (0..<doc.pageCount).compactMap { doc.page(at: $0) }
        } else {
            let data = try Data(contentsOf: url)
            let decoded = try ImageCodec.decode(data)
            guard let pdfData = PDFTools.pdfData(from: decoded.frames.map { ($0.image, ImageCodec.dpi(of: $0.properties)) }),
                  let doc = PDFDocument(data: pdfData) else { throw PreviewError.unreadable("The file can't be inserted.") }
            pages = (0..<doc.pageCount).compactMap { doc.page(at: $0) }
        }
        undoManager?.beginUndoGrouping()
        for (k, p) in pages.enumerated() { insert(p, at: index + k, name: "Insert Page from File") }
        undoManager?.endUndoGrouping()
    }
}
