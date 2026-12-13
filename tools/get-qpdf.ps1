# Downloads the official qpdf build into .\native and checks it against the published SHA-256.
# The binaries are not committed.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'

$version = '12.4.3'
$zip = "qpdf-$version-msvc64.zip"
$base = "https://github.com/qpdf/qpdf/releases/download/v$version"
$temp = Join-Path $env:TEMP "vitra-qpdf-$([guid]::NewGuid())"
New-Item -ItemType Directory $temp | Out-Null

Invoke-WebRequest "$base/$zip" -OutFile "$temp\$zip" -UseBasicParsing
Invoke-WebRequest "$base/qpdf-$version.sha256" -OutFile "$temp\sums" -UseBasicParsing
$expected = ((Get-Content "$temp\sums" | Where-Object { $_ -match [regex]::Escape($zip) }) -split '\s+')[0]
if ((Get-FileHash "$temp\$zip" -Algorithm SHA256).Hash -ne $expected) { throw 'checksum mismatch' }

Expand-Archive "$temp\$zip" "$temp\x"
$into = "$PSScriptRoot\..\native\qpdf"
New-Item -ItemType Directory -Force $into | Out-Null
# Only the library and the C++ runtime it needs; the command-line tools are not used.
Copy-Item "$temp\x\qpdf-$version-msvc64\bin\*.dll" $into -Force
Remove-Item $temp -Recurse -Force
