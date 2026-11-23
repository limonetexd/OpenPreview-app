import AppKit
import PDFKit
import PreviewCore
import Quartz
import UniformTypeIdentifiers

// MARK: - Export (Preview uses ImageKit's IKSaveOptions accessory: observed in -[PVMediaContainerBase prepareSavePanel:])

enum ExportController {
    static func runExport(for wc: DocumentWindowController, pdfOnly: Bool) {
        guard let win = wc.window, let doc = wc.document as? NSDocument else { return }
        let panel = NSSavePanel()
        panel.canSelectHiddenExtension = true
        panel.isExtensionHidden = false
        let base = (doc.displayName as NSString?)?.deletingPathExtension ?? "Untitled"
        panel.directoryURL = doc.fileURL?.deletingLastPathComponent()

        var options: IKSaveOptions?
        var encrypt: NSButton?
        var password: NSSecureTextField?
        var reduce: NSButton?
        var quartz: NSPopUpButton?
        var ocr: NSButton?

        if pdfOnly {
            panel.allowedContentTypes = [.pdf]
            panel.nameFieldStringValue = base + ".pdf"
            if wc.isPDF {
                let (view, e, p, r, q, o) = pdfAccessory()
                encrypt = e; password = p; reduce = r; quartz = q; ocr = o
                panel.accessoryView = view
            }
        } else {
            let type: UTType = wc.isPDF ? .pdf : (UTType(doc.fileType ?? "") ?? .png)
            let props = wc.imageDocument?.currentFrame?.properties ?? [:]
            let opts = IKSaveOptions(imageProperties: props, imageUTType: type.identifier)!
            opts.addAccessoryView(to: panel)
            options = opts
            panel.nameFieldStringValue = base + "." + (type.preferredFilenameExtension ?? "png")
            if wc.isPDF {
                // Preview adds encryption controls for PDFs below the format options.
                let (extra, e, p, r, q, o) = pdfAccessory()
                encrypt = e; password = p; reduce = r; quartz = q; ocr = o
                if let ik = panel.accessoryView {
                    let stack = NSStackView(views: [ik, extra])
                    stack.orientation = .vertical
                    panel.accessoryView = stack
                }
            }
        }

        panel.beginSheetModal(for: win) { r in
            guard r == .OK, let url = panel.url else { return }
            do {
                let chosen = options.flatMap { UTType($0.imageUTType ?? "") } ?? .pdf
                if let pdfDoc = wc.pdfDocument {
                    if chosen.conforms(to: .pdf) {
                        var o: [PDFDocumentWriteOption: Any] = [:]
                        if encrypt?.state == .on, let pw = password?.stringValue, !pw.isEmpty {
                            o[.userPasswordOption] = pw; o[.ownerPasswordOption] = pw
                        }
                        if reduce?.state == .on { o[.saveImagesAsJPEGOption] = true; o[.optimizeImagesForScreenOption] = true }
                        // PDFKit reads the option "QuartzFilter" and applies it to the output context.
                        if let f = quartz?.selectedItem?.representedObject { o[PDFDocumentWriteOption(rawValue: "QuartzFilter")] = f }
                        if ocr?.state == .on { o[.saveTextFromOCROption] = true }
                        try pdfDoc.exportCopy(to: url, options: o)
                    } else {
                        try exportPDFPage(pdfDoc, page: wc.content.currentPage, as: chosen, to: url, properties: options?.imageProperties)
                    }
                } else if let img = wc.imageDocument {
                    let q = (options?.imageProperties?[kCGImageDestinationLossyCompressionQuality as String] as? Double)
                    try img.export(to: url, type: pdfOnly ? .pdf : chosen, quality: q)
                }
            } catch {
                doc.presentError(error, modalFor: win, delegate: nil, didPresent: nil, contextInfo: nil)
            }
        }
    }

