import AppKit
import PreviewCore

/// Tool selected in the markup bar or Tools menu (Preview's PVToolController tags).
enum Tool: Equatable {
    case textSelection          // PDF default (tag 801)
    case rectangularSelection   // image default (tag 815)
    case ellipticalSelection
    case instantAlpha
    case lasso                  // _trackSelectLasso:
    case smartLasso             // _trackSelectSmartLasso:
    case redact                 // tag 816
    case sketch
    case shape(MarkupKind)
    case note                   // tag 350
    case highlight(PDFMarkupStyle)
    case signature(Int)

    var isCreation: Bool {
        switch self {
        case .sketch, .shape, .note, .signature, .redact: return true
        default: return false
        }
    }
}

enum PDFMarkupStyle: Int { case highlight, underline, strikeOut }

/// Per-window tool and style state, mirrored by the markup bar.
enum ToolChange { case tool, style, sync }

final class ToolState {
    var tool: Tool = .rectangularSelection { didSet { if tool != oldValue { notify(.tool) } } }
    var strokeColor = NSColor.systemRed { didSet { styleChanged() } }
    var fillColor = NSColor.clear { didSet { styleChanged() } }
    var lineWidth: CGFloat = 3 { didSet { styleChanged() } }
    var fontName = "Helvetica" { didSet { styleChanged() } }
    var fontSize: CGFloat = 24 { didSet { styleChanged() } }
    var textColor = NSColor.systemRed { didSet { styleChanged() } }
    var highlightColor = NSColor.systemYellow { didSet { styleChanged() } }

    private var observers: [UUID: (ToolChange) -> Void] = [:]
    private var syncing = false

    @discardableResult
    func observe(_ f: @escaping (ToolChange) -> Void) -> UUID {
        let id = UUID(); observers[id] = f; return id
    }

    private func styleChanged() { if !syncing { notify(.style) } }
    private func notify(_ c: ToolChange) { observers.values.forEach { $0(c) } }

    /// Shows a selected object's style in the bar without restyling anything.
    func sync(stroke: NSColor? = nil, fill: NSColor? = nil, width: CGFloat? = nil, font: String? = nil,
              size: CGFloat? = nil, text: NSColor? = nil) {
        syncing = true
        if let stroke { strokeColor = stroke }
        if let fill { fillColor = fill }
        if let width { lineWidth = width }
        if let font { fontName = font }
        if let size { fontSize = size }
        if let text { textColor = text }
        syncing = false
        notify(.sync)
    }

    /// Applies the current style to a new or selected image shape.
    func style(_ s: inout MarkupShape) {
        s.strokeColor = RGBAColor(nsColor: strokeColor)
        s.fillColor = RGBAColor(nsColor: fillColor)
        s.lineWidth = lineWidth
        s.fontName = fontName
        s.fontSize = fontSize
        s.textColor = RGBAColor(nsColor: textColor)
    }
}

extension RGBAColor {
    init(nsColor: NSColor) {
        let c = nsColor.usingColorSpace(.sRGB) ?? .black
        self.init(c.redComponent, c.greenComponent, c.blueComponent, c.alphaComponent)
    }

    var nsColor: NSColor { NSColor(srgbRed: red, green: green, blue: blue, alpha: alpha) }
}

/// Preference keys (names match Preview's defaults where observed).
enum Prefs {
    static let defaults = UserDefaults.standard
    static let windowBackground = "PVGeneralWindowBackgroundColor_v4"
    static let opensNewWindowPerDocument = "PVImageOpensNewWindowPerDocument"
    static let respectDPIForScale = "PVImageRespectDPIForScaleMode"
    static let pdfDefaultPageViewMode = "kPVPDFDefaultPageViewModeOption"   // 0 auto, 1 scroll, 2 single, 3 two
    static let pdfRememberPage = "kPVPDFRememberPageOption"
    static let pdfLogicalPages = "kPVPDFLogicalPagesOption"
    static let userName = "PVGeneralUserName"
    static let useUserName = "PVGeneralUseUserName"
    static let showImageBackground = "PVShowImageBackground"
    static let fullscreenAutohidesToolbar_key = "kPVFullscreenAutohidesToolbarOption"
    static var fullscreenAutohidesToolbar: Bool { defaults.bool(forKey: fullscreenAutohidesToolbar_key) }
    static let viewState = "OPViewState"
    static let signatures = "OPSignatures"
    static let bookmarks = "OPBookmarks"

    static func register() {
        defaults.register(defaults: [
            opensNewWindowPerDocument: false,
            respectDPIForScale: false,
            pdfDefaultPageViewMode: 0,
            pdfRememberPage: true,
            pdfLogicalPages: false,
            useUserName: false,
            userName: NSFullUserName(),
            showImageBackground: true,
            fullscreenAutohidesToolbar_key: true,
        ])
    }

    static var annotationAuthor: String? {
        defaults.bool(forKey: useUserName) ? defaults.string(forKey: userName) : nil
    }

    static var backgroundColor: NSColor {
        if let data = defaults.data(forKey: windowBackground),
           let c = try? NSKeyedUnarchiver.unarchivedObject(ofClass: NSColor.self, from: data) { return c }
        return .windowBackgroundColor
    }

    /// Per-file view state (last page, zoom, sidebar) keyed by file path.
    static func viewState(for url: URL?) -> [String: Any] {
        guard let url else { return [:] }
        return (defaults.dictionary(forKey: viewState)?[url.path] as? [String: Any]) ?? [:]
    }

    static func setViewState(_ state: [String: Any], for url: URL?) {
        guard let url else { return }
        var all = defaults.dictionary(forKey: viewState) ?? [:]
        all[url.path] = state
        if all.count > 200 { all.removeValue(forKey: all.keys.first!) }
        defaults.set(all, forKey: viewState)
    }
}

/// SF Symbol image helper.
func symbol(_ name: String, _ label: String) -> NSImage {
    NSImage(systemSymbolName: name, accessibilityDescription: label) ?? NSImage(size: NSSize(width: 16, height: 16))
}
