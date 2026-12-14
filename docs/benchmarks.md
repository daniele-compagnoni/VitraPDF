# Measurements

Speed targets are in the [product specification](01-product-spec.md). Results are recorded per phase.

## Phase 8: the library

Run on 14 December 2026 with a release build of the libraries, not the app, on made-up text: 1,000 documents of 20 pages with 400 words each.

| Measure | Result |
|---|---|
| Storing the words of 20,000 pages | 8.9 s, a database of 113 MB |
| Finding a phrase that is on one page | 29 ms |
| A common word, in all 1,000 documents | 210 ms |
| Listing 1,000 documents | 7 ms |
| Looking for duplicates among them | 21 ms |
| Reading 100 two-page files through PDFium | 0.2 s |

Not measured: reading large real documents, and how smoothly the app runs while it does so.

## Phase 6: the Desk

Run on 13 December 2026, 2560 x 1600 at 240 Hz, with 200 page cards from a 756-page document, all on screen and dragged together for five seconds, three times.

| Measure | Result |
|---|---|
| Frames per second while dragging (the display's limit is 240) | 237 |
| Placing 200 cards | under 0.05 s |
| Drawing their pictures | 0.7 s |
| App memory, workers not counted | 240 to 300 MB |

The benchmark drives the drag code itself, not a real mouse, and counts the app's own frames. Pan and zoom were not measured here (see the [Phase 1 spike](spikes.md)).

## Phase 5: editing

Time to save, run on 13 December 2026 on a 22 MB document of 756 pages. Saving runs in the background and can be cancelled.

| Change | Save time |
|---|---|
| None | 4.8 s |
| Last page deleted | 5.9 s |
| First page deleted | 6.2 s |

## Phase 4: reading

Same setup and method as Phase 3, run on 13 December 2026 with the reading features in. Pages now also load their text and links while scrolling.

| File | Cold start to sharp page | After opening: app + workers | Scrolling | Jump to a new page |
|---|---|---|---|---|
| 1,000 pages | 0.32 s | 150 + 28 MB | no blank or blurry frames at either speed | 37 ms |
| Scanned, 300 dpi | 0.37 s | 165 + 66 MB | no blank or blurry frames at either speed | 74 ms |
| Dense vector | 0.55 s | 165 + 55 MB | clean at 3,000 px/s; at 12,000 px/s 47% of frames show a blank page | 235 ms |

Scrolling is as before (median frame 4.2 ms). The app uses 10 to 30 MB more than in Phase 3 while scrolling.

## Phase 3: viewing

**Setup:** NativeAOT publish on an Intel Core Ultra 9 290HX Plus, 32 GB, 2560x1600 display at 240 Hz and 150% scale, Windows 11, window 1200x800. Files already in the Windows cache.

**How:** set `VITRAPDF_BENCH=1` and open a file in the published app. It scrolls for ten seconds at 3,000 and at 12,000 px/s, then jumps between pages, and writes the results to the log. Leave the computer awake and the window uncovered, or the numbers mean nothing.

### Against the targets

| Target | Result | Met |
|---|---|---|
| Cold start to first visible page, under 1 s | 0.34 to 0.38 s (0.57 s for the dense vector file) | Yes, with the file cached |
| Open while already running, under 200 ms | about 0.16 s from launching the second copy to a sharp page | Yes |
| Jump to a cached page, under 16 ms | 15 to 20 ms, measured with a timer whose step is about 15 ms | Cannot tell; at the limit |
| Scrolling matches the refresh rate | median frame 4.2 ms, 99th percentile 6 to 10 ms | Yes, except as below |
| Memory with one typical document, under 250 MB | 185 to 210 MB after opening; up to about 400 MB while scrolling scanned or dense files fast | Open question, see [decisions](05-decisions-and-risks.md) |

### Files

| File | Pages | After opening: app + workers | Scrolling | Jump to a new page |
|---|---|---|---|---|
| PDF specification, extended to 1,000 pages | 1,000 | 163 + 22 MB | no blank or blurry frames at either speed | 37 ms |
| Scanned, 300 dpi (177 MB) | 100 | 165 + 44 MB | no blank or blurry frames at either speed | 57 ms |
| Dense vector, 20,000 curves a page (made to be hard) | 50 | 149 + 55 MB | clean at 3,000 px/s; at 12,000 px/s half the frames show a blank page | 255 ms |

### What was changed because of the measurements

- Discarded bitmaps piled up to 750 MB, because each is a tiny .NET object over a large native buffer. The app now asks the garbage collector to run as they accumulate.
- Pixel buffers on their way to the screen are native memory, freed at once.
- Extra workers exit after five idle seconds; restarting one takes about 45 ms.

### Not measured

- A true cold start after a restart of the computer.
- Scrolling by touchpad, wheel or pen: the benchmark moves the view itself.
- Laptop on battery.

## Phase 7: merging

Published build, the whole merge in its worker process, one bookmark entry per file.

| Case | Time |
|---|---|
| 20 files of 50 pages, 1,000 pages, 9.7 MB (the target: under 3 s) | 1.0 to 2.0 s |
| 1,000 pages taken from one 755-page, 22 MB tagged file given 20 times | 6 s |

The second case is slower because each input is read whole, however few of its pages are wanted.