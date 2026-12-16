# Contributing

VitraPDF is a personal project. Bug reports are very welcome; for a feature or a larger change, please open an issue before writing code, so we can agree on it first.

**Reporting a bug:** say what you did, what happened and what you expected, with your VitraPDF version (Settings > About). If it involves a particular PDF, attach one **only if it contains nothing private**. Logs are in `%LOCALAPPDATA%\VitraPDF\logs`; read them before posting them.

**Sending a change:**

- `.\build.ps1` must pass. Warnings are errors.
- Add a test for a bug fix or for new logic outside the UI.
- User-facing text goes in `src/VitraPdf.App/Strings/en-US/Resources.resw`.
- [Architecture](docs/03-architecture.md) describes how the projects fit together.
- After changing a dependency, run `.\tools\make-notices.ps1` and commit the result.

Contributions are licensed under the [MIT License](LICENSE).
