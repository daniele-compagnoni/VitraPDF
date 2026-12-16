# Architecture

## 1. Stack

| Area | Choice | Why |
|---|---|---|
| Language and runtime | C# on **.NET 10 (LTS)** | Fast, maintainable, long support |
| UI | **WinUI 3**, Windows App SDK (2.7.2 when planned) | The native Windows 11 UI framework |
| MVVM | CommunityToolkit.Mvvm and Windows Community Toolkit | Source generators, ready settings controls |
| Canvas drawing | XAML plus Composition layer (Win2D not needed, see [spikes](spikes.md)) | GPU-accelerated dragging and zooming |
| Rendering, text, search, forms, annotations | **PDFium** (`bblanchon.PDFium.Win32`), build without V8 | The engine used by Chrome; permissive licence |
| Structure: merge, split, rotate, metadata, outline, encryption | **qpdf** native library via P/Invoke | Lossless page operations, full object access |
| Certificate signing | .NET `SignedCms` + `X509Store`, plus an incremental-update writer | No copyleft dependency |
| Database | SQLite with FTS5 (`Microsoft.Data.Sqlite`) | Local, fast full-text search |
| Logging | Serilog, local files only | Diagnosing problems without telemetry |
| Tests | xUnit, BenchmarkDotNet, UI automation smoke tests | |
| Packaging | MSIX, plus a portable or installer build for GitHub | Clean install and file associations |
| Publishing model | NativeAOT | Startup time and size; passed in Phase 1 |

Pin exact versions when Phase 0 starts.

