import AppKit
import PreviewCore
import UniformTypeIdentifiers

extension Notification.Name {
    static let documentContentChanged = Notification.Name("OPDocumentContentChanged")
}

/// Image file document (Preview's PVImageContainer). Holds every frame of the file.
@objc(OPImageDocument)
final class ImageDocument: NSDocument {
    private(set) var frames: [ImageFrame] = []
    var currentIndex = 0 { didSet { changed() } }
    private var containerProperties: [String: Any] = [:]

    override class var autosavesInPlace: Bool { true }
    override class var readableTypes: [String] { ["public.image"] }

    var currentFrame: ImageFrame? { frames.indices.contains(currentIndex) ? frames[currentIndex] : nil }

    convenience init(image: CGImage, properties: [String: Any] = [:], displayName: String? = nil) {
        self.init()
        frames = [ImageFrame(base: image, properties: properties)]
        fileType = UTType.png.identifier
        if let displayName { self.displayName = displayName }
    }

    override func makeWindowControllers() {
        addWindowController(DocumentWindowController(document: self))
    }

    // MARK: Reading and writing

    override func read(from data: Data, ofType typeName: String) throws {
        let decoded = try ImageCodec.decode(data)
        frames = decoded.frames.map(ImageFrame.init(decoded:))
        containerProperties = decoded.container
        let fileOrientation = (CGImageSourceCreateWithData(data as CFData, nil)
            .flatMap { CGImageSourceCopyPropertiesAtIndex($0, 0, nil) as? [String: Any] }?[kCGImagePropertyOrientation as String] as? Int) ?? 1
        source = Source(data: data, type: typeName, bases: frames.map(\.base), fileOrientation: fileOrientation,
                        properties: frames.map { NSDictionary(dictionary: $0.properties) })
        currentIndex = 0
    }

    /// The file as read, used to save without recompressing when the pixels are unchanged.
    private struct Source {
        let data: Data
        let type: String
        let bases: [CGImage]
        let fileOrientation: Int
        let properties: [NSDictionary]
    }
    private var source: Source?

    /// Original bytes, or a lossless rewrite (metadata/EXIF orientation only), when no pixel was changed apart from
    /// a whole-image rotate/flip; nil when the image must be re-encoded.
    private func unchangedPixelsData(ofType typeName: String) throws -> Data? {
        guard let s = source, typeName == s.type, frames.count == s.bases.count, frames.allSatisfy({ !$0.hasEdits }) else { return nil }
        let gps = kCGImagePropertyGPSDictionary as String
        let geometryKeys = [kCGImagePropertyPixelWidth, kCGImagePropertyPixelHeight, kCGImagePropertyOrientation].map { $0 as String }
        func normalized(_ d: NSDictionary) -> NSDictionary {
            let m = d.mutableCopy() as! NSMutableDictionary
            m.removeObjects(forKeys: geometryKeys + [gps])
            return m
        }
        var gpsRemoved = false
        for (f, p) in zip(frames, s.properties) {
            guard normalized(NSDictionary(dictionary: f.properties)).isEqual(normalized(p)) else { return nil }
            let had = p[gps] != nil, has = f.properties[gps] != nil
            if had && !has { gpsRemoved = true } else if had != has { return nil }
        }
        let turns = zip(s.bases, frames).map { ImageCodec.orientation(from: $0, to: $1.base) }
        if turns.allSatisfy({ $0 == 1 }) {
            return gpsRemoved ? try ImageCodec.copyLosslessly(s.data, removingGPS: true) : s.data
        }
        // Rotation/flip only: rewrite the EXIF orientation tag (single-frame JPEG/HEIC/HEIF, like Preview).
        let tagged: [UTType] = [.jpeg, .heic, .heif]
        guard frames.count == 1, let turn = turns[0], let type = UTType(typeName), tagged.contains(where: type.conforms(to:)) else { return nil }
        return try ImageCodec.copyLosslessly(s.data, removingGPS: gpsRemoved,
                                             orientation: ImageCodec.composeOrientation(s.fileOrientation, then: turn))
    }

    override func data(ofType typeName: String) throws -> Data {
        guard let type = UTType(typeName) else { throw PreviewError.unwritable("Unknown file type.") }
        if type.conforms(to: .pdf) {
            guard let d = PDFTools.pdfData(from: frames.map { ($0.rendered(), $0.dpi) }) else {
                throw PreviewError.unwritable("The PDF couldn't be created.")
            }
            return d
        }
        if let same = try unchangedPixelsData(ofType: typeName) { return same }
        let quality = (frames.first?.properties[kCGImageDestinationLossyCompressionQuality as String] as? Double) ?? 0.85
        return try ImageCodec.encode(frames.map { $0.decodedForExport() }, as: type, quality: quality,
                                     container: containerProperties)
    }

