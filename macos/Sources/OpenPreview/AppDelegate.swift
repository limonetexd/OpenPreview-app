import AppKit
import PDFKit
import PreviewCore
import UniformTypeIdentifiers

/// Application delegate (Preview's PVApplication / PVApplicationDelegate roles).
final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuItemValidation {
    private var snapshot: SnapshotRun?

    func applicationWillFinishLaunching(_ notification: Notification) {
        Prefs.register()
        NSApp.mainMenu = MainMenu.build()
        snapshot = SnapshotRun(arguments: CommandLine.arguments)
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        if let snapshot { snapshot.start(); return }
        // Preview shows the Open panel when launched without documents.
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.4) {
            if NSDocumentController.shared.documents.isEmpty { NSDocumentController.shared.openDocument(nil) }
        }
    }

    /// Clicking the Dock icon with no window open shows the Open panel (Preview behaviour).
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        if !flag, snapshot == nil { NSDocumentController.shared.openDocument(nil); return false }
        return true
    }

    /// Finder / Dock multi-open: files opened together share one window.
    func application(_ application: NSApplication, open urls: [URL]) {
        // Snapshot mode opens its own arguments (AppKit also offers them here as if they were files).
        guard snapshot == nil else { return }
        (NSDocumentController.shared as? PreviewDocumentController)?.openGroup(urls)
    }

    func applicationShouldOpenUntitledFile(_ sender: NSApplication) -> Bool { false }
    func applicationSupportsSecureRestorableState(_ app: NSApplication) -> Bool { true }

    // MARK: Menu actions

    @objc func showPreferences(_ sender: Any?) { PreferencesController.shared.showWindow(nil) }
    @objc func showInspector(_ sender: Any?) { InspectorController.shared.toggle() }
    @objc func showAdjustColor(_ sender: Any?) { AdjustColorController.shared.show() }
    @objc func createSignature(_ sender: Any?) { SignaturePanel.run(on: nil) { _ in } }
    @objc func manageSignatures(_ sender: Any?) { SignaturePanel.manage(on: nil) }

    @objc func showHelp(_ sender: Any?) {
        NSWorkspace.shared.open(URL(string: "https://support.apple.com/guide/preview/welcome/mac")!)
    }

    /// File > New from Clipboard (Preview's newFromThisPasteboard:).
    @objc func newFromClipboard(_ sender: Any?) {
        let pb = NSPasteboard.general
        if let data = pb.data(forType: .pdf), let pdf = PDFDocument(data: data) {
            open(PDFContainer(pdf: pdf))
            return
        }
        if let img = NSImage(pasteboard: pb), let cg = img.cgImage(forProposedRect: nil, context: nil, hints: nil) {
            open(ImageDocument(image: cg))
            return
        }
        NSSound.beep()
    }

    private func open(_ doc: NSDocument) {
        NSDocumentController.shared.addDocument(doc)
        doc.makeWindowControllers()
        doc.showWindows()
    }

    // MARK: Take Screenshot (observed: screencapture with -d -tpng into a temp file, then opened)

    @objc func takeScreenshotFromSelection(_ sender: Any?) { screenshot(["-i", "-s"]) }
    @objc func takeScreenshotFromWindow(_ sender: Any?) { screenshot(["-i", "-W"]) }
    @objc func takeScreenshotFromScreen(_ sender: Any?) { screenshot([]) }

    private func screenshot(_ mode: [String]) {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("Screenshot-\(UUID().uuidString).png")
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
        p.arguments = ["-d", "-tpng"] + mode + [url.path]
        p.terminationHandler = { _ in
            DispatchQueue.main.async {
                defer { try? FileManager.default.removeItem(at: url) }
                guard let data = try? Data(contentsOf: url), let decoded = try? ImageCodec.decode(data) else { return }
                let df = DateFormatter(); df.dateFormat = "yyyy-MM-dd 'at' HH.mm.ss"
                let doc = ImageDocument(image: decoded.frames[0].image, properties: decoded.frames[0].properties,
                                        displayName: "Screenshot \(df.string(from: Date()))")
                self.open(doc)
                NSApp.activate(ignoringOtherApps: true)
            }
        }
        do { try p.run() } catch { NSApp.presentError(error) }
    }

    func validateMenuItem(_ item: NSMenuItem) -> Bool {
        if item.action == #selector(newFromClipboard(_:)) {
            let pb = NSPasteboard.general
            return pb.canReadItem(withDataConformingToTypes: [UTType.pdf.identifier, UTType.image.identifier])
        }
        return true
    }
}

