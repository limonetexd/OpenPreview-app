import AppKit
import PreviewCore

/// Main menu built in code, following the structure decoded from Preview's MainMenu.nib
/// (reference/current/mainmenu-structure.txt). App-specific actions travel the responder chain.
enum MainMenu {
    static let signatureMenu = NSMenu(title: "Signature")

    static func build() -> NSMenu {
        let main = NSMenu(title: "MainMenu")
        let name = ProcessInfo.processInfo.processName

        add(main, "Preview", [
            item("About \(name)", "orderFrontStandardAboutPanel:"),
            .separator(),
            item("Settings…", "showPreferences:", ","),
            .separator(),
            servicesItem(),
            .separator(),
            item("Hide \(name)", "hide:", "h"),
            item("Hide Others", "hideOtherApplications:", "h", [.command, .option]),
            item("Show All", "unhideAllApplications:"),
            .separator(),
            item("Quit \(name)", "terminate:", "q"),
        ])

        let recent = NSMenu(title: "Open Recent")
        recent.addItem(item("Clear Menu", "clearRecentDocuments:"))
        add(main, "File", [
            item("New from Clipboard", "newFromClipboard:", "n"),
            item("Open…", "openDocument:", "o"),
            submenu("Open Recent", recent),
            .separator(),
            item("Close Window", "performClose:", "w"),
            alt(item("Close Selected", "closeSelected:", "w", [.command, .shift])),
            item("Save", "saveDocument:", "s"),
            item("Duplicate", "duplicateDocument:", "S"),
            item("Rename…", "renameDocument:"),
            item("Move To…", "moveDocument:"),
            item("Revert to Saved…", "revertDocumentToSaved:"),
            .separator(),
            item("Enter Password…", "enterPassword:"),
            item("Edit Permissions…", "editPermissions:"),
            .separator(),
            submenu("Take Screenshot", NSMenu(title: "Take Screenshot", items: [
                item("From Selection…", "takeScreenshotFromSelection:"),
                item("From Window…", "takeScreenshotFromWindow:"),
                item("From Entire Screen", "takeScreenshotFromScreen:"),
            ])),
            .separator(),
            item("Export…", "exportDocument:"),
            item("Export as PDF…", "exportAsPDF:"),
            .separator(),
            item("Print…", "printDocument:", "p"),
        ])

        let find = NSMenu(title: "Find", items: [
            tagged(item("Find…", "performFindPanelAction:", "f"), 1),
            tagged(item("Find Next", "performFindPanelAction:", "g"), 2),
            tagged(item("Find Previous", "performFindPanelAction:", "G"), 3),
            tagged(item("Use Selection for Find", "performFindPanelAction:", "e"), 7),
            item("Jump to Selection", "centerSelectionInVisibleArea:", "j"),
        ])
        add(main, "Edit", [
            item("Undo", "undo:", "z"),
            item("Redo", "redo:", "Z"),
            .separator(),
            item("Cut", "cut:", "x"),
            item("Copy", "copy:", "c"),
            item("Paste", "paste:", "v"),
            item("Delete", "delete:"),
            item("Duplicate", "duplicate:"),
            item("Copy Link", "copyLink:"),
            item("Select All", "selectAll:", "a"),
            item("Deselect All", "deselectAll:", "A", [.command, .option]),
            item("Invert Selection", "invertSelection:", "I"),
            .separator(),
            submenu("Insert", NSMenu(title: "Insert", items: [
                item("Page from File…", "insertPageFromFile:"),
                item("Blank Page", "insertBlankPage:"),
            ])),
            item("Delete Page", "deleteSelectedPages:"),
            item("Move to Trash", "moveDocumentToTrash:", "\u{8}"),
            .separator(),
            submenu("Find", find),
            submenu("Spelling and Grammar", NSMenu(title: "Spelling and Grammar", items: [
                item("Show Spelling and Grammar", "showGuessPanel:", ":"),
                item("Check Document Now", "checkSpelling:", ";"),
                .separator(),
                item("Check Spelling While Typing", "toggleContinuousSpellChecking:"),
                item("Check Grammar With Spelling", "toggleGrammarChecking:"),
                item("Correct Spelling Automatically", "toggleAutomaticSpellingCorrection:"),
            ])),
            submenu("Speech", NSMenu(title: "Speech", items: [
                item("Start Speaking", "startSpeaking:"),
                item("Stop Speaking", "stopSpeaking:"),
            ])),
        ])

        add(main, "View", [
            item("Hide Sidebar", "toggleSidebarVisibility:", "1", [.command, .option]),
            tagged(item("Thumbnails", "setSidebarMode:", "2", [.command, .option]), SidebarMode.thumbnails.rawValue),
            tagged(item("Table of Contents", "setSidebarMode:", "3", [.command, .option]), SidebarMode.outline.rawValue),
            tagged(item("Highlights and Notes", "setSidebarMode:", "4", [.command, .option]), SidebarMode.annotations.rawValue),
            tagged(item("Bookmarks", "setSidebarMode:", "5", [.command, .option]), SidebarMode.bookmarks.rawValue),
            item("Contact Sheet", "toggleContactSheet:", "6", [.command, .option]),
            .separator(),
            tagged(item("Continuous Scroll", "setPageViewMode:", "1"), 1),
            tagged(item("Single Page", "setPageViewMode:", "2"), 2),
            tagged(item("Two Pages", "setPageViewMode:", "3"), 3),
            .separator(),
            item("Show Image Background", "toggleImageBackground:", "b", [.command, .option]),
            .separator(),
            item("Actual Size", "zoomToActualSize:", "0"),
            alt(item("Actual Size on All", "zoomAllToActualSize:", "0", [.command, .option])),
            item("Zoom to Fit", "zoomToFit:", "9"),
            alt(item("Zoom All to Fit", "zoomAllToFit:", "9", [.command, .option])),
            item("Zoom In", "zoomIn:", "+"),
            alt(item("Zoom All In", "zoomAllIn:", "+", [.command, .option])),
            item("Zoom Out", "zoomOut:", "-"),
            alt(item("Zoom All Out", "zoomAllOut:", "-", [.command, .option])),
            item("Zoom to Selection", "zoomToSelection:", "*"),
            .separator(),
            item("Show Markup Toolbar", "toggleMarkupToolbar:", "A"),
            item("Hide Toolbar", "toggleToolbarShown:", "t", [.command, .option]),
            item("Customize Toolbar…", "runToolbarCustomizationPalette:"),
            .separator(),
            item("Slideshow", "startSlideshow:", "F"),
            item("Enter Full Screen", "toggleFullScreen:", "f", [.command, .control]),
        ])

        add(main, "Go", [
            item("Previous Page", "goToPreviousPage:", String(UnicodeScalar(NSPageUpFunctionKey)!), [.command]),
            alt(item("Previous Document", "goToPreviousDocument:", String(UnicodeScalar(NSPageUpFunctionKey)!), [.option])),
            item("Next Page", "goToNextPage:", String(UnicodeScalar(NSPageDownFunctionKey)!), [.command]),
            alt(item("Next Document", "goToNextDocument:", String(UnicodeScalar(NSPageDownFunctionKey)!), [.option])),
            item("Previous Item", "goToPreviousItem:", String(UnicodeScalar(NSUpArrowFunctionKey)!), [.option]),
            item("Next Item", "goToNextItem:", String(UnicodeScalar(NSDownArrowFunctionKey)!), [.option]),
            item("First Page", "goToFirstPage:", String(UnicodeScalar(NSHomeFunctionKey)!), []),
            item("Last Page", "goToLastPage:", String(UnicodeScalar(NSEndFunctionKey)!), []),
            item("Go to Page…", "goToPageNumber:", "g", [.command, .option]),
            .separator(),
            item("Back", "goBackInHistory:", "["),
            item("Forward", "goForwardInHistory:", "]"),
        ])

        let annotate = NSMenu(title: "Annotate")
        signatureMenu.delegate = SignatureMenuDelegate.shared
        annotate.addItem(submenu("Signature", signatureMenu))
        let shapes: [(MarkupKind, String)] = [
            (.arrow, "a"), (.line, "i"), (.loupe, "l"), (.mask, ""), (.oval, "o"), (.rectangle, "r"),
            (.roundedRectangle, ""), (.speechBubble, ""), (.star, ""), (.text, "t"), (.sketch, ""),
        ]
        for (kind, key) in shapes {
            annotate.addItem(tagged(item(kind.title, "selectShapeTool:", key, [.command, .control]),
                                    MarkupKind.allCases.firstIndex(of: kind)!))
        }
        annotate.addItem(.separator())
        annotate.addItem(tagged(item("Highlight Text", "selectTextMarkupTool:", "h", [.command, .control]), 0))
        annotate.addItem(tagged(item("Underline Text", "selectTextMarkupTool:", "u", [.command, .control]), 1))
        annotate.addItem(tagged(item("Strike Through Text", "selectTextMarkupTool:", "s", [.command, .control]), 2))
        annotate.addItem(.separator())
        annotate.addItem(item("Note", "selectNoteTool:", "n", [.command, .control]))

        add(main, "Tools", [
            item("Show Inspector", "showInspector:", "i"),
            item("Show Magnifier", "toggleMagnifier:", "`"),
            .separator(),
            item("Adjust Color…", "showAdjustColor:", "c", [.command, .option]),
            item("Adjust Size…", "showAdjustSize:"),
            .separator(),
            item("Text Selection", "selectTextSelectionTool:"),
            item("Rectangular Selection", "selectRectangularSelectionTool:"),
            item("Elliptical Selection", "selectEllipticalSelectionTool:"),
            item("Lasso Selection", "selectLassoTool:"),
            item("Smart Lasso", "selectSmartLassoTool:"),
            item("Instant Alpha", "selectInstantAlphaTool:"),
            item("Redact", "selectRedactTool:"),
            .separator(),
            submenu("Annotate", annotate),
            .separator(),
            item("Add Bookmark", "addBookmark:", "d"),
            .separator(),
            item("Rotate Left", "rotateLeft:", "l"),
            item("Rotate Right", "rotateRight:", "r"),
            item("Flip Horizontal", "flipHorizontal:"),
            item("Flip Vertical", "flipVertical:"),
            item("Crop", "cropToSelection:", "k"),
            item("Remove Background", "removeBackground:", "K"),
            .separator(),
            item("Assign Profile…", "assignProfile:"),
            item("Show Location Info", "showLocationInfo:"),
        ])

        let window = NSMenu(title: "Window", items: [
            item("Minimize", "performMiniaturize:", "m"),
            item("Zoom", "performZoom:"),
            .separator(),
            item("Bring All to Front", "arrangeInFront:"),
        ])
        main.addItem(submenu("Window", window))
        NSApp.windowsMenu = window

        let help = NSMenu(title: "Help", items: [item("\(name) Help", "showHelp:", "?")])
        main.addItem(submenu("Help", help))
        NSApp.helpMenu = help
        return main
    }

