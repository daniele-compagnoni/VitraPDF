# Decisions and risks

## Decided
| Topic | Decision |
|---|---|
| Name | VitraPDF |
| Style | Paper & Ink |
| Stack | C#, .NET 10, WinUI 3, PDFium, qpdf |
| Signing | Visual and certificate signatures |
| Platform | Windows 11, x64 first |

## Proposed, change if you like
| Topic | Proposal |
|---|---|
| Licence | MIT |
| Languages | English first, Italian once strings are stable |
| Distribution | GitHub Releases, then Microsoft Store and `winget` |
| Updates | Through the Store or `winget`; no custom updater |
| Desk zone names | Plain English (Merge, Split, Transform, Out tray) |

## Risks
| Risk | Impact | Response |
|---|---|---|
| Certificate signing needs a careful incremental PDF writer | Invalid signatures | Spike in Phase 1; verify in other readers |
| Young signing libraries | Bugs or abandonment | Keep signing behind an interface; review source before adopting |
| Desk canvas performance in XAML | Stutter | Spike in Phase 1; fall back to Win2D drawing |
| NativeAOT incompatibility | Slower startup | ReadyToRun instead |
| Explorer context menu needs packaged COM code | Extra complexity | Isolated project, late phase, app works without it |
| Feature scope is large | Never finishing | Each phase ships something usable; pause points in the roadmap |
| Unsigned installers trigger SmartScreen warnings | Poor first impression for others | Store distribution or a code-signing service |
| "Vitra" is an existing furniture brand | Possible naming objection | Trademark check before publishing |

## Honest limits
- Apps cannot make themselves the default PDF reader. You choose it once in Windows Settings.
- Some PDFs are broken or nonstandard and will not behave identically in every reader.
- Speed targets are goals to measure, not results already achieved.
