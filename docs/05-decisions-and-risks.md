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
| Distribution | GitHub Releases, then Microsoft Store and `winget` |
| Updates | Through the Store or `winget`; no custom updater |
| Desk zone names | Plain English (Merge, Split, Transform, Out tray) |
| Merging a restricted file | Warn and ask before dropping its restrictions (decide by Phase 7) |
| 250 MB memory target | Includes the worker processes (decide by Phase 3) |

## Risks
| Risk | Impact | Response |
|---|---|---|
| Our signing writer does not handle encrypted files yet | Cannot sign them | Add before Phase 10 ends; refuse them until then |
| Young signing libraries, if ever needed as a fallback | Bugs or abandonment | SimpleSign damaged an encrypted file in Phase 1; review source before adopting any |
| Desk movement done the obvious way is slow | Stutter | Drive it from the compositor; measure in Phase 6 |
| A later feature breaks under NativeAOT | Rework, or fall back to ReadyToRun | Publish with NativeAOT from Phase 2 on |
| Explorer context menu needs packaged COM code | Extra complexity | Isolated project, late phase, app works without it |
| Feature scope is large | Never finishing | Each phase ships something usable; pause points in the roadmap |
| Unsigned installers trigger SmartScreen warnings | Poor first impression for others | Store distribution or a code-signing service |
| "Vitra" is an existing furniture brand | Possible naming objection | Trademark check before publishing |

## Honest limits
- Apps cannot make themselves the default PDF reader. You choose it once in Windows Settings.
- Some PDFs are broken or nonstandard and will not behave identically in every reader.
- Speed targets are goals to measure, not results already achieved.