    private static func pdfAccessory() -> (NSView, NSButton, NSSecureTextField, NSButton, NSPopUpButton, NSButton) {
        let encrypt = NSButton(checkboxWithTitle: "Encrypt", target: nil, action: nil)
        let pw = NSSecureTextField(frame: NSRect(x: 0, y: 0, width: 180, height: 22))
        pw.placeholderString = "Password"
        let reduce = NSButton(checkboxWithTitle: "Reduce File Size", target: nil, action: nil)
        let ocr = NSButton(checkboxWithTitle: "Save text from OCR", target: nil, action: nil)   // PVPDFPageContainer prepareSavePanel: (canSaveWithTextFromOCR)
        let quartz = NSPopUpButton(frame: .zero, pullsDown: false)
        quartz.addItem(withTitle: "None")
        for case let f as QuartzFilter in QuartzFilterManager.filters(inDomains: nil) ?? [] {
            quartz.addItem(withTitle: f.localizedName() ?? "Filter")
            quartz.lastItem?.representedObject = f
        }
        let qrow = NSStackView(views: [NSTextField(labelWithString: "Quartz Filter:"), quartz])
        let row = NSStackView(views: [encrypt, pw])
        let v = NSStackView(views: [qrow, row, reduce, ocr])
        v.orientation = .vertical
        v.alignment = .leading
        v.edgeInsets = NSEdgeInsets(top: 8, left: 20, bottom: 8, right: 20)
        return (v, encrypt, pw, reduce, quartz, ocr)
    }

    /// Exporting a PDF as an image writes the current page, rendered at the resolution chosen (default 144 dpi).
    private static func exportPDFPage(_ doc: PDFContainer, page: Int, as type: UTType, to url: URL, properties: [AnyHashable: Any]?) throws {
        guard let p = doc.pdf.page(at: page) else { throw PreviewError.unwritable("No page to export.") }
        let dpi = (properties?[kCGImagePropertyDPIWidth as String] as? CGFloat) ?? 144
        guard let img = PDFTools.render(p, scale: dpi / 72) else { throw PreviewError.unwritable("The page couldn't be rendered.") }
        let q = properties?[kCGImageDestinationLossyCompressionQuality as String] as? Double
        let data = try ImageCodec.encode([DecodedFrame(image: img, properties: ImageCodec.settingDPI(dpi, in: [:]))], as: type, quality: q)
        try data.write(to: url, options: .atomic)
    }
}

// MARK: - Password and permissions

enum PasswordSheet {
    static func ask(on window: NSWindow, message: String, completion: @escaping (String?) -> Void) {
        let a = NSAlert()
        a.messageText = message
        a.informativeText = "Enter the password to open this document."
        let f = NSSecureTextField(frame: NSRect(x: 0, y: 0, width: 220, height: 24))
        a.accessoryView = f
        a.addButton(withTitle: "Open"); a.addButton(withTitle: "Cancel")
        a.window.initialFirstResponder = f
        a.beginSheetModal(for: window) { r in completion(r == .alertFirstButtonReturn ? f.stringValue : nil) }
    }
}

/// File > Edit Permissions… : password to open, owner password and allowed actions.
enum PermissionsSheet {
    static func run(on window: NSWindow, document: PDFContainer) {
        let a = NSAlert()
        a.messageText = "Permissions"
        a.informativeText = "Set passwords and restrict what others can do with this document. Changes apply when you save."
        let requireOpen = NSButton(checkboxWithTitle: "Require password to open document", target: nil, action: nil)
        let openPW = NSSecureTextField(frame: NSRect(x: 0, y: 0, width: 200, height: 22))
        let ownerPW = NSSecureTextField(frame: NSRect(x: 0, y: 0, width: 200, height: 22))
        ownerPW.placeholderString = "Owner password (required)"
        openPW.placeholderString = "Open password"
        let perms: [(String, PDFAccessPermissions)] = [
            ("Printing", .allowsHighQualityPrinting), ("Copying text and graphics", .allowsContentCopying),
            ("Inserting, deleting, and rotating pages", .allowsDocumentAssembly), ("Inserting comments and signatures", .allowsCommenting),
            ("Filling existing form fields", .allowsFormFieldEntry), ("Making other changes", .allowsDocumentChanges),
        ]
        let current = document.pdf.accessPermissions
        let boxes = perms.map { t, p -> NSButton in
            let b = NSButton(checkboxWithTitle: t, target: nil, action: nil)
            b.state = document.pdf.isEncrypted ? ((current.rawValue & p.rawValue) != 0 ? .on : .off) : .on
            return b
        }
        let stack = NSStackView(views: [requireOpen, openPW, NSBox.separatorLine()] + boxes + [ownerPW])
        stack.orientation = NSUserInterfaceLayoutOrientation.vertical
        stack.alignment = NSLayoutConstraint.Attribute.leading
        stack.frame = NSRect(x: 0, y: 0, width: 320, height: 260)
        a.accessoryView = stack
        a.addButton(withTitle: "Apply"); a.addButton(withTitle: "Cancel")
        a.beginSheetModal(for: window) { r in
            guard r == .alertFirstButtonReturn else { return }
            guard !ownerPW.stringValue.isEmpty else { NSSound.beep(); return }
            var allowed: UInt = 0
            for (b, p) in zip(boxes, perms) where b.state == .on { allowed |= p.1.rawValue }
            if allowed & PDFAccessPermissions.allowsHighQualityPrinting.rawValue != 0 { allowed |= PDFAccessPermissions.allowsLowQualityPrinting.rawValue }
            var o: [PDFDocumentWriteOption: Any] = [.ownerPasswordOption: ownerPW.stringValue,
                                                    .accessPermissionsOption: NSNumber(value: allowed)]
            if requireOpen.state == .on, !openPW.stringValue.isEmpty { o[.userPasswordOption] = openPW.stringValue }
            document.writeOptions = o
            document.updateChangeCount(.changeDone)
        }
    }
}

