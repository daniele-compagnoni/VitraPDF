# Roadmap

Each phase ends with a working app, passing tests, and a commit tagged `phase-N`. Smaller commits inside a phase are welcome. Sizes are relative: S, M, L, XL.

A phase is **done** when its checks pass, you have tried it yourself, and these docs are updated.

---

## Phase 0: Setup (S)
1. Install Git, .NET 10 SDK and Visual Studio 2026 Community with the WinUI and C++ desktop workloads. Enable Developer Mode.
2. `git init` in this folder; set the author name and a GitHub `noreply` email.
3. Add `.gitignore`, `.editorconfig`, central package versions.
4. Create the solution and empty projects.
5. Add a build-and-test script.

**Done when:** an empty window builds and runs from a clean clone.
**Commit:** `chore: plans and solution skeleton`

## Phase 1: Prove the risky parts (M)
Small throwaway experiments, before any real code depends on them.
1. PDFium: render a large PDF in a worker process and pass bitmaps through shared memory.
2. qpdf: merge, rotate, edit metadata and outline through the C API.
3. Desk: 200 draggable cards with rubber-band selection; drag one out to Explorer.
4. Signing: add a certificate signature by incremental update and verify it elsewhere. Compare writing our own with SimpleSign and miPDFlib.
5. NativeAOT: build a WinUI window with the chosen libraries.

**Done when:** each question has a written yes or no and numbers, in `docs/spikes.md`.
**Commit:** `spike: validate engines, canvas, signing and AOT`

## Phase 2: Shell and theme (M)
1. Window with Mica, custom title bar, tabs and navigation rail.
2. Paper & Ink tokens for light, dark and high contrast.
3. Settings page and storage.
4. Single instance, open from command line and from Explorer.
5. Strings in resource files from the start.
6. Logging and a friendly crash screen.

**Done when:** themes switch live and double-clicking a PDF opens a tab.
**Commit:** `feat: app shell and design system`

## Phase 3: Engine and viewing (L)
1. PDFium bindings and RenderHost pool.
2. Tile rendering, priority queue, caches.
3. Continuous and single-page layouts, zoom, scrolling.
4. Thumbnails, password prompt, file-changed detection.
5. First benchmarks against the speed targets.

**Done when:** a 1,000-page file scrolls smoothly and opening targets are met.
**Commit:** `feat: rendering engine and viewer`

## Phase 4: Reading (L)
1. Search, text selection, links, back and forward.
2. Outline panel, two-page and book layouts, rotate view.
3. Remember position, session restore, Home with Continue reading.
4. Personal bookmarks (database starts here).
5. Printing, full screen, night and sepia.

**Done when:** you can use it as your daily reader.
**Commit:** `feat: reading experience`

## Phase 5: Editing and metadata (L)
1. qpdf bindings, operation list, undo and redo, safe save.
2. Rotate, reorder, delete, duplicate, extract, insert pages.
3. Full metadata inspector with XMP editor.
4. Outline editing, attachments, page labels.
5. Password and permissions.

**Done when:** round-trip tests pass and outputs open correctly in Edge and one other reader.
**Commit:** `feat: page editing and metadata`

## Phase 6: The Desk (XL)
1. Endless canvas with pan and zoom.
2. Document, stack and page cards.
3. Selection, moving, grouping, aligning, undo.
4. Drag in from Explorer and tabs; drag out to both.
5. Several saved desks.

**Done when:** handling 200 cards feels like a desktop.
**Commit:** `feat: desk canvas`

## Phase 7: Zones and actions (XL)
1. Zone framework and membership rules.
2. Merge zone and Merge panel, including ranges, interleave and outline options.
3. Result cards and the private workspace.
4. Split, Transform and Out tray.
5. Recipes.

**Done when:** merge a set, adjust ranges, save and reopen the result without leaving the Desk.
**Commit:** `feat: desk zones, merge, split, transform`

## Phase 8: Library (L)
1. Watched folders and background indexing.
2. Tags, collections, reading status.
3. Full-text search, smart collections.
4. Duplicates, rename by pattern, relinking.
5. Command palette.

**Done when:** you find any document by a phrase inside it.
**Commit:** `feat: library and search`

## Phase 9: Annotations and forms (L)
1. Markup, notes, ink with pen, shapes, text, stamps.
2. Annotation list and editing.
3. Form filling and flattening.

**Done when:** annotations show correctly in other readers.
**Commit:** `feat: annotations and forms`

## Phase 10: Signing (L)
1. Signature creator and placement.
2. Certificate signing from the Windows store and `.pfx`.
3. Verification panel and warnings before breaking a signature.
4. Optional timestamp server.

**Done when:** signatures verify elsewhere and tampering is detected.
**Commit:** `feat: visual and certificate signing`

## Phase 11: Windows integration and extras (M)
1. MSIX package, file association, jump list.
2. Explorer context menu, Share, notifications.
3. Compression, image export, page numbers and watermarks, crop.

**Done when:** it installs, integrates and uninstalls cleanly.
**Commit:** `feat: windows integration and tools`

## Phase 12: Hardening (M)
1. Meet every speed target; profile memory and startup.
2. Accessibility pass: keyboard, Narrator, contrast, text scaling.
3. Run the awkward-PDF corpus and fuzz the file handling.
4. Test install, update and uninstall on a clean machine.
5. Fix the bug list from your daily use.
6. Run render workers with restricted rights.

**Done when:** no known crash or data-loss bug.
**Commit:** `perf: hardening for 1.0`

## Phase 13: Publication (M)
1. Remove spikes, dead code, debug output and local paths.
2. Check the whole history for personal files, paths, email addresses and secrets.
3. `LICENSE` (MIT proposed) and `THIRD-PARTY-NOTICES`.
4. Public `README` with screenshots, features, install and build steps; `CHANGELOG`; short contributing and security notes.
5. Trademark and name check for "VitraPDF".
6. CI that builds, tests and attaches installers and checksums to a GitHub Release.
7. Choose code signing and distribution: Microsoft Store, `winget`, GitHub Releases.

**Done when:** a stranger can download, install and run it from the README.
**Commit:** `release: 1.0.0`, tag `v1.0.0`

---

## Release 1.1: keeping your place, and learning the app

Done, tag `v1.1.0`. What it added is in `CHANGELOG.md`:
1. Notices that close by themselves, page arrows and seamless page turning in every layout.
2. Smart bookmarks and a Where you left off entry; pictures in sticky notes.
3. The Desk: drop one card on another to combine them, and draw a rectangle to make a zone.
4. A searchable guide (F1), a nine-step tour over a practice document, and a one-time introduction on Home.
5. A review of design, colour and accessibility (`02-design.md`, section 7).

## Later ideas
OCR, true redaction, long-term signature validation and e-ID, document comparison, automation from watched folders, ARM64 build, local AI summaries.

## Suggested pause points
- After **Phase 4** you have a daily reader.
- After **Phase 7** you have the feature that sets it apart.
- After **Phase 10** the feature set is complete.
