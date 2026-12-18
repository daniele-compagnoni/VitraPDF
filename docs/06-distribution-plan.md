# Signing and distribution plan

Rules checked on 18 December 2026. Check prices and eligibility again before paying for anything.

## The short answer

- Microsoft does not approve or certify an `.exe` that you host yourself. SmartScreen judges it by who signed it and by the reputation of that signer and that file.
- A signature alone does not remove the warning. A newly signed download still warns until it has built reputation, and an EV certificate no longer skips this.
- The only route with no SmartScreen warning from the first day is the **Microsoft Store with an MSIX package**. Microsoft signs it, for free.

So: publish to the Store first and make it the main download. Sign the GitHub `.exe` as a second step.

## Options

| Route | Cost | Warning on a new release | Publisher shown | Notes |
|---|---|---|---|---|
| Store, MSIX | Free | None | Your Store publisher name | Adds Explorer right-click entries, Share and notifications |
| Store, EXE installer | Certificate | None when installed from the Store | Your certificate | Every `.exe` and `.dll` must be signed. No Store updates. Not worth it here |
| GitHub, Certum Open Source certificate | About €69 (card set) | Until reputation builds | "Open Source Developer" + your name | Physical card, so GitHub-hosted CI cannot use it |
| GitHub, SignPath Foundation | Free | Until reputation builds | SignPath Foundation | Works with CI. Asks for a verifiable project reputation |
| GitHub, commercial OV certificate | About $150-300 a year | Until reputation builds | Your name | Key lives on a token or cloud HSM |
| Azure Artifact Signing | About $10 a month | Until reputation builds | Your verified name | **Not open to individuals in Italy** (US and Canada only). Organisations in the EU can apply |

## Phase 1: Microsoft Store

### Your steps
1. Check the name. `05-decisions-and-risks.md` notes that Vitra AG holds VITRA marks, including class 42. Get this checked before listing, because a complaint can remove the app and a rename later is costly.
2. Create a free individual developer account at <https://storedeveloper.microsoft.com> and verify your identity.
3. Reserve the app name. Copy the three values from **Product identity**: package name, publisher (`CN=...`) and publisher display name.

### Repository changes
1. `assets/msix/AppxManifest.xml`: use those three values.
2. `tools/package.ps1`: it looks the package up as `VitraPDF` (`Get-AppxPackage -Name VitraPDF`). Follow the new package name.
3. Add a privacy policy page (for example `PRIVACY.md`) and use its URL in the listing. The README's "Private by design" section is most of the text.
4. Build the package in `release.yml` so each tag produces the `.msix` to upload. It can stay unsigned.

### Test before submitting
- Run `.\tools\package.ps1 -Install` (needs Developer Mode) and try the whole app as a package: file association, right-click entries, Share, sandboxed render workers, certificate signing, printing, where data is stored.
- Run the Windows App Certification Kit on the package.

### Submit
- Upload the `.msix`, screenshots, description, age rating and privacy URL.
- Explain `runFullTrust`: a desktop app that reads and writes the PDFs the user chooses and runs its own worker processes.
- Submit first to a private audience, install from the Store on a clean PC, then make it public.

## Phase 2: signed GitHub download

Choose one:
- **Certum** if you want your own name on it now.
- **SignPath Foundation** if you prefer free and automated, and can accept their name as publisher. The project is days old with few downloads, so apply once it has some users. Ask them whether the bundled Windows App SDK files are acceptable under their open-source-only rule.

Whatever you choose, keep the same signing identity across releases, so reputation carries over.

### Repository changes
The order matters in `tools/release.ps1`:
1. Publish the app.
2. Sign our own `.exe` and `.dll` files, and unsigned third-party DLLs where the provider allows it. Leave Microsoft-signed files as they are.
3. Make the portable zip and run Inno Setup, with its `SignTool` setting so the setup program and uninstaller are signed too.
4. Write `SHA256SUMS.txt` last.

Sign with SHA-256 and an RFC 3161 timestamp, so signatures stay valid after the certificate expires. Make `smoke-test.ps1` fail if `Get-AuthenticodeSignature` is not `Valid`.

With a physical card, run the release on your own PC and upload the files to the draft release. With SignPath, add their signing steps to `release.yml`; each release needs your manual approval. SignPath also requires a "Code signing policy" section on the project page and multi-factor authentication.

## Phase 3: other channels and follow-up

1. Submit to `winget` (a pull request to `microsoft/winget-pkgs`). Once the app is in the Store, `winget` can also install it from there.
2. In the README, put the Store badge first and keep the `.exe` as the alternative. Update the SmartScreen paragraph.
3. If Defender or SmartScreen flags a release as malware, submit the file as a software developer at <https://www.microsoft.com/en-us/wdsi/filesubmission>. This is for wrong detections; it does not buy reputation.

The Store app and the setup program are separate installs. Windows may or may not let them share the library and settings in `%LOCALAPPDATA%\VitraPDF`, depending on which ran first. Test having both before saying anything about it in the release notes.

## Sources
- [Code signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)
- [SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
- [Store requirements for MSI and EXE](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/app-package-requirements)
- [SignPath Foundation terms](https://signpath.org/terms)
- [Certum Open Source Code Signing](https://shop.certum.eu/open-source-code-signing.html)
