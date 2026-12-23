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
| F1 | The guide |
| F4 / F9 | Left panel / inspector |
| F11 | Full screen |

## 6. Settings

A standard Windows 11 settings page with cards: appearance, reading defaults, library folders, Desk behaviour, signatures and certificates, shortcuts, privacy (history, clear data), about and licences.

## 7. Design, colour and accessibility review (release 1.1)

A review of the whole app against sections 1 to 4 was carried out before 1.1. It looked at the colour palette, every control for an accessible name, the way code gives colours to controls, keyboard use, and the new Guide, tour and Desk zone-drawing menu.

**What was checked**
- The palette keeps its contrast tests (4.5:1 for text on the desk and on panels). No new colours were added in 1.1: the Guide, tour, home note and zone menu use theme resources only.
- All controls written in XAML have names for screen readers. The controls made in code (form fields, outline chevrons, zone buttons, page ranges, the XML box) were read through and have names as well.
- Headings in the Guide are marked as headings, and each Try it button says which topic it belongs to.
- The tour never traps the keyboard: every step has Next and Skip the tour, and Esc ends it.

**What was fixed**
- *Wrong colours when the app theme differs from Windows.* Brushes read in code from the application's resources follow the Windows theme, not the Light or Dark theme chosen in Settings, so with, for example, Dark chosen on a light Windows, some text could be dark on dark. The Guide, the Inspector's quiet text, the page-numbers dialog's error text and the Desk's drop-to-combine ring and chip now take their colours from styles with theme resources, which follow the chosen theme and high contrast.
- The tip on the home page used the tertiary text colour, which is too faint on the cream desk. It now uses the secondary one.
- Tour notes were placed from stale positions and did not move when the window was resized. They are now placed after layout and follow resizes.

**Not done, and why**
- A Narrator listening pass and a pass in the Windows high-contrast themes were not run. They need a person at the screen; the styles above are written to support them.
- The page-colour brushes that mark search hits, selections and form fields sit on the page, which is white by design, so they are the same in every theme. They stay as they are.
- The signature maker's frame (on white paper) and the crop frame (over a dimmed picture) still use the application's accent and card stroke. They keep enough contrast in both themes and were left alone.
