# Sidebar: Preview 1069.7.1 vs OpenPreview (Sidebar.swift)

Evidence = ObjC method (consts.py on disasm.ann.txt) or loctable string. Snapshot-checked unless noted.

| Preview behavior | Evidence | Ours before | Status |
|---|---|---|---|
| Highlights and Notes lists only text-markup + note annotations | -[PVAnnotationsSidebarController _updateFlattenedAnnotationsArray] (isTextMarkupOrNoteAnnotation) | every non-Widget/Link/Popup annotation (shapes too) | fixed |
| Row = author, page label, marked text (textMarkupString), note contents, colour line | _populateCellView:withAnnotation: | one title line + "Page N . type . author" | fixed |
| Sorted by page then position | _updateFlattenedArrangedAnnotationsArray (sortedArrayUsingDescriptors) | page order only | fixed |
| Delete removes annotation | deleteItemsAtIndexes:, PVTableViewDeletionDelegate | none | fixed (key path not exercised in snapshot) |
| Note content limited to N lines | PVSidebarAnnotationsParams.loctable ("lines of note content", "Showing all note content") | n/a | fixed with fixed 3 lines; options popover remaining |
| Annotation list filtered by search text | setSearchStrings:, filteredArrayWithBlock | none | remaining |
| Bookmarks: page number/label + page text summary (collapsed whitespace, <=128 chars, "No Content") | _pageSummaryForBookmark:, _populateCellView:withBookmark: (pageLabel/displaysPageLabels), 3 lines max | "Page N" + 60 chars | fixed |
| Bookmark delete (key and row action) | _deleteRow:, tableView:rowActionsForRow:edge: | none | fixed key + menu; swipe action infeasible/skipped |
| Section headers "Bookmarks", "Highlights and Notes" (title case) | tableView:viewForTableColumn:row: setTitle: @"Bookmarks" | UPPERCASE headers, also on outline | fixed; outline/thumbs have none |
| Search: one row per page titled "Page <label>", match count, context with terms bold, page order | textSearchQueryDidFindResults: (@"Page %@", matchCount), SearchResultsPageItemView.loctable ("00 matches", 3 lines of context) | one row per match, no count | fixed |
| Click result: go to page, highlight all matches, select first | highlightSearchResultMatches:andSelectFirst: | selects clicked match | fixed (first match; page highlights already global) |
| Zero results text "No Results Found" | strings.txt, _zeroResultsText | "SEARCH: NO RESULTS" | fixed |
| Search groups by outline section path / group per container; sort order relevance vs sequential (PVPDFSearchResultsOrder2) | _sequentialGroupComparator, _relevanceOrderComparator, SearchResultsSectionItemView | flat | remaining (section grouping, sort toggle) |
| Outline: selection follows current page; selecting row navigates; labels flatten newlines; 11 pt | outlineViewSelectionDidChange:, outlineViewItemDidExpand:, objectValueForTableColumn (newline->" "), _setupOutlineViewIfNecessary (font 11) | no sync, click only | fixed |
| Thumbnails: Cmd-C copies selected pages (PDF + TIFF), Cmd-V pastes after selection | copyCurrentSelectionToPasteboard:, paste, canPaste | none | fixed (sidebar copy:/paste:; needs thumbnails focused) |
| Drop PDF page data from another window | insertWithPasteboard:draggingBetweenWindows:..., _generateDraggingDataForItem | only internal reorder + files | fixed (copy); cross-window move remaining |
| Context menu on thumbnails | PVSidebarContextMenus.loctable (Delete, ...) | none | fixed (Delete); Export As/Sort By belong to multi-document sidebar: infeasible here |
| Thumbnail collection view: contact-sheet zoom, magnify/rotate gestures, expand/collapse groups, double-click, Enter | zoomContactSheetIn/Out, thumbnailRotate*, mouseWasDoubleClicked | table view | remaining |
| Cut-less delete/paste validation | canDeleteCurrentSelection, canPaste | always enabled | fixed (validateMenuItem) |
