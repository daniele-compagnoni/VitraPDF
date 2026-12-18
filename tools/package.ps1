<#
.SYNOPSIS
    Builds VitraPDF as an MSIX package in artifacts. Needs the Visual Studio C++ workload.
.EXAMPLE
    .\tools\package.ps1
    Makes artifacts\VitraPDF-<version>-x64.msix. It is not signed, so Windows will not install it as it is.
    It is the file to upload to the Microsoft Store, which signs it. Who the package says it is comes
    from assets\msix\identity.json: copy the values from Partner Center, under Product identity.
.EXAMPLE
    .\tools\package.ps1 -Install
    Also installs the build for your account, straight from artifacts\package. Needs Developer Mode.
.EXAMPLE
    .\tools\package.ps1 -Uninstall
    Takes it off again.
#>
param(
    [switch]$Install,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$stage = Join-Path $root 'artifacts\package'
$identity = Get-Content (Join-Path $root 'assets\msix\identity.json') -Raw -Encoding UTF8 | ConvertFrom-Json

if ($Uninstall) {
    Get-AppxPackage -Name $identity.name | Remove-AppxPackage
    Write-Host 'VitraPDF is not installed.'
    return
}

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

Push-Location $root
try {
    if (-not (Test-Path native\qpdf\qpdf30.dll)) { & .\tools\get-qpdf.ps1 }
    # A development install runs from this folder, so it has to go before the folder can.
    if (Get-AppxPackage -Name $identity.name | Where-Object InstallLocation -eq $stage) {
        if (-not $Install) { throw 'VitraPDF is installed from artifacts\package. Run with -Uninstall first, or with -Install to replace it.' }
        Get-AppxPackage -Name $identity.name | Remove-AppxPackage -PreserveApplicationData
    }
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }

    # The native linker is located with vswhere, which lives beside the Visual Studio installer.
    $env:Path += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
    Invoke-Dotnet publish src\VitraPdf.App --configuration Release -p:Platform=x64 --output $stage
    $extension = Join-Path $root 'artifacts\shell-extension'
    Invoke-Dotnet publish src\VitraPdf.ShellExtension --configuration Release -p:Platform=x64 --output $extension
    Copy-Item (Join-Path $extension 'VitraPdf.ShellExtension.dll') $stage
    Get-ChildItem $stage -Recurse -Filter *.pdb | Remove-Item
    Copy-Item LICENSE, THIRD-PARTY-NOTICES.txt $stage

    # A packaged app's strings and XAML are looked up in resources.pri.
    Copy-Item (Join-Path $stage 'VitraPDF.pri') (Join-Path $stage 'resources.pri')
    New-Item -ItemType Directory -Force (Join-Path $stage 'Assets') | Out-Null
    Copy-Item assets\msix\*.png (Join-Path $stage 'Assets')

    $version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version + '.0'
    $manifest = Get-Content assets\msix\AppxManifest.xml -Raw -Encoding UTF8
    $values = @{
        '$VERSION$'                = $version
        '$IDENTITY_NAME$'          = $identity.name
        '$PUBLISHER$'              = $identity.publisher
        '$PUBLISHER_DISPLAY_NAME$' = $identity.publisherDisplayName
    }
    foreach ($key in $values.Keys) {
        if (-not $values[$key]) { throw "assets\msix\identity.json is missing a value for $key" }
        $manifest = $manifest.Replace($key, [Security.SecurityElement]::Escape($values[$key]))
    }
    [IO.File]::WriteAllText((Join-Path $stage 'AppxManifest.xml'), $manifest)

    $packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
    $makeappx = Get-ChildItem (Join-Path $packages 'microsoft.windows.sdk.buildtools') -Recurse -Filter makeappx.exe |
        Where-Object FullName -like '*\x64\*' | Sort-Object FullName | Select-Object -Last 1
    if (-not $makeappx) { throw 'makeappx.exe was not found in the Windows SDK build tools package.' }
    $msix = Join-Path $root "artifacts\VitraPDF-$version-x64.msix"
    & $makeappx.FullName pack /d $stage /p $msix /o | Out-String | Tee-Object -Variable said | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Host $said; exit $LASTEXITCODE }
    Write-Host "Made $msix"

    if ($Install) {
        Add-AppxPackage -Register (Join-Path $stage 'AppxManifest.xml')
        Write-Host 'VitraPDF is installed for your account. Remove it with: .\tools\package.ps1 -Uninstall'
    }
}
finally {
    Pop-Location
}
