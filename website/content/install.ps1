# Installs the latest OrientPyx on Windows with one command (published with the documentation site):
#   powershell -c "irm https://vadymkolesnyk.github.io/OrientPyx/install.ps1 | iex"
# Opens the usual installer with its folder page. -Silent asks nothing: the default folder, or the folder of the copy
# already installed; then starts the program:
#   powershell -c "& ([scriptblock]::Create((irm https://vadymkolesnyk.github.io/OrientPyx/install.ps1))) -Silent"
# A file downloaded this way has no "from the internet" mark, so SmartScreen does not stop it.
# ASCII only: Windows PowerShell 5.1 may decode the downloaded text as Latin-1. No "exit": iex would close the window.
param([switch]$Silent)

& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'    # the progress bar makes 5.1 downloads many times slower
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

    if (Get-Process -Name OrientPyx -ErrorAction SilentlyContinue) {
        throw 'OrientPyx is running. Close it and run the command again.'
    }

    $installer = Join-Path $env:TEMP "OrientPyx-Installer-$([guid]::NewGuid().ToString('N')).exe"
    try {
        Write-Host 'Downloading OrientPyx...'
        Invoke-WebRequest -UseBasicParsing -OutFile $installer -Uri 'https://github.com/VadymKolesnyk/OrientPyx/releases/latest/download/OrientPyx-win-Installer.exe'

        Write-Host 'Installing...'
        $options = @('/NORESTART')
        if ($Silent) { $options += '/VERYSILENT', '/SUPPRESSMSGBOXES' }
        # Not -Wait: it also waits for the program the installer's last page starts. Reading Handle keeps ExitCode available.
        $run = Start-Process -FilePath $installer -ArgumentList $options -PassThru
        $null = $run.Handle
        $run.WaitForExit()
        if (-not $Silent -and $run.ExitCode -in 2, 5) {    # Inno Setup: cancelled by the user
            Write-Host 'Cancelled.'
            return
        }
        if ($run.ExitCode -ne 0) { throw "OrientPyx could not be installed (code $($run.ExitCode))." }
    }
    finally {
        Remove-Item $installer -Force -ErrorAction SilentlyContinue
    }

    if (-not $Silent) { return }    # the installer's last page offers to start the program

    $entry = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\OrientPyx' -ErrorAction SilentlyContinue
    $folder = if ($entry.InstallLocation) { $entry.InstallLocation.Trim('"') } else { Join-Path $env:LOCALAPPDATA 'OrientPyx' }
    Write-Host "Done: $folder"
    Start-Process (Join-Path $folder 'OrientPyx.exe')
}
