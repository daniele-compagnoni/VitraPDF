<#
.SYNOPSIS
    Installs a built setup program, opens a PDF with it, uninstalls it and checks nothing is left.
.DESCRIPTION
    Meant for a clean machine, such as a CI runner. It installs and uninstalls VitraPDF for the
    current user, so it refuses to run outside CI.
.EXAMPLE
    .\tools\smoke-test.ps1 -Folder artifacts\release
#>
param([Parameter(Mandatory)][string]$Folder)

$ErrorActionPreference = 'Stop'
if (-not $env:CI) { throw 'This installs and uninstalls VitraPDF. It is meant for CI.' }

$folder = (Resolve-Path $Folder).Path
foreach ($line in Get-Content (Join-Path $folder 'SHA256SUMS.txt')) {
    $hash, $name = $line -split '  ', 2
    if ((Get-FileHash (Join-Path $folder $name) -Algorithm SHA256).Hash -ne $hash) { throw "$name does not match its checksum" }
    "checksum ok: $name"
}

$work = Join-Path ([IO.Path]::GetTempPath()) "vitra-smoke-$([guid]::NewGuid())"
New-Item -ItemType Directory $work | Out-Null

# A one-page PDF, written by hand.
$pdf = [Text.StringBuilder]::new()
$offsets = @()
$null = $pdf.Append("%PDF-1.4`n")
$objects = @(
    '<< /Type /Catalog /Pages 2 0 R >>',
    '<< /Type /Pages /Count 1 /Kids [3 0 R] >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>'
)
for ($i = 0; $i -lt $objects.Count; $i++) {
    $offsets += $pdf.Length
    $null = $pdf.Append("$($i + 1) 0 obj`n$($objects[$i])`nendobj`n")
}
$xref = $pdf.Length
$null = $pdf.Append("xref`n0 4`n0000000000 65535 f `n")
foreach ($offset in $offsets) { $null = $pdf.Append(('{0:D10} 00000 n ' -f $offset) + "`n") }
$null = $pdf.Append("trailer`n<< /Size 4 /Root 1 0 R >>`nstartxref`n$xref`n%%EOF`n")
$file = Join-Path $work 'smoke.pdf'
[IO.File]::WriteAllText($file, $pdf.ToString(), [Text.Encoding]::ASCII)

function Test-Opens($exe, $label) {
    $env:VITRAPDF_DATA = Join-Path $work "data-$label"
    New-Item -ItemType Directory $env:VITRAPDF_DATA | Out-Null
    $app = Start-Process $exe -ArgumentList "`"$file`"" -PassThru
    try {
        $until = (Get-Date).AddSeconds(120)
        while ((Get-Date) -lt $until) {
            $logs = Get-ChildItem "$env:VITRAPDF_DATA\logs\*.log" -ErrorAction SilentlyContinue
            if ($logs -and (Select-String -Path $logs.FullName -Pattern 'First page sharp' -Quiet)) { "${label}: opened a PDF and drew its first page"; return }
            if ($app.HasExited) { break }
            Start-Sleep -Milliseconds 500
        }
        Get-ChildItem "$env:VITRAPDF_DATA\logs\*.log" -ErrorAction SilentlyContinue | Get-Content
        throw "${label}: no page was drawn"
    }
    finally {
        if (-not $app.HasExited) { $app.Kill() }
        $app.WaitForExit()
        Start-Sleep -Seconds 2
    }
}

$portable = Join-Path $work 'portable'
Expand-Archive (Get-Item "$folder\*-portable.zip").FullName $portable
Test-Opens "$portable\VitraPDF.exe" 'portable'

$setup = (Get-Item "$folder\*-setup.exe").FullName
$run = Start-Process $setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
if ($run.ExitCode -ne 0) { throw "setup failed with $($run.ExitCode)" }
$home_ = Join-Path $env:LOCALAPPDATA 'Programs\VitraPDF'
foreach ($name in 'VitraPDF.exe', 'LICENSE', 'THIRD-PARTY-NOTICES.txt') {
    if (-not (Test-Path (Join-Path $home_ $name))) { throw "$name was not installed" }
}
if (-not (Test-Path 'HKCU:\Software\Classes\VitraPDF.Document\shell\open\command')) { throw 'the file type was not registered' }
'setup: installed'
Test-Opens "$home_\VitraPDF.exe" 'installed'

$run = Start-Process "$home_\unins000.exe" -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
if ($run.ExitCode -ne 0) { throw "uninstall failed with $($run.ExitCode)" }
# The uninstaller finishes from a copy of itself, a moment after it returns.
$until = (Get-Date).AddSeconds(30)
while ((Test-Path "$home_\VitraPDF.exe") -and (Get-Date) -lt $until) { Start-Sleep 1 }
$left = @()
if (Test-Path "$home_\VitraPDF.exe") { $left += 'program files' }
if (Test-Path 'HKCU:\Software\Classes\VitraPDF.Document') { $left += 'file type' }
if (Test-Path 'HKCU:\Software\VitraPDF') { $left += 'capabilities' }
if ((Get-Item 'HKCU:\Software\RegisteredApplications').GetValueNames() -contains 'VitraPDF') { $left += 'registered application' }
if ($left) { throw "left behind after uninstall: $($left -join ', ')" }
'setup: uninstalled, nothing left behind'
