<#
.SYNOPSIS
    Builds what a GitHub Release carries, in artifacts\release: the setup program, a portable zip
    and their SHA-256 checksums. Needs the Visual Studio C++ workload.
.EXAMPLE
    .\tools\release.ps1
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'

$root = Split-Path $PSScriptRoot
$output = Join-Path $root 'artifacts\release'
$app = Join-Path $root 'artifacts\release-app'

# Inno Setup's compiler, pinned. Nothing is installed: it runs from artifacts.
$innoVersion = '7.1.1'
$innoHash = '116CC1548C861F2F9BB9AEF9B3017ED834E49804B6435853A8B6BA2E8F76BA67'
$inno = Join-Path $root "artifacts\tools\innosetup-$innoVersion"

Push-Location $root
try {
    $version = "$(([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version)".Trim()

    if (-not (Test-Path native\qpdf\qpdf30.dll)) { & .\tools\get-qpdf.ps1 }
    foreach ($folder in $output, $app) {
        if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
        New-Item -ItemType Directory $folder | Out-Null
    }

    # The native linker is located with vswhere, which lives beside the Visual Studio installer.
    $env:Path += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
    & dotnet publish src\VitraPdf.App --configuration Release -p:Platform=x64 --output $app
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Get-ChildItem $app -Recurse -Filter *.pdb | Remove-Item
    Copy-Item LICENSE, THIRD-PARTY-NOTICES.txt $app

    $zip = Join-Path $output "VitraPDF-$version-x64-portable.zip"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, 'Optimal', $false)

    $compiler = Join-Path $inno 'tools\ISCC.exe'
    if (-not (Test-Path $compiler)) {
        New-Item -ItemType Directory -Force $inno | Out-Null
        $package = Join-Path $inno 'package.zip'
        Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/tools.innosetup/$innoVersion/tools.innosetup.$innoVersion.nupkg" -OutFile $package -UseBasicParsing
        if ((Get-FileHash $package -Algorithm SHA256).Hash -ne $innoHash) { Remove-Item $package; throw 'Inno Setup checksum mismatch' }
        Expand-Archive $package $inno -Force
    }
    & $compiler /Qp "/DVersion=$version" "/DSource=$app" "/DOutput=$output" assets\installer\VitraPDF.iss
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $sums = Get-ChildItem $output -File | Sort-Object Name | ForEach-Object {
        "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)"
    }
    [IO.File]::WriteAllText((Join-Path $output 'SHA256SUMS.txt'), ($sums -join "`n") + "`n")
    Get-ChildItem $output | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
}
finally {
    Pop-Location
}
