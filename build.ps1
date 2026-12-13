<#
.SYNOPSIS
    Builds VitraPDF and runs the tests.
.EXAMPLE
    .\build.ps1
.EXAMPLE
    .\build.ps1 -Configuration Debug -Run
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$Run
)

$ErrorActionPreference = 'Stop'

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

Push-Location $PSScriptRoot
try {
    Invoke-Dotnet build VitraPDF.slnx --configuration $Configuration -p:Platform=x64
    Invoke-Dotnet test --solution VitraPDF.slnx --configuration $Configuration -p:Platform=x64 --no-build

    if ($Run) {
        Invoke-Dotnet run --project src\VitraPdf.App --configuration $Configuration -p:Platform=x64 --no-build
    }
}
finally {
    Pop-Location
}
