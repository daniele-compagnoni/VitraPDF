# VitraPDF

*vitrum* (Latin): glass.

A personal, native Windows 11 PDF reader, manager and editor, with a free-form **Desk** for merging, splitting and mixing many PDFs.

**Status:** Phase 12 done: hardening for 1.0, with render workers that run with restricted rights, safer saving, pages that screen readers can read, and the speed targets measured again. Before it, an MSIX package with Explorer right-click entries, Share, taskbar recents and notifications; cropping, page numbers, headers, footers and watermarks; reducing file size; exporting pages as images or text. Before it, visual signatures (drawn, typed or from a picture), certificate signatures from Windows or a `.pfx` file with an optional timestamp, and checking the signatures a file carries. Before it, annotations (highlight, underline, strikethrough, notes, pen, shapes, text, stamps) with a Notes list, form filling and flattening, and a Library of watched folders and added files, read in the background and searched by the words inside them, with favourites, reading status, tags, collections and saved searches, duplicates, renaming by pattern with undo, relinking, and a command palette (Ctrl+K). Editing works too: rotating, reordering, deleting, duplicating, extracting and inserting pages with undo; document information and XMP; outline editing, attachments and page labels; passwords and permissions ([measurements](docs/benchmarks.md)). It reads as before: search, outline, bookmarks, printing and more. The Desk has its canvas: documents as cards to move, stack, spread into pages and drag in and out, on several saved desks. Its zones merge, split and change documents, and an out tray saves them to a folder.

## Build

Needs Windows 11, the .NET 10 SDK and Visual Studio 2026 with the WinUI and C++ desktop workloads.

```powershell
.\build.ps1          # build and test
.\build.ps1 -Run     # build, test and start the app
.\build.ps1 -Publish # also make the native build in artifacts\publish
.\tools\package.ps1  # make the MSIX package; add -Install to try it, -Uninstall to remove it
```

If Windows blocks the script, run `powershell -ExecutionPolicy Bypass -File .\build.ps1`.

## The plan

| Document | What it answers |
|---|---|
| [Product specification](docs/01-product-spec.md) | What the app does |
| [Design](docs/02-design.md) | How it looks and behaves |
| [Architecture](docs/03-architecture.md) | Tech stack and structure |
| [Roadmap](docs/04-roadmap.md) | Build phases, step by step |
| [Decisions and risks](docs/05-decisions-and-risks.md) | What is settled, open or risky |
| [Measurements](docs/benchmarks.md) | How fast it is, against the targets |

## Principles

1. **Fast first.** Speed targets are written down and measured in every phase.
2. **Native.** Windows 11 controls, materials, shortcuts and shell integration.
3. **Your files are safe.** Originals change only when you explicitly save over them.
4. **Offline and private.** No account, no telemetry, no cloud dependency.
5. **Standard PDFs.** What VitraPDF writes into a file works in other readers.