/// `--snapshot <out-dir> <file>... [--do action]...`: opens files, applies actions, writes each window as PNG, quits.
/// Used to verify the UI headlessly (no screen-recording permission needed for our own windows).
final class SnapshotRun {
    let outDir: URL
    let files: [URL]
    let actions: [String]
    /// `--group`: open all file arguments together through openGroup (one window).
    var group = false

    init?(arguments: [String]) {
        guard let i = arguments.firstIndex(of: "--snapshot"), arguments.count > i + 2 else { return nil }
        // Test runs must not reopen (and autosave into) documents from earlier runs' window state.
        UserDefaults.standard.set(true, forKey: "ApplePersistenceIgnoreState")
        if let lib = FileManager.default.urls(for: .libraryDirectory, in: .userDomainMask).first, let id = Bundle.main.bundleIdentifier {
            try? FileManager.default.removeItem(at: lib.appendingPathComponent("Saved Application State/\(id).savedState"))
        }
        outDir = URL(fileURLWithPath: arguments[i + 1])
        var files: [URL] = [], actions: [String] = []
        var k = i + 2
        while k < arguments.count {
            if arguments[k] == "--do", k + 1 < arguments.count { actions.append(arguments[k + 1]); k += 2; continue }
            if arguments[k] == "--group" { group = true; k += 1; continue }
            files.append(URL(fileURLWithPath: arguments[k])); k += 1
        }
        self.files = files
        self.actions = actions
    }

    func start() {
        try? FileManager.default.createDirectory(at: outDir, withIntermediateDirectories: true)
        if group, let dc = NSDocumentController.shared as? PreviewDocumentController {
            dc.openGroup(files) { DispatchQueue.main.asyncAfter(deadline: .now() + 1.0) { self.runActions() } }
            return
        }
        var pending = files.count
        for f in files {
            NSDocumentController.shared.openDocument(withContentsOf: f, display: true) { _, _, err in
                if let err { print("open failed:", f.path, err.localizedDescription) }
                pending -= 1
                if pending == 0 { DispatchQueue.main.asyncAfter(deadline: .now() + 1.0) { self.runActions() } }
            }
        }
    }

    private func runActions() {
        NSApp.windows.forEach { $0.isRestorable = false }
        for a in actions {
            if a.hasPrefix("search:"), let pc = DocumentWindowController.frontmost?.content as? PDFContentController {
                pc.search(String(a.dropFirst(7)))
                print("search", a.dropFirst(7), "results:", pc.searchResults.count)
                continue
            }
            if a.hasPrefix("sidebarRow:"), let wc = DocumentWindowController.frontmost, let n = Int(a.dropFirst(11)) {
                wc.sidebar.debugSelectRow(n)
                RunLoop.main.run(until: Date().addingTimeInterval(0.4))
                print("sidebarRow", n, "-> current:", wc.currentIndex, "page:", wc.content.currentPage)
                continue
            }
            if a.hasPrefix("drag:") || a.hasPrefix("click:") || a.hasPrefix("key:") {
                simulate(a)
                RunLoop.main.run(until: Date().addingTimeInterval(0.4))
                continue
            }
            let parts = a.split(separator: ":", maxSplits: 1).map(String.init)
            let sel = NSSelectorFromString(parts[0] + ":")
            let sender = NSMenuItem()
            if parts.count > 1, let tag = Int(parts[1]) { sender.tag = tag }
            NSApp.activate(ignoringOtherApps: true)
            DocumentWindowController.frontmost?.window?.makeKeyAndOrderFront(nil)
            var ok = NSApp.sendAction(sel, to: nil, from: sender)
            if !ok, let w = DocumentWindowController.frontmost?.window {
                // Inactive app: walk the document window's chain directly.
                ok = w.firstResponder?.tryToPerform(sel, with: sender) ?? false
                if !ok, let t = w.windowController?.supplementalTarget(forAction: sel, sender: sender) as? NSObject, t.responds(to: sel) {
                    t.perform(sel, with: sender); ok = true
                }
                if !ok, let wc = w.windowController, wc.responds(to: sel) { wc.perform(sel, with: sender); ok = true }
            }
            print("action", a, ok ? "ok" : "not handled", "tool:", DocumentWindowController.frontmost.map { "\($0.toolState.tool)" } ?? "-")
            RunLoop.main.run(until: Date().addingTimeInterval(0.4))
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.0) { self.capture() }
    }

