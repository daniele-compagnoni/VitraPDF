# Phase 1 spikes

Throwaway experiments that answer one question each. The code was removed before 1.0; to run it, check out the `phase-1` tag (`git checkout phase-1`).

| # | Question | Answer |
|---|---|---|
| 1 | Can PDFium render a large PDF in a worker process and return bitmaps through shared memory? | **Yes** |
| 2 | Can qpdf merge, rotate and edit metadata and outline through its C API? | **Yes**, with our own code for outlines, links and forms |
| 3 | Can the Desk handle 200 draggable cards and drag one out to Explorer? | **Speed: yes**, if the compositor does the moving. Drag-out: **yes**, tried by hand |
| 4 | Can we add a certificate signature by incremental update that verifies elsewhere? | **Yes**, with our own writer; accepted by OpenSSL and Adobe Acrobat Reader |
| 5 | Does a WinUI window with our libraries build with NativeAOT? | **Yes**: 146 ms to a page on screen |

---

## 1. PDFium in a worker process: yes

**Setup:** PDFium 161.0.8206 (`bblanchon.PDFium.Win32`, no V8), .NET 10 Release build. Intel Core Ultra 9 290HX Plus (24 threads), 32 GB RAM, Windows 11, on mains power. Pages rendered 1600 px wide.

**Test files**

| File | Contents | Size |
|---|---|---|
| `pdf32000.pdf` | The public PDF 1.7 specification, 756 pages | 22 MB |
| `scanned.pdf` | Generated: 100 full-page 300 dpi greyscale images | 177 MB |
| `vector.pdf` | Generated worst case: 50 pages of 20,000 curves each | 42 MB |

### Speed

| | Specification | Scanned | Dense vector |
|---|---|---|---|
| Render one page, median / 95th percentile | 3.7 / 6.1 ms | 27 / 33 ms | 224 / 237 ms |
| Thumbnail (160 px), average | 1.3 ms | 13 ms | 74 ms |
| Start worker + open + first page | about 62 ms | about 80 ms | about 270 ms |
| Pages per second, 1 worker | 246 | 34 | 4 |
| Pages per second, 4 workers | 764 | 134 | 14 |
| Pages per second, 8 workers | 947 | 214 | 24 |

Starting a worker takes about 44 ms. Sending a command and getting the reply costs under 0.1 ms.

### Getting pixels back

| Bitmap | Shared memory | Pipe |
|---|---|---|
| 1600 x 2070 (13 MB) | 0.7 ms | 2.9 ms |
| 2400 x 3100 (30 MB) | 1.9 ms | 6.7 ms |

PDFium renders straight into the shared block. The times include one copy out, standing in for the hand-over to the UI.

### Crashes and broken files

- A worker crashed on purpose with an access violation. The host carried on, and a replacement was rendering 68 ms later.
- With Windows Error Reporting left on, noticing the crash took about 2.5 s. With it off for the worker (`SetErrorMode`), about 55 ms.
- A file cut in half and a file of random bytes were both rejected with a format error. The worker survived.

### Memory

| Worker private memory | Specification | Scanned | Dense vector |
|---|---|---|---|
| After rendering every page | 52 MB | 186 MB | 57 MB |

PDFium keeps image data for every page it has shown, so memory grows with pages viewed: 9 MB after one scanned page, 186 MB after 100. A 678 MB scan reached 688 MB. Closing and reopening the document brought it back to 9 MB, and reopening a scan took under 1 ms.

### What this means for Phase 3

1. Use shared memory and render directly into it.
2. Give each worker a memory budget and reopen its document when it goes over.
3. Turn off error reporting in workers, and still put a timeout on every request.
4. Keep the pool small and grow it on demand. Each worker holds its own copy of the caches.
5. Dense pages need a low-resolution image first, and a way to cancel a render already running.

### Open point

The target "under 250 MB with one typical document" does not say whether workers count. One worker peaks near 90 MB on the specification, so a pool of four plus the app would likely exceed it.

### Not tested

