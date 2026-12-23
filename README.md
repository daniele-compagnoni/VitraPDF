<div align="center">

<img src="assets/msix/Square150x150Logo.png" width="112" alt="VitraPDF logo">

# VitraPDF

### The PDF app Windows 11 should have come with.

Read, merge, split, edit, annotate and sign your PDFs in one fast, native app.<br>
**Free. Open source. No account, no ads, no uploads.**

[![Download for Windows 11](https://img.shields.io/badge/Download_for_Windows_11-2F4B8F?style=for-the-badge)](https://github.com/daniele-compagnoni/VitraPDF/releases/latest/download/VitraPDF-x64-setup.exe)

[Portable version](https://github.com/daniele-compagnoni/VitraPDF/releases/latest/download/VitraPDF-x64-portable.zip) · [All releases](https://github.com/daniele-compagnoni/VitraPDF/releases) · [Features](#-your-pdfs-on-a-desk) · [Install](#install)

<img src="docs/screenshots/reader.png" alt="A PDF open in VitraPDF, with two more documents in tabs">

</div>

---

You want to put three pages of a contract in front of an invoice and send it as one file. That shouldn't take a subscription, or uploading your contract to a website you've never heard of.

With VitraPDF it takes a few seconds, and the files never leave your computer.

## 🗂️ Your PDFs, on a desk

This is what makes VitraPDF different. Drop your documents on an endless canvas and handle them **like paper**: spread them into pages, move them around, stack them, pull out the ones you need.

Then drop them on a zone. **Merge** ten files into one. **Split** a book into chapters. **Transform** a whole pile at once. Changed your mind? Ctrl+Z.

<div align="center">
<img src="docs/screenshots/desk.png" alt="The Desk, with five PDFs laid out as cards">
</div>

## ⚡ Fast enough that you stop noticing it

Built natively for Windows 11. No browser engine pretending to be an app.

| | |
|---|---|
| From double-click to a sharp first page | **about 0.35 s** |
| Opening another PDF while it's running | **about 0.1 s** |
| Merging 20 files, 1,000 pages of text | **well under a second** once warmed up |
| Dragging 200 pages around the Desk | **237 frames per second** |

<sub>Measured on the laptop it was built on, with a 240 Hz display. Heavy files take longer. [Method and full results](docs/benchmarks.md).</sub>

## ✨ Everything else you'd expect, and some you wouldn't

- 📖 **Read in comfort.** Tabs, instant search, bookmarks that name themselves, book layout, night and sepia modes. It remembers where you left off.
- ✂️ **Fix that PDF.** Rotate, reorder, delete and insert pages. Crop them, number them, add a watermark, shrink the file so it fits in an email.
- 🖊️ **Mark it up.** Highlight, underline, leave notes, draw with a pen, add shapes and stamps.
- 📝 **Fill it in.** Complete forms on screen, and flatten them so the answers stay put.
- ✍️ **Sign it.** Draw or type your signature, or sign with a real digital certificate. Got a signed file? See whether it was changed afterwards.
- 🔎 **Find it again.** Point the Library at your folders and search *inside* every PDF at once. Tag them, group them, spot the duplicates.
- 🔒 **Control it.** Add a password, set permissions, edit the title, author and the rest of the metadata.
- ⌨️ **Fly through it.** Press **Ctrl+K** and type what you want to do. New here? Press **F1** for the built-in guide, or take the three-minute tour on a practice document.

## 🛡️ Private by design

- **Nothing is uploaded.** VitraPDF goes online only if you ask for a timestamp when signing.
- **No account, no telemetry, no ads.** There is nothing to sign up for.
- **Careful with strangers' files.** PDFs are read and drawn in separate processes with restricted rights.
- **Careful with yours.** A file changes only when you save over it, and VitraPDF declines to save over a file it detects as damaged.
- **You can check all of this.** The code is right here.

## What is new in 1.1

Smart bookmarks that name themselves and a *Where you left off* entry, pictures in sticky notes, page arrows in every layout, dropping one card on another on the Desk to combine them, drawing a rectangle there to make a zone, and a guide with a three-minute tour built into the app. The full list is in the [changelog](CHANGELOG.md).

<div align="center">
<img src="docs/screenshots/tour-4.png" alt="A tour note pointing at the sticky note tool" width="48%">
<img src="docs/screenshots/guide.png" alt="The in-app guide, with its chapters and a search box" width="48%">
</div>

## Install

You need Windows 11 on an x64 PC. Get the latest version from [Releases](https://github.com/daniele-compagnoni/VitraPDF/releases/latest):

- **[VitraPDF-x64-setup.exe](https://github.com/daniele-compagnoni/VitraPDF/releases/latest/download/VitraPDF-x64-setup.exe)** installs it for your account, with a Start menu entry. It does not need administrator rights.
- **[VitraPDF-x64-portable.zip](https://github.com/daniele-compagnoni/VitraPDF/releases/latest/download/VitraPDF-x64-portable.zip)** needs no installing: unzip it anywhere and run `VitraPDF.exe`.

The downloads are not code-signed yet, so the first time Windows SmartScreen says it *protected your PC*. Choose **More info**, then **Run anyway**. To check that a download is the file that was published, compare it with `SHA256SUMS.txt` from the same release:

```powershell
Get-FileHash .\VitraPDF-x64-setup.exe
```

To open PDFs with VitraPDF by default, choose it in Windows **Settings > Apps > Default apps**.

To remove it, use **Settings > Apps > Installed apps**. Your library and settings stay in `%LOCALAPPDATA%\VitraPDF`; delete that folder if you do not want to keep them.

## Good to know

- The interface is in English.
- Explorer right-click entries, Share and notifications need the MSIX package, which for now is only for people who build from source.
- Cropping hides content and does not remove it. It is not a way to redact.
- More of these are listed under [honest limits](docs/05-decisions-and-risks.md#honest-limits).

## Build from source

You need Windows 11, the .NET 10 SDK and Visual Studio 2026 with the WinUI and C++ desktop workloads.

```powershell
.\build.ps1              # build and test
.\build.ps1 -Run         # build, test and start the app
.\build.ps1 -Publish     # also make the native build in artifacts\publish
.\tools\release.ps1      # make the setup program and the portable zip
.\tools\package.ps1      # make the MSIX package; add -Install to try it, -Uninstall to remove it
```

If Windows blocks a script, run it with `powershell -ExecutionPolicy Bypass -File .\build.ps1`.

## How it is made

C#, .NET 10 compiled with NativeAOT, WinUI 3, [PDFium](https://pdfium.googlesource.com/pdfium/) for drawing and [qpdf](https://github.com/qpdf/qpdf) for editing.

| Document | What it answers |
|---|---|
| [Product specification](docs/01-product-spec.md) | What the app does |
| [Design](docs/02-design.md) | How it looks and behaves |
| [Architecture](docs/03-architecture.md) | Tech stack and structure |
| [Roadmap](docs/04-roadmap.md) | How it was built, phase by phase |
| [Decisions and risks](docs/05-decisions-and-risks.md) | What is settled, open or risky |
| [Measurements](docs/benchmarks.md) | How fast it is, against the targets |

See also [Privacy](PRIVACY.md), [Contributing](CONTRIBUTING.md), [Security](SECURITY.md) and the [Changelog](CHANGELOG.md).

## The name

*Vitrum* is Latin for glass. VitraPDF is not affiliated with Vitra AG or any other company using a similar name.

## Licence

[MIT](LICENSE). VitraPDF includes PDFium, qpdf and other open-source software; their licences are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
