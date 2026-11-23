# App shell: Preview 1069.7.1 vs OpenPreview

Evidence sources: reference/current/mainmenu-structure.txt, CommonToolbar.proplist (system Preview.app resources), consts.py dumps of
PVWindowController validateMenuItem / toolbar:itemForItemIdentifier / windowSubtitleForDocument, PVDocumentController, PVImageContainer.

| Preview behavior | Evidence | Ours before | Status |
|---|---|---|---|
| Edit > Spelling and Grammar submenu (5 items, cmd-: cmd-;) | mainmenu-structure Edit | missing | fixed (MainMenu) |
| Native full screen; toolbar autohides per kPVFullscreenAutohidesToolbarOption | PVWindowController window:willUseFullScreenPresentationOptions:, _windowWillEnterFullscreen | window lacked fullScreenPrimary, so Enter Full Screen did nothing | fixed (collectionBehavior + presentation options + Prefs key default true) |
| Show/Hide Inspector title toggles | PVInspectorWindowController validateMenuItem ("Show Inspector"/"Hide Inspector") | static "Show Inspector" | fixed |
| Move to Trash enabled only for existing files ("Move %@ to Trash") | validateMenuItem moveToTrash:, isUserVisibleFile | always enabled (beeps without URL) | fixed (enable check; title stays "Move to Trash") |
| Toolbar allowedItems: view zoom zoom_and_actual zoom_to_fit actual_size scale previous_next back_forward goto_page slideshow inspector loupe selection print share markup rotate edit_banner form_filling search | CommonToolbar.proplist | lacked zoom_and_actual, back_forward, goto_page, loupe, selection, highlight/form/search for images | fixed except scale (percent text field) = remaining |
| markup toolbar item: click toggles highlight, menu Yellow/Green/Blue/Pink/Purple/Underline/Strikethrough | PVMarkupToolbarItem, AKToolbar strings | plain button, fixed yellow | fixed (NSMenuToolbarItem, writes ToolState.highlightColor) |
| edit_banner shows pressed while markup bar installed | validateMenuItem "Hide Markup Toolbar" / isInstalled | no state | fixed (filled symbol) |
| Image save: writableTypes = all writable + bestTypeForWriting; bestType = current type if writable else alpha ? PNG : JPEG | PVImageContainer writableTypesForSaveOperation:, bestTypeForWriting, currentFormatCanWriteAlpha | non-writable source (webp/raw) fell back to the full list unordered | fixed (ImageDocument) |
| Dock click with no windows shows Open panel | PVApplication delegate (reopen) | nothing | fixed (AppDelegate) |
| Group of files opens in ONE window, sidebar lists documents ("%@ documents, %@ total pages" subtitle) | PVDocumentController openFilesUntitled:inWindowController:, PVDocumentOpeningContext, PVWindowController.windowSubtitleForDocument | one window per file | infeasible cleanly: our window binds one NSDocument; needs multi-container model in Sidebar/ImageContent (others' files). Pref UI exists but is not honoured |
| Go menu: Up/Down (cmd-PgUp/Dn), alt Previous/Next Document, Previous/Next Item (alt-Up/Down), Back/Forward | nib; validate uses canNavigateBackwardInstantly, canNavigateToPreviousContainer | Previous/Next/First/Last Page; validation lives in content views | remaining (needs container model) |
| View > Soft Proof with Profile submenu | nib, softProofToProfile: | missing | remaining |
| Zoom alt items (Actual Size on All, Zoom All In/Out/to Fit), "Zoom %@ In" titles | validateMenuItem strings | missing | remaining (needs content actions) |
| File: Close Selected (alt), Import from Camera/Scanner, Insert Page from Scanner | nib | missing | Close Selected needs multi-container; import = infeasible (ImageCaptureCore) |
| Tools: Automatic Selection (800) | nib | absent | remaining (no Tool case) |
| Markup bar: shape-style/border/fill/text-style popovers | AKToolbar ivars | inline popups and wells | remaining |
| Info.plist: Editor for PDF/jpeg/png/tiff/..., Viewer for raw etc., Folder viewer, QuickLook/C3D/Hydra viewers | document-types.json | roles already mirrored; folder + 3D not | remaining/infeasible |
| Menu title "Preferences…" (macOS 11 nib) | nib | "Settings…" | kept: matches current macOS |

## Wave 2: grouped open (one window, several documents)

Files: DocumentController.swift (PreviewDocumentController, shared controller created first in main.swift), DocumentWindowController (members, switchTo, removeMember), Sidebar (header + thumbnail rows per member), MainMenu, AppDelegate (application(_:open:), SnapshotRun `--group`, `sidebarRow:<n>`).

| Behaviour | Evidence | Status | Verified |
|---|---|---|---|
| Open panel multi-select and Finder/Dock multi-open go through `openGroup`; pref "Open each file in its own window" (PVImageOpensNewWindowPerDocument) bypasses it | PVDocumentController, PVDocumentOpeningContext | done | snapshot `--group` (open panel / Finder path not exercised) |
| One window per group, sidebar lists each document (name header + page/frame thumbnails), subtitle "%@ documents, %@ total pages" | windowSubtitleForDocument | done | snapshot: image+image, image+PDF, 3 images; screenshot read |
| Click thumbnail of another member switches member then goes to the page | containers array controller | done | `sidebarRow:4` -> current 1, page 1 |
| Switching rebuilds content (cached per member), re-targets `document` (Save/Undo/Revert), title, toolbar tool reset on image<->PDF | | done | undo after switch hit the current member only (`undo=` per member in output) |
| Go: Previous/Next Document (alt-PgUp/PgDn), Previous/Next Item (alt-Up/Down, crosses documents) | nib | done | goToPreviousDocument/goToPreviousItem actions |
| File > Close Selected (alt, cmd-shift-W): closes current member, neighbour shown, last member closes window; closing the window closes all members (asks each about unsaved changes) | nib | done (window-close prompt flow not run) | closeSelected action |
| View: Actual Size on All, Zoom All to Fit/In/Out | validateMenuItem strings | done: current member now, others applied when next shown | zoomAll* actions run, effect not measured per member |
| Edit > Duplicate (`duplicate:`), Copy Link (`copyLink:`) wired | MarkupPDFView | done (menu items only) | build |
| Tools: Lasso Selection, Smart Lasso (image only) | lead request | done | build |

Notes: AppKit offers non-dash argv words to the delegate; in snapshot mode `--group` must come last (before it AppKit tried to open the `--do` words as files). Adding a window controller to a later document detaches it from the previous one, so only the current member lists the controller in `windowControllers`; `show` re-adds on switch. Remaining: window-close save prompts, open panel, Finder open untested; PDF-first group crashes in MarkupBar.refresh (selectionButton empty menu, MarkupBar.swift:147, also crashes a single PDF window; not my file).
