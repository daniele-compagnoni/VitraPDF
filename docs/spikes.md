# Phase 1 spikes

Throwaway experiments that answer one question each. Code is in `spikes/`.

| # | Question | Answer |
|---|---|---|
| 1 | Can PDFium render a large PDF in a worker process and return bitmaps through shared memory? | **Yes** |
| 2 | Can qpdf merge, rotate and edit metadata and outline through its C API? | Not tested yet |
| 3 | Can the Desk handle 200 draggable cards and drag one out to Explorer? | Not tested yet |
| 4 | Can we add a certificate signature by incremental update that verifies elsewhere? | Not tested yet |
| 5 | Does a WinUI window with our libraries build with NativeAOT? | Not tested yet |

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