extension NSBox {
    static func separatorLine() -> NSBox { let b = NSBox(); b.boxType = .separator; return b }
}

// MARK: - Adjust Size (Preview's PVImageSizer: presets and units observed in the binary)

final class AdjustSizeSheet: NSObject, NSTextFieldDelegate {
    private static var active: AdjustSizeSheet?
    private let document: ImageDocument
    private let original: CGSize
    private let originalDPI: CGFloat
    private var widthPx: CGFloat
    private var heightPx: CGFloat
    private var dpi: CGFloat

    private let fit = NSPopUpButton()
    private let wField = NSTextField(), hField = NSTextField(), rField = NSTextField()
    private let unit = NSPopUpButton(), rUnit = NSPopUpButton()
    private let proportional = NSButton(checkboxWithTitle: "Scale proportionally", target: nil, action: nil)
    private let resample = NSButton(checkboxWithTitle: "Resample image", target: nil, action: nil)
    private let result = NSTextField(labelWithString: "")
    private let alt = NSButton(title: "", target: nil, action: nil)   // alternateSizeString: click cycles the unit
    private var altUnit = 0

    static let presets: [CGSize] = [CGSize(width: 320, height: 240), CGSize(width: 640, height: 480), CGSize(width: 800, height: 600),
                                    CGSize(width: 1024, height: 768), CGSize(width: 1280, height: 1024), CGSize(width: 1280, height: 720),
                                    CGSize(width: 1920, height: 1080)]
    static let units = ["pixels", "percent", "inches", "cm", "mm", "points"]

    private init(document: ImageDocument) {
        self.document = document
        let f = document.currentFrame!
        original = f.pixelSize
        originalDPI = f.dpi
        widthPx = f.pixelSize.width; heightPx = f.pixelSize.height; dpi = f.dpi
    }

    static func run(on window: NSWindow, document: ImageDocument) {
        guard document.currentFrame != nil else { return }
        let s = AdjustSizeSheet(document: document)
        active = s
        s.present(on: window)
    }

