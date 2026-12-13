# Product specification

VitraPDF has three spaces that share one engine:

- **Reader**: open, read, annotate, edit and sign one document per tab.
- **Library**: find and organise everything you have.
- **Desk**: combine and take apart many documents visually.

Priority: **M** = must have for 1.0, **S** = should have, **L** = later.

## 1. Reader

### Viewing
| Feature | P |
|---|---|
| Tabs, tear-off into new windows, restore last session | M |
| Continuous, single page, two-page and book layouts | M |
| Fit width, fit page, actual size, smooth pinch and Ctrl+wheel zoom | M |
| Thumbnails, outline, bookmarks and annotations side panel | M |
| Text search with highlighted results and a result list | M |
| Text selection and copy, clickable links, back/forward history | M |
| Password-protected files | M |
| Full screen, presentation and focus modes | S |
| Page colour modes: original, sepia, night | S |
| Split view: two places in one file, or two files side by side | S |
| Snapshot a region to the clipboard | S |
| Printing with page ranges, scaling and preview | M |

### Keeping your place
- Saves page, scroll offset, zoom, rotation and layout per document, automatically.
- Recognises a document after it is renamed or moved.
- Home screen shows **Continue reading** with progress.
- Optional reading history and time spent (S), which can be switched off and cleared.

### Bookmarks
Two kinds, shown together and clearly marked:

- **Personal bookmarks**: stored in VitraPDF only, never touch the file. Name, colour, note. One key to add (Ctrl+D). (M)
- **Document outline**: stored inside the PDF. Add, rename, reorder, nest, delete. (M)
- Turn personal bookmarks into outline entries, and import outline entries as personal ones. (S)

## 2. Editing one document

| Feature | P |
|---|---|
| Rotate pages: one, selection, or all; view-only or saved | M |
| Reorder, delete, duplicate, extract pages by dragging thumbnails | M |
| Insert pages from another PDF, an image or a blank page | M |
| Crop pages | S |
| Page numbers, headers, footers, watermarks | S |
| Highlight, underline, strikethrough, sticky notes, freehand ink (pen with pressure), shapes, text boxes, stamps | M |
| Fill forms (AcroForm) and save or flatten | M |
| Flatten annotations | S |
| Add or remove password and permissions (with the owner password) | M |
| Reduce file size, with a before/after preview | S |
| Redaction that really removes the content underneath | L |
| OCR to make scans searchable | L |
| Export pages as images, export text | S |
| Undo and redo for every edit | M |

Not planned: rewriting and reflowing existing body text, and XFA forms. Both are very large problems with poor results.

## 3. Metadata

Read and change everything a single PDF carries:

- **Standard fields**: title, author, subject, keywords, creator, producer, creation and modification dates.
- **Custom fields**: add, edit and remove any key.
- **XMP**: friendly form plus a raw XML editor with validation.
- **Sync**: keep standard fields and XMP consistent, and warn when a file already disagrees.
- **Technical panel (read only)**: PDF version, page sizes, fonts, encryption, permissions, signatures, linearisation, file hash.
- **Other content**: attachments, page labels, initial view settings, language.
- **Actions**: remove all metadata, apply a metadata template, edit many files at once (S).

## 4. Signing

| Feature | P |
|---|---|
| Create a visual signature: draw, type, or import an image; keep several | M |
| Place, resize, and reuse it on any page | M |
| Certificate signature using the Windows certificate store or a `.pfx` file | M |
| Visible or invisible certificate signature, with reason and location | M |
| Verify existing signatures and show clearly if the file changed afterwards | M |
| Trusted timestamp from a server you choose | S |
| Long-term validation, smart card and national e-ID | L |

VitraPDF warns before any action that would break an existing signature.

A certificate signature shows that a file has not changed since signing. Whether it is legally binding depends on the certificate and your jurisdiction.

## 5. Library (smart management)

| Feature | P |
|---|---|
| Watched folders and manually added files | M |
| Tags, collections, favourites, reading status (to read, reading, done) | M |
| Full-text search across the whole library | M |
| Smart collections: saved searches that update themselves | S |
| Duplicate and near-duplicate finder | S |
| Rename and move by pattern, e.g. `{author} - {title} ({year})`, with preview and undo | S |
| Suggest a title and tags from the content | L |
| Missing-file detection and relinking | M |

The library indexes files where they are. It never moves them unless you ask.

## 6. The Desk

An endless surface where PDFs are objects you can pick up, much like a real desktop.

### Objects
- **Document card**: first page preview, name, page count, size.
- **Stack**: a named group of cards that moves as one.
- **Page card**: a single page pulled out of a document.
- **Result card**: something an action produced. Marked *unsaved* until you save it.

### Direct manipulation
- Drag files in from Explorer, the library or an open tab.
- Rubber-band select on empty space; Ctrl and Shift to extend.
- Move, group, stack, align, auto-arrange, zoom and pan.
- Spread a document into its pages; drag pages between documents.
- Drop a card on a tab strip to open it in the Reader.
- Drag a card out to Explorer, email or another app.
- Right-click menu, keyboard shortcuts, undo and redo.
- Several named desks, restored exactly as you left them.

### Zones
| Zone | Behaviour |
|---|---|
| **Open desk** (everywhere else) | Neutral. Cards rest here and no action considers them. |
| **Merge** | Cards inside are included, in the order shown. Opens the Merge panel. |
| **Split** | By every N pages, page ranges, outline entries, file size, or odd/even. |
| **Transform** | Rotate, compress, protect, clear or set metadata, watermark, export to images. |
| **Out tray** | Linked to a real folder. Dropping a card here saves it. |

Zones can be moved, resized, collapsed and hidden. A card is in a zone only if its centre is inside it, and the zone outlines it so there is no doubt.

### Merge panel
- Ordered list of inputs, reorder by dragging.
- Page range for each file (`1-3, 7, 12-end`, `odd`, `even`, reverse), with page previews.
- Rotation per input.
- Interleave mode, for combining separately scanned fronts and backs.
- Outline: keep originals, one entry per file, or none.
- Output name (with patterns) and metadata.
- Extra steps: page numbers, compress, password.
- Live page count and preview of the result, then **Merge**.
- Save the whole setup as a **recipe** to run again. (S)

Results land next to the zone as unsaved cards. From there: save, drag to the Out tray, open in the Reader, or feed into another zone.

## 7. Windows integration

| Feature | P |
|---|---|
| Open `.pdf` files with VitraPDF, selectable as default in Windows Settings | M |
| Single instance: new files open as tabs | M |
| Light, dark and high-contrast themes following Windows | M |
| Recent files and jump list | M |
| Explorer right-click: **Open**, **Add to Desk**, **Merge with VitraPDF** | S |
| Windows Share, both sending and receiving | S |
| Notifications when a long task finishes | S |
| Snap layouts, multi-monitor and per-monitor scaling, touch and pen | M |

## 8. Speed targets

Measured on your PC with a release build. They are targets to check against, adjusted only deliberately.

| Action | Target |
|---|---|
| Cold start to first visible page, typical document | under 1 s |
| Open while already running | under 200 ms |
| Page turn or jump to a cached page | under 16 ms |
| Scrolling and Desk dragging | matches display refresh rate, no visible stutter |
| First results of a search in a 1,000-page file | under 1 s |
| Merge 20 files, 1,000 pages in total | under 3 s |
| Desk with 200 cards | stays fluid |
| Memory with one typical document | under 250 MB |