**Avoided on purpose:** iText and MuPDF (AGPL, which would force this project's licence), and paid SDKs.

## 2. Solution layout

```
VitraPDF/
  src/
    VitraPdf.App/            WinUI 3: views, view models, shell integration
    VitraPdf.Desk/           Desk model and canvas, zones, recipes
    VitraPdf.Core/           Domain types, operations, undo (no UI, no native code)
    VitraPdf.Pdfium/         PDFium bindings
    VitraPdf.Qpdf/           qpdf bindings
    VitraPdf.RenderHost/     Worker process for rendering
    VitraPdf.Signing/        Signature creation and checking
    VitraPdf.Library/        SQLite, indexing, folder watching
    VitraPdf.ShellExtension/ Explorer context menu
  tests/
  docs/
  assets/
```

Dependencies point inward to `Core`, so engines can be replaced and logic tested without a window.

## 3. How it stays fast and safe

**PDFium is not thread-safe**, even across different documents. So:

- Rendering runs in a small pool of **worker processes**, which gives real parallelism for thumbnails, search and the visible page. A worker is the app's own program started with `--render-worker`; the code is in `VitraPdf.RenderHost`.
- Bitmaps return through **shared memory**, without copying through a pipe.
- A malformed PDF can crash only a worker. It restarts and the app stays open.
- PDF JavaScript is never executed.
- Render workers and the workers that only read a document's details give up their rights before they read a file (`Sandbox`): low integrity, so they cannot change the user's files or settings, no privileges, no child processes, no injected extensions and, in the native build, no new code. They can still read files. The print worker keeps its rights, which the spooler needs. The app checks the lengths in what a worker answers before acting on them.
- A worker that exceeds its memory budget reopens its document. Error reporting is off in workers and every request has a timeout.
- The pool starts with one, grows to three when work waits, and lets the extra ones exit when idle.
- A worker holds a file open only while reading it, so other programs can save over it.
- qpdf also runs outside the app process: it reads untrusted files, and large merges need hundreds of MB. Each save and each reading of a document's details is a short-lived worker (`--edit-worker`, `--inspect-worker`).

**Rendering pipeline**

- Priority queue: visible tiles, then neighbouring pages, then thumbnails. Stale requests are cancelled.
- Large zoom levels render in tiles.
- A low-resolution image appears first and is replaced by the sharp one.
- Memory cache with a fixed budget. The library keeps a small cover of each document in its database; other thumbnails are not cached on disk.
- The ScrollViewer does scrolling and pinch zoom on the compositor; the app only decides which pages to draw.
- A running render is not interrupted; only waiting ones are cancelled.
- Printing uses a worker of its own, one request per page, drawn through GDI from a separate copy of the document (form fields and comments are flattened into that copy). A document whose author forbids printing is not printed.

**Desk movement**: while cards or the view move, the compositor drives them from one shared value, and final positions are written back when the gesture ends. Setting positions from the UI thread every frame is too slow.

**Startup**: the window and first page do not wait for the indexer or Desk. The library is opened on another thread while the window is built, because the last tabs are read from it.

**Indexing** runs on one low-priority thread with a worker process of its own, starts a few seconds after the window, and pauses on battery saver. Folders are watched and also scanned every 15 minutes. Files that are only in the cloud are listed but not read, so nothing is downloaded. Password-protected files are listed but their words are not kept. Words split by a space-free script, such as Chinese, are only found as whole runs.

## 4. Documents and saving

- Edits are a list of **operations** on an unchanged source. This gives undo and redo, and fast previews.
- Saving writes a temporary file, reopens it to check it, flushes it to disk, then replaces the target in one step. Other writes over a file the user picked (copies, exports, attachments) go through `SafeFile`, which does the same.
- Editing one document changes it in place, which keeps tags, page labels, named destinations, attachments, metadata and restrictions. Only merge, extract and split build new files, and they rebuild the outline, links and form fields.
- Deleting a page also erases its object and tidies the bookmarks and links that pointed to it.
- A file that qpdf has to repair is never overwritten: a damaged file can appear to recover as blank pages. qpdf reads objects as it needs them, so this is checked again after writing. Nor is a file in which qpdf and PDFium count different numbers of pages.
- Restrictions on a source file are never dropped silently.
- An optional backup of the original is kept when overwriting.
- Signed documents are only ever changed by **incremental update**. qpdf rewrites whole files, so it is not used on them without a clear warning.
- Changes made by another program are detected before saving.

**Annotations and form values** are edits like any other: described in memory, undone and redone, written by qpdf on save.

- Every annotation VitraPDF writes carries its own appearance, so other readers draw it as it was made. Sticky notes are the exception: each reader draws its own icon.
- A page that differs from its file is drawn from a one-page preview, written by qpdf and rendered by PDFium like any page. What is on screen is what will be saved.
- Annotations from other programs are listed and can be deleted; notes, shapes, ink and text can also be moved. Their look is redrawn only if changed.
- Form fields are filled on the page. Flattening draws annotations and values into the pages and always makes a new copy.

**Signatures**

- A certificate signature is added by incremental update, in two halves. A worker (`--sign-worker`) reads the file with qpdf and appends the new objects with room for the signature. The app then fills that room in with `SignedCms`, so private keys and `.pfx` passwords never reach a process that parses the file.
- In an encrypted file the appended strings and streams are encrypted with the file's own key, which qpdf does not hand out; `PdfEncryption` derives it from the password (revisions 2 to 6).
- Signing always writes a new file, which is checked before it is put in place.
- Checking: the worker lists the signature dictionaries, and `Verifier` checks them against the file's bytes in the app. The part a byte range leaves out must be exactly that signature.
- Save As of a signed document with nothing changed copies its bytes, since rewriting would break its signatures.
- A visual signature is an ordinary stamp annotation holding a picture with a transparency mask. It is edited, previewed and flattened like any annotation and proves nothing by itself.

**Finished copies**

- Cropping, page numbers, headers, footers, watermarks and reducing the size never change the open document. They write a copy, as flattening does, and open it.
- They are one optional step (`Finish`) at the end of the ordinary edit job, so the Reader and the Desk's Transform zone share them and they run in the edit worker.
- Text is drawn in a form XObject whose coordinates are the page as it is shown, so rotated and already cropped pages need no special cases.
- Reducing the size packs objects and re-encodes large pictures with the JPEG codec that is part of Windows (`PictureShrinker`). Masks, CMYK and other unusual pictures are left as they are, and a picture is only replaced if it gets clearly smaller.

Desk results are real files in a private workspace folder (`results` in the data folder), which is why they can be dragged straight into Explorer. Unsaved results survive a restart; one that no desk shows any more is removed after 14 days, unless a desk cannot be read or the database was found damaged.

Merge and split start from an empty document and insert the inputs into it, using the same code as page editing. Restrictions of an encrypted input are put on the result.

## 5. App shell

- A second copy of the app hands its files to the first over a named pipe, limited to the current user, and exits before loading any UI.
- UI errors go to one guard, which logs them and offers to carry on. **Queue UI work with `App.Post`, not `TryEnqueue`:** an error in a bare queued callback ends the process with no log. A custom synchronisation context does the same for code after `await`.
- Logs never contain file names or paths.
- The app never makes itself the default reader. The unpackaged build offers a per-user "Open with" registration; the MSIX package registers itself.
- Publishing an unpackaged WinUI app leaves out its compiled XAML and resource index; the app project copies them.
- **Native build trap:** an element declared only in XAML can come back to code as its base type (a `Border` as `FrameworkElement`), so type checks fail silently. Code that needs an element in an item template uses a class of its own. Test with the published build.
- `VITRAPDF_DATA` moves the data folder, so tests do not touch real settings. `VITRAPDF_PRINT_TO` sends print jobs into a file, for testing. In debug builds, `VITRAPDF_CRASH_TEST` = `event`, `async` or `queued` shows the crash screen.

## 6. Windows integration

`tools\package.ps1` builds the MSIX from the same native build, plus `assets\msix`.

| Feature | How | Needs the package |
|---|---|---|
| Open PDFs, choose as default | File type association | No (per-user registration otherwise) |
| Right-click: Open, Add to Desk, Merge | `VitraPdf.ShellExtension`, a NativeAOT DLL with three `IExplorerCommand` classes. It only starts the app with `--desk`, `--merge` or nothing, and the file names | Yes |
| Share a document | `DataTransferManager` for the window | No |
| Receive a shared PDF | Share target; the file is copied to `received` in the data folder, then opened | Yes |
| Recent files on the taskbar button | `JumpList`, rebuilt from the history, and empty when no history is kept | Yes |
| "Your copy is ready" | Toast, only for jobs over 5 seconds and only while another app is in front | Yes |

Requests from Explorer reach a running copy over the same named pipe as files to open (`LaunchRequest`).

## 7. Data

Stored under `%LOCALAPPDATA%\VitraPDF` (packaged builds use the package's equivalent).

| Table | Holds |
|---|---|
| documents | path, content fingerprint, page count, last opened (built) |
| reading_state | page, position on it, zoom, fit, layout, rotation (built) |
| bookmarks | personal bookmarks (built) |
| session | the tabs to reopen (built) |
| folders | watched folders (built) |
| tags, collections | organisation; a collection with a saved query is a smart one (built) |
| pages, page_search (FTS5) | the words of each page and their index (built) |
| covers | a small picture of each first page, compressed (built) |
| renames | the last renaming, so it can be undone (built) |
| desks | Each desk's name, view, cards and zones as JSON |
| recipes | Saved merge, split and transform settings. Never passwords |
| signatures | saved signature appearances, encrypted with Windows DPAPI (built) |

A document is known by its path. A renamed or moved file is recognised by a fingerprint of its content (length and both ends), so it keeps its place and bookmarks. Clearing the history keeps bookmarks. Private keys stay in the Windows certificate store and `.pfx` passwords are never saved.

Settings and library can be exported and imported as a backup (not built yet).

## 8. Testing

- `tools/fuzz` runs a folder of awkward PDFs, or random damage done to them, through the workers of the native build, and checks that every file saved in place still looks the same. Run it before a release; how is at the top of its `Program.cs`. Personal documents never go into the repository.
- Round-trip tests: after every operation, reopen the output and check pages, text and metadata.
- Signatures are checked in at least one other PDF reader.
- Benchmarks for every speed target, with results recorded per phase.