    private func present(on window: NSWindow) {
        for (i, p) in Self.presets.enumerated() {
            if i == 5 { fit.menu?.addItem(.separator()) }   // "-" separator between the 4:3 and the 16:9 presets
            fit.addItem(withTitle: "\(Int(p.width)) × \(Int(p.height))")
            fit.lastItem?.tag = i
        }
        fit.menu?.addItem(.separator())
        fit.addItem(withTitle: "Custom")                    // fitIntoOther
        fit.lastItem?.tag = -1
        fit.selectItem(withTitle: "Custom")
        fit.target = self; fit.action = #selector(presetChosen)
        unit.addItems(withTitles: Self.units); unit.target = self; unit.action = #selector(unitChanged)
        rUnit.addItems(withTitles: ["pixels/inch", "pixels/cm"]); rUnit.target = self; rUnit.action = #selector(unitChanged)
        proportional.state = .on
        proportional.toolTip = "Maintain aspect ratio"
        resample.state = .on
        resample.target = self; resample.action = #selector(resampleToggled)
        alt.isBordered = false; alt.target = self; alt.action = #selector(cycleAlternate)
        alt.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        for f in [wField, hField, rField] { f.delegate = self; f.widthAnchor.constraint(equalToConstant: 80).isActive = true }

        let grid = NSGridView(views: [
            [label("Fit into:"), fit, NSGridCell.emptyContentView],
            [label("Width:"), wField, unit],
            [label("Height:"), hField, NSGridCell.emptyContentView],
            [label("Resolution:"), rField, rUnit],
            [NSGridCell.emptyContentView, proportional, NSGridCell.emptyContentView],
            [NSGridCell.emptyContentView, resample, NSGridCell.emptyContentView],
            [label("Resulting Size"), result, NSGridCell.emptyContentView],
            [NSGridCell.emptyContentView, alt, NSGridCell.emptyContentView],
        ])
        grid.column(at: 0).xPlacement = .trailing
        grid.rowSpacing = 8
        grid.frame = NSRect(x: 0, y: 0, width: 380, height: 250)
        refresh()

        let a = NSAlert()
        a.messageText = "Image Dimensions"
        a.accessoryView = grid
        a.addButton(withTitle: "OK"); a.addButton(withTitle: "Cancel")
        a.beginSheetModal(for: window) { [self] r in
            defer { Self.active = nil }
            guard r == .alertFirstButtonReturn else { return }
            let size = CGSize(width: widthPx.rounded(), height: heightPx.rounded())
            let doResample = resample.state == .on
            document.edit(doResample ? "Size Change" : "Resolution Change") { $0.resize(to: size, dpi: dpi, resample: doResample) }
        }
    }

    private func label(_ s: String) -> NSTextField { NSTextField(labelWithString: s) }

    /// Converts pixels to the chosen display unit.
    private func toUnit(_ px: CGFloat, originalPx: CGFloat) -> CGFloat {
        switch unit.indexOfSelectedItem {
        case 1: return px / originalPx * 100
        case 2: return px / dpi
        case 3: return px / dpi * 2.54
        case 4: return px / dpi * 25.4
        case 5: return px / dpi * 72
        default: return px
        }
    }

    private func fromUnit(_ v: CGFloat, originalPx: CGFloat) -> CGFloat {
        switch unit.indexOfSelectedItem {
        case 1: return v / 100 * originalPx
        case 2: return v * dpi
        case 3: return v / 2.54 * dpi
        case 4: return v / 25.4 * dpi
        case 5: return v / 72 * dpi
        default: return v
        }
    }

    private func refresh(except editing: NSTextField? = nil) {
        let fmt = { (v: CGFloat) in v == v.rounded() ? String(Int(v)) : String(format: "%.2f", v) }
        if editing !== wField { wField.stringValue = fmt(toUnit(widthPx, originalPx: original.width)) }
        if editing !== hField { hField.stringValue = fmt(toUnit(heightPx, originalPx: original.height)) }
        let rd = rUnit.indexOfSelectedItem == 1 ? dpi / 2.54 : dpi
        if editing !== rField { rField.stringValue = fmt(rd) }
        wField.isEnabled = true
        // updateDataSizesString: "%@ (was %@)". Preview encodes the output asynchronously; we scale the file size by the pixel ratio.
        let fileSize = (document.fileURL.flatMap { try? FileManager.default.attributesOfItem(atPath: $0.path)[.size] as? Int64 }) ?? Int64(original.width * original.height * 4)
        let est = Int64(Double(fileSize) * Double(widthPx.rounded() * heightPx.rounded()) / Double(max(original.width * original.height, 1)))
        let bf = { (n: Int64) in ByteCountFormatter.string(fromByteCount: n, countStyle: .file) }
        result.stringValue = "\(bf(est)) (was \(bf(fileSize)))"
        // alternateSizeString: "%1$@ × %2$@ %3$@" in the unit chosen with the alternate button.
        let saved = unit.indexOfSelectedItem
        let au = altUnit == saved ? (saved + 1) % Self.units.count : altUnit
        altUnit = au
        unit.selectItem(at: au)
        alt.title = "\(fmt(toUnit(widthPx, originalPx: original.width))) × \(fmt(toUnit(heightPx, originalPx: original.height))) \(Self.units[au])"
        unit.selectItem(at: saved)
    }

    @objc private func presetChosen() {
        let i = fit.selectedItem?.tag ?? -1
        guard Self.presets.indices.contains(i) else { return }
        let box = Self.presets[i]
        if proportional.state == .on {   // updateUsingFitIntoPreset: constrained -> fit inside the box, otherwise exactly W x H
            let k = min(box.width / original.width, box.height / original.height)
            widthPx = original.width * k; heightPx = original.height * k
        } else {
            widthPx = box.width; heightPx = box.height
        }
        resample.state = .on
        resampleToggled()
    }