    private static func add(_ main: NSMenu, _ title: String, _ items: [NSMenuItem]) {
        main.addItem(submenu(title, NSMenu(title: title, items: items)))
    }

    static func item(_ title: String, _ action: String, _ key: String = "",
                     _ mods: NSEvent.ModifierFlags = [.command]) -> NSMenuItem {
        let i = NSMenuItem(title: title, action: NSSelectorFromString(action), keyEquivalent: key)
        if !key.isEmpty { i.keyEquivalentModifierMask = mods }
        return i
    }

    /// Option alternate of the item above it.
    private static func alt(_ i: NSMenuItem) -> NSMenuItem { i.isAlternate = true; return i }

    private static func tagged(_ i: NSMenuItem, _ tag: Int) -> NSMenuItem { i.tag = tag; return i }

    private static func submenu(_ title: String, _ menu: NSMenu) -> NSMenuItem {
        let i = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        i.submenu = menu
        return i
    }

    private static func servicesItem() -> NSMenuItem {
        let services = NSMenu(title: "Services")
        NSApp.servicesMenu = services
        return submenu("Services", services)
    }
}

extension NSMenu {
    convenience init(title: String, items: [NSMenuItem]) {
        self.init(title: title)
        items.forEach { addItem($0) }
    }
}

/// Fills Tools > Annotate > Signature with saved signatures each time it opens.
final class SignatureMenuDelegate: NSObject, NSMenuDelegate {
    static let shared = SignatureMenuDelegate()

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        for (i, sig) in SignatureStore.shared.signatures.enumerated() {
            let it = NSMenuItem(title: "", action: NSSelectorFromString("selectSignatureTool:"), keyEquivalent: "")
            it.tag = i
            it.image = sig.image(height: 28)
            menu.addItem(it)
        }
        if !SignatureStore.shared.signatures.isEmpty { menu.addItem(.separator()) }
        menu.addItem(MainMenu.item("Create Signature…", "createSignature:"))
        if !SignatureStore.shared.signatures.isEmpty {
            menu.addItem(MainMenu.item("Manage Signatures…", "manageSignatures:"))
        }
    }
}