    private func capture() {
        for (i, w) in NSApp.windows.enumerated() where w.isVisible && w.frame.width > 50 {
            let name = "\(i)-\(type(of: w))-\(w.title.replacingOccurrences(of: "/", with: "_")).png"
            guard let png = windowPNG(w) else { continue }
            try? png.write(to: outDir.appendingPathComponent(name))
            if let wc = w.windowController as? DocumentWindowController {
                print("  sidebar:", wc.sidebar.debugSummary)
                print("  members:", wc.members.map { "\(($0.displayName as String?) ?? "?")\($0.isDocumentEdited ? "*" : "") undo=\($0.undoManager?.canUndo ?? false) wcs=\($0.windowControllers.count)" },
                      "current:", wc.currentIndex, "document:", ((wc.document as? NSDocument)?.displayName as String?) ?? "nil", "title:", w.title)
                if let img = wc.imageDocument?.currentFrame {
                    print("  image:", img.pixelSize, "markup:", img.markup.map { "\($0.kind.rawValue)@\(Int($0.frame.minX)),\(Int($0.frame.minY)) \(Int($0.frame.width))x\(Int($0.frame.height)) '\($0.text)'" })
                    if let c = (wc.content as? ImageContentController)?.canvas { print("  canvas frame:", c.frame, "bounds:", c.bounds, "mag:", (wc.content as! ImageContentController).scrollView.magnification, "clip:", c.superview!.bounds); print("  selection:", c.selection.map { "\($0.bounds)" } ?? "none", "selectedShape:", c.selectedShape != nil) }
                }
                if let pdf = wc.pdfDocument?.pdf {
                    for i in 0..<pdf.pageCount {
                        let ann = pdf.page(at: i)?.annotations.map { "\($0.type ?? "?")@\(Int($0.bounds.minX)),\(Int($0.bounds.minY)) \(Int($0.bounds.width))x\(Int($0.bounds.height))" } ?? []
                        if !ann.isEmpty { print("  page", i + 1, ann) }
                    }
                }
                if let pdf = wc.pdfDocument?.pdf, let page = pdf.page(at: wc.content.currentPage),
                   let img = PDFTools.render(page, scale: 1) {
                    try? NSBitmapImageRep(cgImage: img).representation(using: .png, properties: [:])?
                        .write(to: outDir.appendingPathComponent(name.replacingOccurrences(of: ".png", with: "-page.png")))
                }
            }
            print("captured", name, "frame:", w.frame, "subtitle:", w.subtitle)
        }
        for d in NSDocumentController.shared.documents { d.updateChangeCount(.changeCleared) }
        exit(0)
    }