    @objc private func cycleAlternate() { altUnit = (altUnit + 1) % Self.units.count; refresh() }

    /// setResample: without resampling only the print size can change, so pixels and percent are disabled (-> inches).
    @objc private func resampleToggled() {
        let on = resample.state == .on
        unit.menu?.item(at: 0)?.isEnabled = on
        unit.menu?.item(at: 1)?.isEnabled = on
        if !on {
            widthPx = original.width; heightPx = original.height
            if unit.indexOfSelectedItem < 2 { unit.selectItem(at: 2) }
        }
        refresh()
    }

    @objc private func unitChanged() { refresh() }

    func controlTextDidEndEditing(_ n: Notification) { apply(n.object as? NSTextField) }
    func controlTextDidChange(_ n: Notification) { apply(n.object as? NSTextField, live: true) }

    private func apply(_ field: NSTextField?, live: Bool = false) {
        guard let field, let v = Double(field.stringValue.replacingOccurrences(of: ",", with: ".")), v > 0 else { return }
        let ratio = original.height / original.width
        if field === rField {
            let newDPI = rUnit.indexOfSelectedItem == 1 ? CGFloat(v) * 2.54 : CGFloat(v)
            if resample.state == .on {
                // Keep print size, change pixel count.
                widthPx = widthPx / dpi * newDPI; heightPx = heightPx / dpi * newDPI
            }
            dpi = newDPI
        } else if resample.state == .off, field === wField || field === hField {
            // No resampling: the new print size changes the resolution (pixels stay).
            let px = field === wField ? original.width : original.height
            let inches = fromUnit(CGFloat(v), originalPx: px) / dpi   // unit -> inches at the current dpi
            if inches > 0 { dpi = px / inches }
        } else if field === wField {
            widthPx = fromUnit(CGFloat(v), originalPx: original.width)
            if proportional.state == .on { heightPx = widthPx * ratio }
        } else if field === hField {
            heightPx = fromUnit(CGFloat(v), originalPx: original.height)
            if proportional.state == .on { widthPx = heightPx / ratio }
        }
        if resample.state == .off { widthPx = original.width; heightPx = original.height }
        fit.selectItem(withTitle: "Custom")
        refresh(except: live ? field : nil)
    }
}

// MARK: - Assign Profile

enum AssignProfileSheet {
    /// PVProfileSelector.nib: title "Assign ColorSync Profile to Image", "ColorSync Profile:" popup whose first entry
    /// is "Existing Profile in Image" (leave unchanged), OK / Cancel.
    static func run(on window: NSWindow, document: ImageDocument) {
        let a = NSAlert()
        a.messageText = "Assign ColorSync Profile to Image"
        let pop = NSPopUpButton(frame: NSRect(x: 0, y: 0, width: 260, height: 26))
        let profiles = CGColorSpace.assignableProfiles
        pop.addItem(withTitle: "Existing Profile in Image")
        pop.menu?.addItem(.separator())
        pop.addItems(withTitles: profiles.map(\.name))
        let label = NSTextField(labelWithString: "ColorSync Profile:")
        let row = NSStackView(views: [label, pop])
        row.spacing = 8
        row.frame = NSRect(x: 0, y: 0, width: 380, height: 28)
        a.accessoryView = row
        a.addButton(withTitle: "OK"); a.addButton(withTitle: "Cancel")
        a.beginSheetModal(for: window) { r in
            guard r == .alertFirstButtonReturn, pop.indexOfSelectedItem >= 2 else { return }
            let space = profiles[pop.indexOfSelectedItem - 2].space
            if !document.edit("Assign Profile", { $0.assign(colorSpace: space) }) { NSSound.beep() }
        }
    }
}

// MARK: - Preferences (Preview's PVPreferences pane strings)

final class PreferencesController: NSWindowController {
    static let shared = PreferencesController()

    private init() {
        let tabs = NSTabViewController()
        tabs.tabStyle = .toolbar
        tabs.addTabViewItem(Self.tab("General", "gearshape", Self.generalPane()))
        tabs.addTabViewItem(Self.tab("Images", "photo", Self.imagesPane()))
        tabs.addTabViewItem(Self.tab("PDF", "doc.richtext", Self.pdfPane()))
        let w = NSWindow(contentViewController: tabs)
        w.title = "Settings"
        w.styleMask = [.titled, .closable]
        super.init(window: w)
    }

