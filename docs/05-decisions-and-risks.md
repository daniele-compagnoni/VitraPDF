# Decisions and risks

## Decided
| Topic | Decision |
|---|---|
| Name | VitraPDF |
| Style | Paper & Ink |
| Stack | C#, .NET 10, WinUI 3, PDFium, qpdf |
| Signing | Visual and certificate signatures |
| Certificate signing code | Our own incremental writer behind an interface |
| Publishing model | NativeAOT |
| Platform | Windows 11, x64 first |

## Proposed, change if you like
| Topic | Proposal |
|---|---|
| Licence | MIT |
| Languages | English first, Italian once strings are stable |
| Distribution | 1.0 on GitHub Releases as a per-user setup program and a portable zip; then `winget`, then the Microsoft Store |
| Updates | Through the Store or `winget`; no custom updater |
| Desk zone names | Plain English (Merge, Split, Transform, Out tray) |
| Merging a restricted file | Warn and ask before dropping its restrictions (decide by Phase 7) |
| 250 MB memory target | Count the app and its workers just after opening (met: 185 to 210 MB), and allow about 400 MB during fast scrolling of heavy files. See [measurements](benchmarks.md) |

## Risks
| Risk | Impact | Response |
|---|---|---|
| Young signing libraries, if ever needed as a fallback | Bugs or abandonment | SimpleSign damaged an encrypted file in Phase 1; review source before adopting any |
| Workers that parse untrusted files | A PDFium flaw could reach user files | Render workers run at low integrity since Phase 12. They can still read files and use the network; an AppContainer would close that, at a much higher cost. Workers that write files (save, merge, sign) and the print worker are not restricted |
| Desk movement done the obvious way is slow | Stutter | Drive it from the compositor; measure in Phase 6 |
| A later feature breaks under NativeAOT | Rework, or fall back to ReadyToRun | Publish with NativeAOT from Phase 2 on |
| Explorer context menu needs packaged COM code | Extra complexity | Isolated project, late phase, app works without it |
| Feature scope is large | Never finishing | Each phase ships something usable; pause points in the roadmap |
| Unsigned installers trigger SmartScreen warnings | Poor first impression for others | 1.0 ships unsigned, with checksums and the warning explained in the README. Microsoft Store (which signs the package) next |
| "Vitra" is an existing furniture brand | Possible naming objection | Checked in Phase 13: no product called VitraPDF found. Vitra AG holds VITRA marks, including class 42 (software design services). This was a web search, not legal advice; get a proper check before a Store listing or anything commercial |

## Honest limits
- Apps cannot make themselves the default PDF reader. You choose it once in Windows Settings.
- Some PDFs are broken or nonstandard and will not behave identically in every reader.
- Speed targets are goals to measure, not results already achieved.
- Text boxes and stamps use the standard Helvetica font, so they take Western European characters only. Notes take any text.
- A form field filled with other characters is left for the reader to draw, which most readers do.
- Dynamic XFA forms are not supported. In forms that carry both, the XFA part is removed when a value is saved.
- Checking a signature works offline, so whether its certificate has been revoked is not checked, and neither is who issued a timestamp.
- "Changed after it was signed" says that something was added later, not what: a second signature and an edit look the same until you open the signed version.
- A new signature always gets a field of its own. Signing into an empty field the author left for it is not supported.
- Signatures of the older `adbe.pkcs7.sha1` and `adbe.x509.rsa_sha1` kinds, and document timestamps, are shown as ones VitraPDF cannot check.
- A visible certificate signature uses Helvetica, so other than Western European characters show as `?` in the box. The signature itself keeps them.
- Cropping hides what is outside the new edges. It does not remove it from the file, so it is not a way to redact.
- Page numbers, headers, footers and watermarks use Helvetica and take Western European characters only.
- Reducing the size does not work out how large each picture is drawn: it assumes a picture could fill its page. A small logo saved at a huge resolution shrinks less than it could.
- The right-click entries, receiving from Share, taskbar recents and notifications need the MSIX package. The plain build has none of them.
- Nothing is code-signed yet. The setup program shows a SmartScreen warning, and the MSIX installs only with Developer Mode (`tools\package.ps1 -Install`), so releases do not carry it.
- A file is called damaged, and not saved over, on qpdf's word or a page count that differs. Damage that both engines read without complaint, and read differently, is not noticed.
- A screen reader hears a page as its plain text, in the order the file stores it. The structure of tagged PDFs (headings, tables, picture descriptions) is not passed on.