    /// Preview (PVImageContainer writableTypesForSaveOperation:): every writable type, plus the best type when the
    /// file's own format can't be written. Save keeps the current type if it is writable.
    override func writableTypes(for saveOperation: NSDocument.SaveOperationType) -> [String] {
        let all = ImageCodec.exportFormats.map(\.identifier)
        if saveOperation == .saveOperation || saveOperation == .autosaveInPlaceOperation {
            return all.contains(fileType ?? "") ? [fileType!] : [bestTypeForWriting]
        }
        let best = bestTypeForWriting
        return [best] + all.filter { $0 != best }
    }

    /// The document's own type if writable, else PNG when the image has transparency (PVImageContainer
    /// currentFormatCanWriteAlpha), else JPEG.
    var bestTypeForWriting: String {
        let all = ImageCodec.exportFormats.map(\.identifier)
        if let t = fileType, all.contains(t) { return t }
        let alpha = frames.contains { ImageOps.hasAlpha($0.rendered()) }
        return alpha ? UTType.png.identifier : UTType.jpeg.identifier
    }

    override func fileNameExtension(forType typeName: String, saveOperation: NSDocument.SaveOperationType) -> String? {
        UTType(typeName)?.preferredFilenameExtension ?? super.fileNameExtension(forType: typeName, saveOperation: saveOperation)
    }

    /// Writes to a new file in another format (File > Export).
    func export(to url: URL, type: UTType, quality: Double?) throws {
        let data: Data
        if type.conforms(to: .pdf) {
            guard let d = PDFTools.pdfData(from: frames.map { ($0.rendered(), $0.dpi) }) else {
                throw PreviewError.unwritable("The PDF couldn't be created.")
            }
            data = d
        } else {
            data = try ImageCodec.encode(frames.map { $0.decodedForExport() }, as: type, quality: quality,
                                         container: containerProperties)
        }
        try data.write(to: url, options: .atomic)
    }

    // MARK: Editing with undo

    /// Applies `change` to one frame (default: current), registering an undoable snapshot.
    @discardableResult
    func edit(_ name: String, frame index: Int? = nil, _ change: (inout ImageFrame) throws -> Bool) rethrows -> Bool {
        let i = index ?? currentIndex
        guard frames.indices.contains(i) else { return false }
        var f = frames[i]
        guard try change(&f) else { return false }
        replaceFrame(at: i, with: f, actionName: name)
        return true
    }

    /// Applies an edit to every frame (Rotate on a multi-page TIFF rotates the selected page in Preview;
    /// here callers choose the index set).
    func edit(_ name: String, frames indexes: IndexSet, _ change: (inout ImageFrame) -> Bool) {
        let before = frames
        var any = false
        for i in indexes where frames.indices.contains(i) {
            var f = frames[i]
            if change(&f) { frames[i] = f; any = true }
        }
        guard any else { return }
        registerUndo(restoring: before, name: name)
        changed()
    }

    private func replaceFrame(at i: Int, with f: ImageFrame, actionName: String) {
        let before = frames
        frames[i] = f
        registerUndo(restoring: before, name: actionName)
        changed()
    }

    private func registerUndo(restoring snapshot: [ImageFrame], name: String) {
        guard let um = undoManager else { return }
        um.registerUndo(withTarget: self) { doc in
            let redo = doc.frames
            doc.frames = snapshot
            doc.currentIndex = min(doc.currentIndex, snapshot.count - 1)
            doc.registerUndo(restoring: redo, name: name)
            doc.changed()
        }
        um.setActionName(name)
    }

    /// Live update without undo (slider drags); `commit` registers one undo step afterwards.
    func setAdjustmentsLive(_ a: ColorAdjustments) {
        guard frames.indices.contains(currentIndex) else { return }
        frames[currentIndex].adjustments = a
        changed()
    }

    func commitAdjustments(from original: ColorAdjustments, name: String) {
        guard frames.indices.contains(currentIndex), frames[currentIndex].adjustments != original else { return }
        var snapshot = frames
        snapshot[currentIndex].adjustments = original
        registerUndo(restoring: snapshot, name: name)
        updateChangeCount(.changeDone)
    }

    func moveFrame(from: Int, to: Int) {
        guard frames.indices.contains(from) else { return }
        let before = frames
        let f = frames.remove(at: from)
        frames.insert(f, at: min(to, frames.count))
        registerUndo(restoring: before, name: "Move")
        changed()
    }

    func deleteFrames(_ set: IndexSet) {
        guard set.count < frames.count else { return }
        let before = frames
        for i in set.reversed() { frames.remove(at: i) }
        currentIndex = min(currentIndex, frames.count - 1)
        registerUndo(restoring: before, name: "Delete")
        changed()
    }

    private func changed() {
        NotificationCenter.default.post(name: .documentContentChanged, object: self)
    }
}
