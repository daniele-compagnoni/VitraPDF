# VitraPDF

A fast, native PDF reader, organiser and editor for Windows 11, with a free-form **Desk** for merging, splitting and mixing many PDFs.

Free and open source. No account, no telemetry, no cloud.

**[Download for Windows 11](https://github.com/daniele-compagnoni/VitraPDF/releases/latest/download/VitraPDF-x64-setup.exe)** · [Portable version](https://github.com/daniele-compagnoni/VitraPDF/releases/latest/download/VitraPDF-x64-portable.zip) · [All releases](https://github.com/daniele-compagnoni/VitraPDF/releases)

![A PDF open in VitraPDF, with two more documents in tabs](docs/screenshots/reader.png)

![The Desk, with five PDFs laid out as cards](docs/screenshots/desk.png)

## Features

- **Read.** Opens in under half a second on a normal laptop. Search, text selection, outline, bookmarks, tabs, single-page, continuous and book layouts, night and sepia, printing.
- **Arrange on the Desk.** Put documents on an endless canvas as cards, spread them into pages, stack and reorder them. Drop them on a zone to merge, split or change them.
- **Edit pages.** Rotate, reorder, delete, duplicate, extract and insert, with undo. Crop, add page numbers, headers, footers and watermarks.
- **Annotate and fill in.** Highlights, notes, pen, shapes, text and stamps. Fill in forms and flatten them.
- **Sign.** Draw or type a signature, or sign with a certificate from Windows or a `.pfx` file. Check the signatures a file already carries.
- **Organise.** A library of your folders, searchable by the words inside the files, with tags, collections, reading status and duplicate detection.
- **And the rest.** Edit metadata, XMP, outlines and attachments. Set passwords. Reduce file size. Export pages as images or text.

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

## Privacy and safety

- Everything happens on your computer. VitraPDF connects to the internet only if you ask for a timestamp when signing.
- Your library, settings and logs are stored in `%LOCALAPPDATA%\VitraPDF`.
- PDFs are read and drawn in separate processes that run with restricted rights.
- A file changes only when you save over it, and VitraPDF declines to save over a file it detects as damaged.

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

See also [Contributing](CONTRIBUTING.md), [Security](SECURITY.md) and the [Changelog](CHANGELOG.md).

## The name

*Vitrum* is Latin for glass. VitraPDF is not affiliated with Vitra AG or any other company using a similar name.

## Licence

[MIT](LICENSE). VitraPDF includes PDFium, qpdf and other open-source software; their licences are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