    /// Window server capture of our own window (includes PDFKit's tiled layers); falls back to cacheDisplay.
    /// `drag:x1,y1,x2,y2[,shift]`, `click:x,y[,count]` in image pixels or PDF page points of the current page;
    /// `key:<char>` sends a key press. Events go through the real view code, including its drag loops.
    private func simulate(_ a: String) {
        guard let wc = DocumentWindowController.frontmost, let win = wc.window else { return }
        // Drop stray mouse events left by a previous gesture so each one starts clean.
        while NSApp.nextEvent(matching: [.leftMouseDragged, .leftMouseUp, .leftMouseDown], until: Date(), inMode: .default, dequeue: true) != nil {}
        let parts = a.split(separator: ":", maxSplits: 1)
        let nums = parts[1].split(separator: ",").compactMap { Double($0) }
        let target: NSView
        var toWindow: (CGPoint) -> CGPoint
        if let ic = wc.content as? ImageContentController {
            target = ic.canvas
            toWindow = { ic.canvas.convert($0, to: nil) }
        } else if let pc = wc.content as? PDFContentController, let page = pc.pdfView.currentPage {
            target = pc.pdfView
            toWindow = { pc.pdfView.convert(pc.pdfView.convert($0, from: page), to: nil) }
        } else { return }
        func ev(_ type: NSEvent.EventType, _ p: CGPoint, clicks: Int = 1, flags: NSEvent.ModifierFlags = []) -> NSEvent {
            NSEvent.mouseEvent(with: type, location: p, modifierFlags: flags, timestamp: ProcessInfo.processInfo.systemUptime,
                               windowNumber: win.windowNumber, context: nil, eventNumber: 0, clickCount: clicks, pressure: 1)!
        }
        if parts[0] == "key" {
            let c = String(parts[1])
            let map = ["delete": "\u{7f}", "esc": "\u{1b}"]
            let chars = map[c] ?? c
            let e = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [], timestamp: 0, windowNumber: win.windowNumber,
                                     context: nil, characters: chars, charactersIgnoringModifiers: chars, isARepeat: false, keyCode: 51)!
            win.makeFirstResponder(target)
            target.keyDown(with: e)
            print("key", c)
            return
        }
        if parts[0] == "click", nums.count >= 2 {
            let p = toWindow(CGPoint(x: nums[0], y: nums[1]))
            let clicks = nums.count > 2 ? Int(nums[2]) : 1
            NSApp.postEvent(ev(.leftMouseUp, p, clicks: clicks), atStart: false)
            target.mouseDown(with: ev(.leftMouseDown, p, clicks: clicks))
            print("click", nums)
            return
        }
        guard nums.count >= 4 else { return }
        let flags: NSEvent.ModifierFlags = nums.count > 4 ? .shift : []
        let a0 = CGPoint(x: nums[0], y: nums[1]), b0 = CGPoint(x: nums[2], y: nums[3])
        for i in 1...10 {
            let t = CGFloat(i) / 10
            NSApp.postEvent(ev(.leftMouseDragged, toWindow(CGPoint(x: a0.x + (b0.x - a0.x) * t, y: a0.y + (b0.y - a0.y) * t)), flags: flags), atStart: false)
        }
        NSApp.postEvent(ev(.leftMouseUp, toWindow(b0), flags: flags), atStart: false)
        target.mouseDown(with: ev(.leftMouseDown, toWindow(a0), flags: flags))
        print("drag", nums)
    }

    /// Draws the window frame with cacheDisplay, then composites the content view's layer tree on top so
    /// layer-only content (PDFKit page tiles) appears. The window server's capture is degraded without
    /// screen-recording permission, so it isn't used.
    private func windowPNG(_ w: NSWindow) -> Data? {
        guard let frameView = w.contentView?.superview, let content = w.contentView,
              let rep = frameView.bitmapImageRepForCachingDisplay(in: frameView.bounds) else { return nil }
        frameView.cacheDisplay(in: frameView.bounds, to: rep)
        let hasPDF = (w.windowController as? DocumentWindowController)?.isPDF ?? false
        if hasPDF, let layer = content.layer, let ctx = NSGraphicsContext(bitmapImageRep: rep)?.cgContext {
            let scale = CGFloat(rep.pixelsWide) / frameView.bounds.width
            let origin = content.convert(content.bounds.origin, to: frameView)
            ctx.saveGState()
            ctx.scaleBy(x: scale, y: scale)
            ctx.translateBy(x: origin.x, y: origin.y)
            layer.render(in: ctx)
            ctx.restoreGState()
        }
        return rep.representation(using: .png, properties: [:])
    }
}
