<#
.SYNOPSIS
    Builds OrientPyx and starts it from a copy in artifacts\run, so the running app never holds the files the agents'
    builds and test runs write (src\OrientPyx.Presentation\bin). The build and the copy run under the shared build lock
    (Global\OrientPyxBuildLock, as scripts/test.sh and scripts/locked-build.ps1), so they never overlap another build.

.DESCRIPTION
    The copy keeps the dev build's data: artifacts\run\data and artifacts\run\events are junctions to the data and
    events folders of src\OrientPyx.Presentation\bin\Debug\net10.0, so it sees the same settings and competitions as
    `dotnet run --project src/OrientPyx.Presentation`. Close the running copy before the next build (its files are in use).

.EXAMPLE
    ./scripts/run.ps1            # build, copy, start
    ./scripts/run.ps1 -NoBuild   # start the last copy again
#>
param(
    [switch]$NoBuild,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$AppArgs
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $repo 'src\OrientPyx.Presentation\bin\Debug\net10.0'
$run = Join-Path $repo 'artifacts\run'
$exe = Join-Path $run 'OrientPyx.exe'

if (-not $NoBuild) {
    # A running copy holds its files: the new build could not be copied over it.
    $running = @(Get-Process -Name OrientPyx -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })
    if ($running.Count -gt 0) {
        Write-Host "OrientPyx from artifacts\run is running (PID $($running.Id -join ', ')): close it first." -ForegroundColor Yellow
        exit 1
    }

    $mutex = New-Object System.Threading.Mutex($false, 'Global\OrientPyxBuildLock')
    try {
        try {
            if (-not $mutex.WaitOne(0)) {
                Write-Host 'Waiting for the build lock (another session is building)...'
                [void]$mutex.WaitOne()
            }
        }
        catch [System.Threading.AbandonedMutexException] { } # its holder died; the lock is ours now

        Push-Location $repo
        try {
            & dotnet build src/OrientPyx.Presentation -nologo -v q -clp:ErrorsOnly
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        }
        finally { Pop-Location }

        # Still under the lock, so no other build rewrites bin\ halfway through the copy. The data stays where it is
        # (junctions below); views-default.json is the copy's own once it exists.
        $null = robocopy $bin $run /E /XD (Join-Path $bin 'data') (Join-Path $bin 'events') /XF crash.log views-default.json /NFL /NDL /NJH /NJS /NP
        if ($LASTEXITCODE -ge 8) {
            Write-Host "Copying the build to $run failed (robocopy exit $LASTEXITCODE)." -ForegroundColor Red
            exit 1
        }
    }
    finally {
        $mutex.ReleaseMutex()
        $mutex.Dispose()
    }
}

if (-not (Test-Path $exe)) {
    Write-Host 'No copy in artifacts\run yet: run without -NoBuild.' -ForegroundColor Red
    exit 1
}

foreach ($name in 'data', 'events') {
    $link = Join-Path $run $name
    if (-not (Test-Path $link)) {
        $target = Join-Path $bin $name
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        New-Item -ItemType Junction -Path $link -Target $target | Out-Null
    }
}
$views = Join-Path $run 'views-default.json'
if (-not (Test-Path $views) -and (Test-Path (Join-Path $bin 'views-default.json'))) {
    Copy-Item (Join-Path $bin 'views-default.json') $views
}

$start = @{ FilePath = $exe; WorkingDirectory = $run }
if ($AppArgs) { $start.ArgumentList = $AppArgs }
Start-Process @start
exit 0 # not robocopy's «files copied» (1)
