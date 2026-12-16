<#
.SYNOPSIS
    Writes THIRD-PARTY-NOTICES.txt from the licence files of what VitraPDF ships.
.DESCRIPTION
    Run it after updating a dependency, and commit the result. It needs the packages restored
    (.\build.ps1 does that) and an internet connection for the licences that are not in a package.
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'

$root = Split-Path $PSScriptRoot
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$props = [xml](Get-Content (Join-Path $root 'Directory.Packages.props'))
function Get-PinnedVersion($id) { ($props.Project.ItemGroup.PackageVersion | Where-Object Include -eq $id).Version }

$temp = Join-Path ([IO.Path]::GetTempPath()) "vitra-notices-$([guid]::NewGuid())"
New-Item -ItemType Directory $temp | Out-Null
$out = [Text.StringBuilder]::new()

function Add-Heading($title, $detail) {
    $line = '=' * 78
    $null = $out.AppendLine().AppendLine($line).AppendLine($title).AppendLine($detail).AppendLine($line).AppendLine()
}
function Add-File($path) {
    $null = $out.AppendLine([IO.File]::ReadAllText($path).Trim()).AppendLine()
}
function Add-Url($url) {
    $path = Join-Path $temp ([guid]::NewGuid().ToString())
    Invoke-WebRequest $url -OutFile $path -UseBasicParsing
    Add-File $path
}

try {
    $null = $out.AppendLine('VitraPDF is released under the MIT License (see LICENSE).')
    $null = $out.AppendLine('Its builds include the software listed below, each under its own licence.')

    $pdfium = Get-PinnedVersion 'bblanchon.PDFium.Win32'
    $build = $pdfium.Split('.')[2]
    Add-Heading "PDFium $pdfium" 'https://pdfium.googlesource.com/pdfium, built by https://github.com/bblanchon/pdfium-binaries'
    Invoke-WebRequest "https://github.com/bblanchon/pdfium-binaries/releases/download/chromium/$build/pdfium-win-x64.tgz" -OutFile "$temp\pdfium.tgz" -UseBasicParsing
    New-Item -ItemType Directory "$temp\pdfium" | Out-Null
    & "$env:SystemRoot\System32\tar.exe" -xzf "$temp\pdfium.tgz" -C "$temp\pdfium"
    if ($LASTEXITCODE -ne 0) { throw 'could not unpack PDFium' }
    Add-File "$temp\pdfium\LICENSE"
    foreach ($file in Get-ChildItem "$temp\pdfium\licenses" -File | Sort-Object Name) {
        $null = $out.AppendLine("----- in PDFium: $($file.BaseName) -----").AppendLine()
        Add-File $file.FullName
    }

    if ((Get-Content (Join-Path $PSScriptRoot 'get-qpdf.ps1') -Raw) -notmatch "\`$version = '([\d.]+)'") { throw 'qpdf version not found' }
    $qpdf = $Matches[1]
    Add-Heading "qpdf $qpdf (Apache License 2.0)" 'https://github.com/qpdf/qpdf'
    Add-Url "https://raw.githubusercontent.com/qpdf/qpdf/v$qpdf/LICENSE.txt"
    Add-Url "https://raw.githubusercontent.com/qpdf/qpdf/v$qpdf/NOTICE.md"

    Add-Heading 'libjpeg-turbo 3.2.1 (part of the qpdf library)' 'https://github.com/libjpeg-turbo/libjpeg-turbo'
    $null = $out.AppendLine('This software is based in part on the work of the Independent JPEG Group.').AppendLine()
    Add-Url 'https://raw.githubusercontent.com/libjpeg-turbo/libjpeg-turbo/3.2.1/LICENSE.md'

    Add-Heading 'zlib (part of the qpdf library)' 'https://github.com/madler/zlib'
    Add-Url 'https://raw.githubusercontent.com/madler/zlib/master/LICENSE'

    $runtime = Join-Path $packages 'runtime.win-x64.microsoft.dotnet.ilcompiler'
    $runtime = (Get-ChildItem $runtime -Directory | Sort-Object { [version]$_.Name } | Select-Object -Last 1).FullName
    Add-Heading '.NET runtime, Microsoft.Data.Sqlite, System.Security.Cryptography.Pkcs (MIT)' 'https://github.com/dotnet/runtime, https://github.com/dotnet/efcore'
    Add-Url 'https://raw.githubusercontent.com/dotnet/runtime/main/LICENSE.TXT'
    Add-File "$runtime\THIRD-PARTY-NOTICES.TXT"

    $sdk = Get-PinnedVersion 'Microsoft.WindowsAppSDK'
    Add-Heading "Windows App SDK $sdk, including WinUI 3" 'https://github.com/microsoft/WindowsAppSDK'
    Add-File "$packages\microsoft.windowsappsdk\$sdk\license.txt"
    Add-File "$packages\microsoft.windowsappsdk\$sdk\NOTICE.txt"

    $ml = (Get-ChildItem "$packages\microsoft.windows.ai.machinelearning" -Directory | Select-Object -Last 1).FullName
    Add-Heading 'Windows ML, ONNX Runtime and DirectML (parts of the Windows App SDK)' 'https://github.com/microsoft/onnxruntime'
    Add-File "$ml\license.txt"
    Add-File "$ml\ThirdPartyNotices.txt"

    $webview = (Get-ChildItem "$packages\microsoft.web.webview2" -Directory | Select-Object -Last 1).FullName
    Add-Heading 'Microsoft Edge WebView2 loader (part of the Windows App SDK)' 'https://www.nuget.org/packages/Microsoft.Web.WebView2'
    Add-File "$webview\LICENSE.txt"
    Add-File "$webview\NOTICE.txt"

    Add-Heading 'Microsoft Visual C++ Redistributable' 'https://learn.microsoft.com/cpp/windows/redistributing-visual-cpp-files'
    $null = $out.AppendLine('The files msvcp140*.dll, vcruntime140*.dll and concrt140.dll are redistributed unmodified under the Microsoft Visual Studio licence terms.').AppendLine()

    $toolkit = Get-PinnedVersion 'CommunityToolkit.WinUI.Controls.SettingsControls'
    Add-Heading "Windows Community Toolkit $toolkit (MIT)" 'https://github.com/CommunityToolkit/Windows'
    Add-File "$packages\communitytoolkit.winui.controls.settingscontrols\$toolkit\License.md"

    Add-Heading 'SQLite' 'https://sqlite.org'
    $null = $out.AppendLine('SQLite is in the public domain: https://sqlite.org/copyright.html').AppendLine()

    Add-Heading 'SQLitePCLRaw (Apache License 2.0)' 'https://github.com/ericsink/SQLitePCL.raw'
    Add-Url 'https://raw.githubusercontent.com/ericsink/SQLitePCL.raw/main/LICENSE.TXT'

    Add-Heading "Serilog $(Get-PinnedVersion 'Serilog') and Serilog.Sinks.File $(Get-PinnedVersion 'Serilog.Sinks.File') (Apache License 2.0)" 'https://github.com/serilog'
    Add-Url 'https://raw.githubusercontent.com/serilog/serilog/main/LICENSE'

    $target = Join-Path $root 'THIRD-PARTY-NOTICES.txt'
    [IO.File]::WriteAllText($target, $out.ToString().Replace("`r`n", "`n"))
    Write-Host "Wrote $target"
}
finally {
    Remove-Item $temp -Recurse -Force
}
