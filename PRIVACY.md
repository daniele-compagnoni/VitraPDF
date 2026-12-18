# Privacy

VitraPDF does not collect anything about you. It has no account, no telemetry, no advertising and no
update check, and the developers receive no data from the app.

## When VitraPDF uses the network

Only when you ask it to:

- **Timestamping a signature.** If you choose to add a trusted timestamp, a fingerprint of the signature
  is sent to the timestamp server named on screen. You can change the server in Settings. The document
  is not sent. The server sees your IP address, as any server you connect to does, and has its own
  privacy terms.
- **Opening a link in a document.** VitraPDF shows the address and asks first. If you agree, it is handed
  to your browser or mail app.

When you use Share, the file goes to the app or person you choose.

Getting and updating VitraPDF happens through the Microsoft Store or GitHub, under their own privacy
terms. The Store may give the publisher aggregate figures, such as how many people installed the app.

## What VitraPDF keeps on your computer

This stays on your computer, in your user profile:

- your settings, and the folders you asked it to watch;
- reading history: which files you opened and where you stopped, and the tabs to reopen. You can turn
  history off or clear it in Settings;
- bookmarks, tags, collections, desks and saved merge or split settings;
- for the Library's search, the text of the PDFs in your folders and a small picture of each first page;
- signature pictures you saved, encrypted for your Windows account;
- working copies and results of the jobs you run;
- log files for the last seven days. File names and paths are deliberately left out, though the technical
  details of an unexpected error could include one.

Passwords for PDFs and certificate files are not saved. Private keys stay in the Windows certificate
store or in your `.pfx` file.

## Removing it

The data is in `%LOCALAPPDATA%\VitraPDF`; for the Microsoft Store version, Windows may keep it in the
app's own private folder instead, which is removed when you uninstall. Uninstalling the setup or portable
version leaves the folder behind: delete it if you do not want to keep it.

## Questions

Open an issue at <https://github.com/daniele-compagnoni/VitraPDF/issues>. Do not attach private documents.

*Last updated: 18 December 2026.*