    required init?(coder: NSCoder) { fatalError() }

    private static func tab(_ title: String, _ sym: String, _ view: NSView) -> NSTabViewItem {
        let vc = NSViewController(); vc.view = view
        let item = NSTabViewItem(viewController: vc)
        item.label = title
        item.image = symbol(sym, title)
        return item
    }

    private static func pane(_ rows: [[NSView]]) -> NSView {
        let g = NSGridView(views: rows)
        g.rowSpacing = 10
        g.column(at: 0).xPlacement = .trailing
        let box = NSView(frame: NSRect(x: 0, y: 0, width: 520, height: 40 + CGFloat(rows.count) * 30))
        g.translatesAutoresizingMaskIntoConstraints = false
        box.addSubview(g)
        NSLayoutConstraint.activate([g.centerXAnchor.constraint(equalTo: box.centerXAnchor), g.topAnchor.constraint(equalTo: box.topAnchor, constant: 20)])
        return box
    }

    private static func radio(_ title: String, key: String, value: Bool) -> NSButton {
        let b = PrefRadio(radioButtonWithTitle: title, target: nil, action: nil)
        b.key = key; b.value = value
        b.state = Prefs.defaults.bool(forKey: key) == value ? .on : .off
        b.target = b; b.action = #selector(PrefRadio.changed)
        return b
    }

    // PVPreferences panes (ivars of PVPreferencesController): General = window background (+ Reset),
    // Images = 100% scale matrix + window matrix, PDF = scale matrix, view mode, sidebar/last page, logical pages, annotation name.
    private static func generalPane() -> NSView {
        let well = PrefColorWell()
        well.color = Prefs.backgroundColor
        well.target = well
        well.action = #selector(PrefColorWell.changed)
        let reset = PrefResetButton(title: "Reset", target: nil, action: nil)
        reset.well = well
        reset.target = reset; reset.action = #selector(PrefResetButton.reset)
        let row = NSStackView(views: [well, reset])
        row.spacing = 12
        well.widthAnchor.constraint(equalToConstant: 44).isActive = true
        well.heightAnchor.constraint(equalToConstant: 24).isActive = true
        return pane([[NSTextField(labelWithString: "Window background:"), row]])
    }

    private static func imagesPane() -> NSView {
        pane([
            [NSTextField(labelWithString: "Define 100% scale as:"), radio("1 image pixel equals 1 screen point", key: Prefs.respectDPIForScale, value: false)],
            [NSGridCell.emptyContentView, radio("Size on screen equals size on printout", key: Prefs.respectDPIForScale, value: true)],
            [NSTextField(labelWithString: "When opening files:"), radio("Open groups of files in the same window", key: Prefs.opensNewWindowPerDocument, value: false)],
            [NSGridCell.emptyContentView, radio("Open each file in its own window", key: Prefs.opensNewWindowPerDocument, value: true)],
        ])
    }

    private static func pdfPane() -> NSView {
        let mode = NSPopUpButton()
        mode.addItems(withTitles: ["Automatically", "Continuous Scroll", "Single Page", "Two Pages"])
        mode.selectItem(at: Prefs.defaults.integer(forKey: Prefs.pdfDefaultPageViewMode))
        let modeHandler = PrefPopup(key: Prefs.pdfDefaultPageViewMode)
        mode.target = modeHandler; mode.action = #selector(PrefPopup.changed(_:))
        objc_setAssociatedObject(mode, "h", modeHandler, .OBJC_ASSOCIATION_RETAIN)
        let remember = PrefCheck(checkboxWithTitle: "Start on the last viewed page", target: nil, action: nil)
        remember.bind(Prefs.pdfRememberPage)
        let logical = PrefCheck(checkboxWithTitle: "Use logical page numbers (e.g. “iv”)", target: nil, action: nil)
        logical.bind(Prefs.pdfLogicalPages)
        let addName = PrefCheck(checkboxWithTitle: "Add name to annotations", target: nil, action: nil)
        addName.bind(Prefs.useUserName)
        let name = NSTextField(string: Prefs.defaults.string(forKey: Prefs.userName) ?? "")
        name.widthAnchor.constraint(equalToConstant: 200).isActive = true
        let nameHandler = PrefText(key: Prefs.userName)
        name.delegate = nameHandler
        objc_setAssociatedObject(name, "h", nameHandler, .OBJC_ASSOCIATION_RETAIN)
        return pane([
            [NSTextField(labelWithString: "Define 100% scale as:"), radio("1 point equals 1 screen pixel", key: "PVPDFRespectScreenDPIForScale", value: false)],
            [NSGridCell.emptyContentView, radio("Size on screen equals size on printout", key: "PVPDFRespectScreenDPIForScale", value: true)],
            [NSTextField(labelWithString: "Opening for the first time:"), mode],
            [NSTextField(labelWithString: "On opening documents:"), remember],
            [NSTextField(labelWithString: "Viewing documents:"), logical],
            [NSTextField(labelWithString: "Annotations:"), addName],
            [NSTextField(labelWithString: "Name:"), name],
        ])
    }
}

