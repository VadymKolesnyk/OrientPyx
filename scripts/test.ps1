# Runs the OrientPyx tests from PowerShell through scripts/test.cs, a .NET file-based app (options documented there):
#   ./scripts/test.ps1 <name>... | --full | --build   [--no-build]
# Runs a copy named by the file's content: `dotnet run` rebuilds a changed file in place, which fails while another
# session's run still holds the old build — each version gets its own folder (and build cache) instead.
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'scripts/test.cs'
$hash = (Get-FileHash $source -Algorithm SHA1).Hash.Substring(0, 12)
$dir = Join-Path ([IO.Path]::GetTempPath()) "orientpyx-test-runner/$hash"
$runner = Join-Path $dir 'test.cs'
if (-not (Test-Path $runner)) {
    New-Item -ItemType Directory -Force $dir | Out-Null
    Copy-Item $source "$runner.$PID"
    Move-Item -Force "$runner.$PID" $runner
}
Push-Location $root
try {
    & dotnet run --file $runner '--' @args
    $code = $LASTEXITCODE
}
finally { Pop-Location }
exit $code
