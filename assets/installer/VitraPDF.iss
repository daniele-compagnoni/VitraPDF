; The VitraPDF setup program, for the current user: no administrator rights needed.
; Compiled by tools\release.ps1, which passes Version, Source and Output.

[Setup]
AppId={{9C6B9E42-3F0E-4C43-9B59-6A1E5C8D7A13}
AppName=VitraPDF
AppVersion={#Version}
AppVerName=VitraPDF {#Version}
AppPublisher=VitraPDF contributors
AppPublisherURL=https://github.com/daniele-compagnoni/VitraPDF
AppSupportURL=https://github.com/daniele-compagnoni/VitraPDF/issues
VersionInfoVersion={#Version}
DefaultDirName={localappdata}\Programs\VitraPDF
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
ChangesAssociations=yes
UninstallDisplayIcon={app}\VitraPDF.exe
SetupIconFile=..\VitraPDF.ico
OutputDir={#Output}
OutputBaseFilename=VitraPDF-x64-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\VitraPDF"; Filename: "{app}\VitraPDF.exe"

; Offers VitraPDF under "Open with" and in Default apps. These are the same entries as
; FileRegistration.cs writes, so the switch in VitraPDF's settings agrees with them.
[Registry]
Root: HKCU; Subkey: "Software\Classes\VitraPDF.Document"; ValueType: string; ValueData: "PDF document"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\VitraPDF.Document\DefaultIcon"; ValueType: string; ValueData: """{app}\VitraPDF.exe"",0"
Root: HKCU; Subkey: "Software\Classes\VitraPDF.Document\shell\open\command"; ValueType: string; ValueData: """{app}\VitraPDF.exe"" ""%1"""
Root: HKCU; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "VitraPDF.Document"; ValueData: ""; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\VitraPDF"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\VitraPDF\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "VitraPDF"
Root: HKCU; Subkey: "Software\VitraPDF\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "VitraPDF"
Root: HKCU; Subkey: "Software\VitraPDF\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pdf"; ValueData: "VitraPDF.Document"
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "VitraPDF"; ValueData: "Software\VitraPDF\Capabilities"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\VitraPDF.exe"; Description: "Open VitraPDF"; Flags: nowait postinstall skipifsilent
