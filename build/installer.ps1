<#
.SYNOPSIS
    Builds OrientPyx-win-Installer.exe: a wizard that asks for the install folder and runs Velopack's Setup.exe into it.

.DESCRIPTION
    Wraps the finished <ReleaseDir>/OrientPyx-win-Setup.exe (so run it after build/publish.ps1, and in the signed build
    after Setup.exe came back signed) with Inno Setup: build/installer/OrientPyx.iss. The wizard is not part of the
    Velopack feed: installed copies update the same way whichever installer was used.

    Requires Inno Setup 6.3+:  choco install innosetup

.EXAMPLE
    ./build/publish.ps1 -Version 1.4.0
    ./build/installer.ps1 -Version 1.4.0
#>
param(
    [Parameter(Mandatory = $true)] [string] $Version,
    [string] $ReleaseDir
)

$ErrorActionPreference = 'Stop'

$outDir = if ($ReleaseDir) { [System.IO.Path]::GetFullPath($ReleaseDir) } else { Join-Path $PSScriptRoot 'releases' }
$setup = Join-Path $outDir 'OrientPyx-win-Setup.exe'
if (-not (Test-Path -LiteralPath $setup)) { throw "$setup not found: run build/publish.ps1 first." }

$iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
if (-not $iscc) {
    $iscc = @(${env:ProgramFiles(x86)}, $env:ProgramFiles, (Join-Path $env:LOCALAPPDATA 'Programs')) |
        Where-Object { $_ } | ForEach-Object { Join-Path $_ 'Inno Setup 6/ISCC.exe' } |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $iscc) { throw 'Inno Setup 6 not found. Install it with:  choco install innosetup' }

& $iscc "/DAppVersion=$Version" "/DSetupExe=$setup" "/DOutDir=$outDir" (Join-Path $PSScriptRoot 'installer/OrientPyx.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed.' }
Write-Host "Installer ready: $(Join-Path $outDir 'OrientPyx-win-Installer.exe')" -ForegroundColor Green
