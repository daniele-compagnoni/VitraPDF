# Design: Paper & Ink

Windows 11 in structure, warm paper in surface, deep ink as the accent. Glass (*vitrum*) appears as Mica and Acrylic in the window frame, never behind text you need to read.

## 1. Colour

| Role | Light | Dark |
|---|---|---|
| Window chrome | Mica | Mica |
| Desk / canvas | `#F3F0E9` | `#1C1B19` |
| Panels and cards | `#FBF9F4` | `#262421` |
| Primary text | `#1F1D1A` | `#ECE8DF` |
| Secondary text | `#6B655C` | `#A8A196` |
| Ink accent | `#2F4B8F` | `#8FA8E8` |
| Unsaved | `#8A5E0F` | `#E0B35A` |
| Success | `#2E6B47` | `#7FC29B` |
| Danger | `#A6362F` | `#EE8A80` |

- Document pages keep their true colours unless you choose sepia or night.
- A setting switches the accent to your Windows accent colour.
- High-contrast themes override all of the above with system colours.
- Colour never carries meaning alone: unsaved cards also have a dot and a label.
- Text colours keep 4.5:1 contrast on the desk and on panels; a test checks this. The first light "unsaved" amber, `#9A6A12`, reached only 4.15:1 on the desk and was darkened.

## 2. Type, shape, motion

- **Text**: Segoe UI Variable. **Icons**: Segoe Fluent Icons. **Numbers in lists**: tabular figures.
- **Wordmark**: a serif, used only in the logo and empty states. Choose an open-licensed font.
- **Spacing**: 4 px grid. **Corners**: 8 px for cards and panels, 4 px for small controls.
- **Motion**: 150 to 250 ms, ease-out. Cards lift with a soft shadow when picked up and settle when dropped. All of it respects the Windows "animation effects" setting.
- **Icon**: a translucent ink-blue page with one corner folded like a pane of glass. Needs light, dark and small (16 px) versions.

## 3. Window layout

The title bar holds the tabs. A slim rail on the left switches between Home, Library, Desk and Settings.

### Reader
```
+------------------------------------------------------------------+
| V  [ thesis.pdf x ][ invoice.pdf x ] +                   _  []  X |
+---+--------------------------------------------------------------+
|   |  Pages 12/240   -  125%  +   Fit    Search   Annotate  Sign  |
| H +-----------+----------------------------------+---------------+
| L | Thumbs    |                                  | Inspector     |
| D | Outline   |        +------------------+      |  Info         |
|   | Bookmarks |        |                  |      |  Metadata     |
|   | Notes     |        |       page       |      |  Signatures   |
| S |           |        +------------------+      |               |
+---+-----------+----------------------------------+---------------+
```
Both side panels hide with one key. In focus mode only the page remains.

### Desk
```
+---+--------------------------------------------------------------+
|   | Desk: "Tax 2026"  v    Add files   Arrange   Undo Redo  100% |
| H +------------------------------------------+-------------------+
| L |  [doc]  [doc]      +== MERGE ==========+ | Merge panel       |
| D |        [stack]     | 1[doc] 2[doc] 3[doc]| 1 a.pdf  1-end    |
|   |                    +===================+ | 2 b.pdf  2-5      |
|   |   +== SPLIT ==+          [result *]      | 3 c.pdf  odd      |
|   |   +===========+      +== OUT TRAY =====+ | Name: ...         |
| S |                      | -> D:\Exports   | | [     Merge     ] |
+---+----------------------+-----------------+-+-------------------+
```
`*` marks an unsaved result. The panel follows the active zone.

### Home
Continue reading (large cards with progress), recent files, favourites, recent desks, and a drop target to open anything.

## 4. Interaction rules

- Every drag shows what will happen before you let go: *Merge here*, *Save to Exports*, *Open in new tab*.
- Every destructive action can be undone, or asks first when it cannot.
- Long tasks show progress, can be cancelled, and never freeze the window.
- Empty states say what to do next.
- Everything works with the keyboard alone and with a screen reader, including moving cards between zones.

## 5. Shortcuts

| Keys | Action |
|---|---|
| Ctrl+O / Ctrl+S / Ctrl+Shift+S | Open / save / save as |
| Ctrl+F / Ctrl+G | Search / go to page |
| Ctrl+D | Add bookmark |
| Ctrl+R / Ctrl+Shift+R | Rotate right / left |
| Ctrl+Z / Ctrl+Y | Undo / redo |
| Ctrl+Tab | Next tab |
| Ctrl+K | Command palette: any action or file by name |
| F4 / F9 | Left panel / inspector |
| F11 | Full screen |

## 6. Settings

A standard Windows 11 settings page with cards: appearance, reading defaults, library folders, Desk behaviour, signatures and certificates, shortcuts, privacy (history, clear data), about and licences.