private final class PrefRadio: NSButton {
    var key = "", value = false
    @objc func changed() { Prefs.defaults.set(value, forKey: key) }
}

private final class PrefCheck: NSButton {
    private var key = ""
    func bind(_ k: String) { key = k; state = Prefs.defaults.bool(forKey: k) ? .on : .off; target = self; action = #selector(changed) }
    @objc func changed() { Prefs.defaults.set(state == .on, forKey: key) }
}

private final class PrefPopup: NSObject {
    let key: String
    init(key: String) { self.key = key }
    @objc func changed(_ p: NSPopUpButton) { Prefs.defaults.set(p.indexOfSelectedItem, forKey: key) }
}

private final class PrefText: NSObject, NSTextFieldDelegate {
    let key: String
    init(key: String) { self.key = key }
    func controlTextDidChange(_ n: Notification) { Prefs.defaults.set((n.object as? NSTextField)?.stringValue, forKey: key) }
}

private final class PrefResetButton: NSButton {
    weak var well: PrefColorWell?
    @objc func reset() {
        Prefs.defaults.removeObject(forKey: Prefs.windowBackground)
        well?.color = Prefs.backgroundColor
        NotificationCenter.default.post(name: UserDefaults.didChangeNotification, object: Prefs.defaults)
    }
}

private final class PrefColorWell: NSColorWell {
    @objc func changed() {
        if let d = try? NSKeyedArchiver.archivedData(withRootObject: color, requiringSecureCoding: true) {
            Prefs.defaults.set(d, forKey: Prefs.windowBackground)
        }
    }
}

// MARK: - Signatures

struct Signature: Codable {
    /// Strokes normalised to a 1-unit-wide box (origin bottom-left).
    var strokes: [[CGPoint]]

    var aspect: CGFloat {
        let ys = strokes.flatMap { $0 }.map(\.y)
        return max(0.05, (ys.max() ?? 0.3) - (ys.min() ?? 0))
    }

    func strokes(fittingWidth width: CGFloat, centeredAt c: CGPoint) -> [[CGPoint]] {
        let h = aspect * width
        let minY = strokes.flatMap { $0 }.map(\.y).min() ?? 0
        return strokes.map { $0.map { CGPoint(x: c.x - width / 2 + $0.x * width, y: c.y - h / 2 + ($0.y - minY) * width) } }
    }

    func image(height: CGFloat) -> NSImage {
        let width = height / aspect
        return NSImage(size: NSSize(width: max(width, 1), height: height), flipped: false) { _ in
            let path = NSBezierPath()
            path.lineWidth = 1.2
            path.lineCapStyle = .round
            for s in self.strokes(fittingWidth: width, centeredAt: CGPoint(x: width / 2, y: height / 2)) {
                guard let f = s.first else { continue }
                path.move(to: f); s.dropFirst().forEach { path.line(to: $0) }
            }
            NSColor.labelColor.setStroke()
            path.stroke()
            return true
        }
    }
}

final class SignatureStore {
    static let shared = SignatureStore()
    private(set) var signatures: [Signature] = []

    private init() {
        if let d = Prefs.defaults.data(forKey: Prefs.signatures), let s = try? JSONDecoder().decode([Signature].self, from: d) { signatures = s }
    }