- Drawing the bitmap in a WinUI window.
- A true cold start: files were already in the Windows cache.
- Cancelling a running render (PDFium's progressive rendering).
- Tiles at high zoom.
- Restricted rights and memory limits for workers.
- Real scans, and any machine other than this one.

### Run it

Put the specification in an empty folder as `pdf32000.pdf`, then:

```powershell
dotnet run --project spikes\pdfium-render -c Release -- <folder>
```

The specification is at <https://opensource.adobe.com/dc-acrobat-sdk-docs/pdfstandards/PDF32000_2008.pdf>. The other test files are generated on the first run, including a 678 MB stress file.

---

## 2. qpdf through its C API: yes, with our own code on top

**Setup:** official qpdf 12.4.3 MSVC build (Apache 2.0), same machine and test files as above. Outputs were read back with PDFium, a separate engine, and six of them also passed `qpdf --check`.

### What works

| Operation | Result |
|---|---|
| Merge, extract, split | Sampled pages render pixel for pixel like the source |
| Rotate | Read back correctly; rotating back restores the original pixels |
| Metadata | Non-ASCII title, custom key, removing a key, XMP stream |
| Outline | Add, nest, rename and delete entries |
| Password | AES-256; refused without the password in qpdf |
| Non-ASCII file names | Work |

### What we have to write ourselves

The C API has no helpers for outlines, link targets or forms. The spike built them from the low-level object functions, in about 200 lines ([Pages.cs](https://github.com/daniele-compagnoni/VitraPDF/blob/phase-1/spikes/qpdf/Pages.cs)). No C++ wrapper was needed.

| Merging pages alone | With our code |
|---|---|
| All 823 bookmarks lost | 844 of 844 resolve (originals, the second input's, and one per file) |
| None of the 4,045 links works | 3,938 work, including all 3,915 of the full specification |
| Form stops being a form | Form restored |

### Speed and size

| Task | Time |
|---|---|
| Merge 20 files, 1,000 pages (target: under 3 s) | **0.6 s** |
| Specification plus 20 pages | 1.0 s |
| Three large files, 906 pages, 226 MB output | 0.8 s, using 350 to 480 MB of memory |

### Findings that change the design

1. **A new file built from pages loses document-level content:** accessibility tags, page labels, named destinations, attachments, opening view and metadata. Editing the original in place kept all of these. So editing one document must work in place; only merge, extract and split build new files.
2. **Deleting a page does not remove it** if a bookmark or link still points to it: its content stays in the saved file. Replacing the page object with null removes it. Delete must do both, then tidy the bookmarks and links.
3. **Damaged files can "recover" as blank pages.** Half of the specification opened as 756 pages with 9 warnings, and all 75 sampled pages were blank. Checking the page count after saving would not catch this. Any warning must block overwriting the original.
4. **Restrictions are silently dropped** by merge and extract. The specification is encrypted with owner restrictions; editing in place kept them, building a new file did not. The app must carry them over or ask.
5. **qpdf compresses XMP by default.** Saving with streams preserved keeps it readable by simple tools; the file was 22.6 MB instead of 21.6 MB.
6. **Run qpdf outside the app process**, like PDFium: it is native code reading untrusted files, and large merges need hundreds of MB.

### Not tested

- Two forms with the same field name, and calculated or signature fields.
- Carrying over page labels, attachments, layers or accessibility tags in a merge.
- Removing links that point to pages left out (they stay as dead links).
- Owner-password permission changes, and cancelling a long write.

### Run it

```powershell
powershell -ExecutionPolicy Bypass -File spikes\qpdf\get-qpdf.ps1
dotnet run --project spikes\qpdf -c Release -- <folder>
```

The folder is the one used for spike 1, after it has run once.

---

## 3. The Desk in XAML: fast enough, with one condition

**Setup:** WinUI 3 (Windows App SDK 2.7.2), Release build. 2560 x 1600 display at **240 Hz**, so one frame is 4.2 ms. Window 1319 x 795 effective pixels. Cards carry real page thumbnails, a name, a page count and a shadow.

**The condition:** while anything moves, hand the movement to the compositor and feed it one shared value ([Motion.cs](https://github.com/daniele-compagnoni/VitraPDF/blob/phase-1/spikes/desk/Motion.cs)). Write final positions back when the gesture ends. Win2D is not needed.

### Frames per second

| While moving | Set from our code each frame | Driven by the compositor |
|---|---|---|
| Drag all 200 cards | 81 | **240** |
| Pan, 200 cards | 82 | **240** |
| Zoom, 200 cards | 56 | **240** |
| Drag all 500 cards | 39 | **240** |
| Pan, 500 cards | 42 | **240** |
| Zoom, 500 cards | 21 | **240** |

- Dragging up to 50 cards, and rubber-band selection over all of them, held 240 fps either way, up to 1,000 cards.
- Our own code took under 0.7 ms per frame. The cost of the slow version is inside XAML.
- Moving sideways only was cheap even the slow way; vertical movement and zoom were not. The reason is unknown.
- Shadows made no measurable difference. Caching each card as a bitmap, or putting all cards in one container, did not help.
- Starting the movement for 500 cards takes 12 to 18 ms once, a few frames at the start of a drag.
- 200 cards are created in about 0.6 s and 1,000 in 1.9 s. The app used about 550 MB at the end of a run that went up to 1,000 cards.

### Traps met on the way

- `Scale` and `Translation` cannot be used on an element that has a render transform. It crashes the app.
- While the compositor moves something, hit testing still sees the old position until the value is written back.

### Tried by hand

| Check | Result |
|---|---|
| Dragging, rubber band, pan and zoom feel smooth | Passed |
| Text on cards stays sharp after zooming in | Passed |
| Drag a card out of the window onto the desktop or Explorer: a PDF appears | Passed |
| Alt+drag does the same, with several cards selected | Passed |

### Limits of these numbers

The frame rate is the app's own frame clock, not a capture of what reached the screen. The benchmark calls the gesture code directly, without a real mouse. One machine only, window not maximised.

### Run it

```powershell
dotnet run --project spikes\desk -c Release -p:Platform=x64 -- --pdf <any.pdf>
```

Add `--bench <file>` to run the measurements (about four minutes; keep the window in front).

---

## 4. Certificate signing: yes, with our own writer

**Setup:** three signers on the same files: our own writer (qpdf reads the structure, we append the update, .NET `SignedCms` signs), **SimpleSign** 0.19.0 and **miPDFlib** 1.9.0. Test certificate: self-signed RSA 3072, never added to a trust store. Each result was checked with OpenSSL (shares no code with any signer), PDFium and `qpdf --check`.

### Results

| | Our writer | SimpleSign | miPDFlib |
|---|---|---|---|
| Original bytes untouched | Yes | Yes | Yes |
| Accepted by OpenSSL, changed byte rejected | Yes | Yes | Yes |
| Second signature keeps the first valid | Yes | Yes | Yes |
| Cross-reference tables and streams | Both | Both | Both |
| **Encrypted file** | Refuses (not written yet) | **Damages it** | Correct |
| Time, 3-page file with document structure | 90 ms | **3.4 s** | 20 ms |
| Time, 756 pages | 180 ms | 3.7 s | 80 ms |
| Added to the file | 34 kB | 34 kB | 8 kB |

- Page 1 looked the same after signing in every case.
- All three produce the PAdES baseline form (`ETSI.CAdES.detached` with the signing-certificate attribute).
- Our writer also signed with a non-exportable key from the Windows certificate store, and made a visible signature.
- On the encrypted file, SimpleSign's output has a stream that cannot be decoded and an unreadable signature field. PDFium and OpenSSL still accept it, so checking the signature alone would not catch this.
- SimpleSign took 11 ms on a tiny form, so its delay depends on the file. The cause was not traced.

### Recommendation

Use **our own writer**, behind an interface. It is about 250 lines ([OwnSigner.cs](https://github.com/daniele-compagnoni/VitraPDF/blob/phase-1/spikes/signing/OwnSigner.cs)) on two things we already depend on. Before Phase 10 it needs encrypted-file support; until then it refuses them.

Both libraries are young and mostly one person's work (SimpleSign created May 2026, miPDFlib October 2026). miPDFlib is the better fallback. Neither library's source was reviewed.

### Checked in a PDF reader

| Check in Adobe Acrobat Reader 26.003 | Result |
|---|---|
| Each test file shows its signatures as unmodified (the signer shows as unknown, which is expected) | Passed: all four signatures valid (own single, twice and visible; miPDFlib on an encrypted file) |

### Not tested

Timestamps, long-term validation, ECDSA keys, smart cards, certification signatures with permissions, signing into an existing empty field, files with damaged structure, and our own signature verification.

### Run it

```powershell
dotnet run --project spikes\signing -c Release -- <folder>
```

Needs qpdf from spike 2 and OpenSSL from Git for Windows.

---

## 5. NativeAOT: yes

**Setup:** one WinUI 3 window that shows a page with PDFium, then uses qpdf, `SignedCms`, SQLite with FTS5, Serilog, CommunityToolkit.Mvvm and a Community Toolkit settings card. Self-contained, unpackaged, published three ways. NativeAOT needs the Visual Studio workload *Desktop development with C++*.

It built with no warnings, and every library worked.

| | Plain (JIT) | ReadyToRun | NativeAOT |
|---|---|---|---|
| Start to first page on screen, median of 10 | 303 ms | 209 ms | **146 ms** |
| First launch of a freshly published build | 2.2 s | 12.3 s | 0.6 s |
| Private memory | 101 MB | 107 MB | 95 MB |
| Folder size, without debug symbols | 253 MB | 301 MB | **148 MB** |

- The target is a cold start under 1 s. All three are well inside it once Windows has cached the files. A start after a reboot was not measured.
- The slow first launches are probably antivirus scanning of new unsigned files; this was not confirmed.
- The JIT and ReadyToRun folders carry about 47 MB of AI and machine-learning files that come with the full `Microsoft.WindowsAppSDK` package. Referencing only the parts we use should drop them (not tried).

**Not tested under NativeAOT:** the Desk's composition and drag-out code, more complex XAML bindings and controls, and the two signing libraries. Publish with NativeAOT from Phase 2 on, so problems show up early.
### Trap

Publishing an unpackaged WinUI app leaves out the compiled XAML (`.xbf`) and resource index (`.pri`). The published app crashes on start. A short rule in [aot.csproj](https://github.com/daniele-compagnoni/VitraPDF/blob/phase-1/spikes/aot/aot.csproj) copies them; the real app will need it.

### Run it

```powershell
dotnet publish spikes\aot -c Release -p:Platform=x64 -p:PublishReadyToRun=true -o <folder>
<folder>\aot-spike.exe --pdf <any.pdf> --out result.txt
```
