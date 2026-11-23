import AppKit
import UniformTypeIdentifiers

/// Preview's PVDocumentController: files opened together share one window unless the
/// "Open each file in its own window" preference (PVImageOpensNewWindowPerDocument) is on.
final class PreviewDocumentController: NSDocumentController {

    override func openDocument(_ sender: Any?) {
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = true
        panel.canChooseDirectories = false
        let types = (Bundle.main.infoDictionary?["CFBundleDocumentTypes"] as? [[String: Any]] ?? [])
            .flatMap { $0["LSItemContentTypes"] as? [String] ?? [] }.compactMap { UTType($0) }
        if !types.isEmpty { panel.allowedContentTypes = types }
        guard panel.runModal() == .OK else { return }
        openGroup(panel.urls)
    }

    /// Opens `urls`; two or more go into one window (PVDocumentOpeningContext.opensInANewWindow with containersOpened).
    func openGroup(_ urls: [URL], completion: (() -> Void)? = nil) {
        if urls.count < 2 || Prefs.defaults.bool(forKey: Prefs.opensNewWindowPerDocument) {
            var pending = urls.count
            if pending == 0 { completion?(); return }
            for u in urls {
                openDocument(withContentsOf: u, display: true) { [weak self] _, _, err in
                    if let err { self?.presentError(err) }
                    pending -= 1
                    if pending == 0 { completion?() }
                }
            }
            return
        }
        var opened = [NSDocument?](repeating: nil, count: urls.count)
        var pending = urls.count
        for (i, u) in urls.enumerated() {
            openDocument(withContentsOf: u, display: false) { [weak self] doc, _, err in
                if let err { self?.presentError(err) }
                opened[i] = doc
                pending -= 1
                if pending == 0 {
                    self?.showGroup(opened.compactMap { $0 })
                    completion?()
                }
            }
        }
    }

    private func showGroup(_ found: [NSDocument]) {
        var docs: [NSDocument] = []
        for d in found where !docs.contains(where: { $0 === d }) { docs.append(d) }
        guard !docs.isEmpty else { return }
        // Documents that already have a window move into the group.
        for d in docs {
            for wc in d.windowControllers.compactMap({ $0 as? DocumentWindowController }) { wc.removeMember(d) }
        }
        if docs.count == 1 {
            let d = docs[0]
            if d.windowControllers.isEmpty { d.makeWindowControllers() }
            d.showWindows()
            return
        }
        let wc = DocumentWindowController(documents: docs)
        // Adding a controller to a later document detaches it from the previous one, so the first (current) goes last.
        for d in docs.reversed() { d.addWindowController(wc) }
        wc.document = docs[0]
        wc.showWindow(nil)
    }
}
