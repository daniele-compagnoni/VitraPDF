<#
.SYNOPSIS
    Builds VitraPDF and runs the tests.
.EXAMPLE
    .\build.ps1
.EXAMPLE
    .\build.ps1 -Configuration Debug -Run
.EXAMPLE
    .\build.ps1 -Publish
    Also makes the native (NativeAOT) build in artifacts\publish. Needs the Visual Studio C++ workload.
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$Run,
    [switch]$Publish
)

$ErrorActionPreference = 'Stop'

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

Push-Location $PSScriptRoot
try {
    if (-not (Test-Path native\qpdf\qpdf30.dll)) { & .\tools\get-qpdf.ps1 }
    Invoke-Dotnet build VitraPDF.slnx --configuration $Configuration -p:Platform=x64
    Invoke-Dotnet test --solution VitraPDF.slnx --configuration $Configuration -p:Platform=x64 --no-build

    if ($Publish) {
        # The native linker is located with vswhere, which lives beside the Visual Studio installer.
        $env:Path += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
        Invoke-Dotnet publish src\VitraPdf.App --configuration Release -p:Platform=x64 --output artifacts\publish
    }

    if ($Run) {
        Invoke-Dotnet run --project src\VitraPdf.App --configuration $Configuration -p:Platform=x64 --no-build
    }
}
finally {
    Pop-Location
}