    @discardableResult
    func add(_ s: Signature) -> Int { signatures.append(s); save(); return signatures.count - 1 }
    func remove(at i: Int) { signatures.remove(at: i); save() }
    private func save() { Prefs.defaults.set(try? JSONEncoder().encode(signatures), forKey: Prefs.signatures) }
}

/// Draw a signature with the trackpad or mouse (Preview also offers camera/iPhone capture; not reproduced).
enum SignaturePanel {
    static func run(on window: NSWindow?, completion: @escaping (Int?) -> Void) {
        let pad = SignaturePad(frame: NSRect(x: 0, y: 0, width: 420, height: 160))
        let a = NSAlert()
        a.messageText = "Create Signature"
        a.informativeText = "Sign your name in the box using the trackpad or mouse."
        a.accessoryView = pad
        a.addButton(withTitle: "Done"); a.addButton(withTitle: "Cancel")
        let finish: (NSApplication.ModalResponse) -> Void = { r in
            guard r == .alertFirstButtonReturn, let sig = pad.signature else { completion(nil); return }
            completion(SignatureStore.shared.add(sig))
        }
        if let window { a.beginSheetModal(for: window, completionHandler: finish) } else { finish(a.runModal()) }
    }

    static func manage(on window: NSWindow?) {
        let store = SignatureStore.shared
        guard !store.signatures.isEmpty else { return }
        let a = NSAlert()
        a.messageText = "Manage Signatures"
        a.informativeText = "Choose a signature to remove."
        let pop = NSPopUpButton(frame: NSRect(x: 0, y: 0, width: 260, height: 40))
        for (i, s) in store.signatures.enumerated() { pop.addItem(withTitle: "Signature \(i + 1)"); pop.lastItem?.image = s.image(height: 24) }
        a.accessoryView = pop
        a.addButton(withTitle: "Remove Signature"); a.addButton(withTitle: "Done")
        // RemoveSignaturePrompt: Preview asks for confirmation before deleting.
        let finish: (NSApplication.ModalResponse) -> Void = { r in
            guard r == .alertFirstButtonReturn else { return }
            let idx = pop.indexOfSelectedItem
            let c = NSAlert()
            c.messageText = "Are you sure you want to remove the selected signature? This action cannot be undone."
            c.addButton(withTitle: "Remove Signature"); c.addButton(withTitle: "Cancel")
            let doRemove: (NSApplication.ModalResponse) -> Void = { if $0 == .alertFirstButtonReturn { store.remove(at: idx) } }
            if let window { c.beginSheetModal(for: window, completionHandler: doRemove) } else { doRemove(c.runModal()) }
        }
        if let window { a.beginSheetModal(for: window, completionHandler: finish) } else { finish(a.runModal()) }
    }
}

final class SignaturePad: NSView {
    private var strokes: [[CGPoint]] = []

    var signature: Signature? {
        let pts = strokes.flatMap { $0 }
        guard pts.count > 2 else { return nil }
        let minX = pts.map(\.x).min()!, maxX = pts.map(\.x).max()!, minY = pts.map(\.y).min()!
        let w = max(maxX - minX, 1)
        return Signature(strokes: strokes.map { $0.map { CGPoint(x: ($0.x - minX) / w, y: ($0.y - minY) / w) } })
    }

    override func draw(_ dirtyRect: NSRect) {
        NSColor.textBackgroundColor.setFill(); bounds.fill()
        NSColor.separatorColor.setStroke(); NSBezierPath(rect: bounds.insetBy(dx: 0.5, dy: 0.5)).stroke()
        let base = NSBezierPath(); base.move(to: NSPoint(x: 20, y: 40)); base.line(to: NSPoint(x: bounds.maxX - 20, y: 40))
        NSColor.tertiaryLabelColor.setStroke(); base.stroke()
        let p = NSBezierPath(); p.lineWidth = 2; p.lineCapStyle = .round; p.lineJoinStyle = .round
        for s in strokes { guard let f = s.first else { continue }; p.move(to: f); s.dropFirst().forEach { p.line(to: $0) } }
        NSColor.labelColor.setStroke(); p.stroke()
    }

    override func mouseDown(with e: NSEvent) { strokes.append([convert(e.locationInWindow, from: nil)]); needsDisplay = true }
    override func mouseDragged(with e: NSEvent) { strokes[strokes.count - 1].append(convert(e.locationInWindow, from: nil)); needsDisplay = true }
    override func rightMouseDown(with event: NSEvent) { strokes.removeAll(); needsDisplay = true }
}
