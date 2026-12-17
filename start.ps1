$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path

# PanGen is its own native Windows app. The exe starts ComfyUI and
# the invisible local backend behind the scenes (or reuses them if they are
# already up), waits for them, and opens its own window. This script never
# starts the backend on its own and never opens a browser - without the
# exe there is no interface to show.
$Exe = Join-Path $Root "PanGen.exe"
if (Test-Path $Exe) {
    Start-Process -FilePath $Exe -WorkingDirectory $Root
    exit 0
}

Write-Host "PanGen.exe is not in this folder, so there is no app window to open." -ForegroundColor Yellow
Write-Host "Run PanGen-Setup-2.0-beta.1.exe and point it at this folder. Finished model"
Write-Host "downloads are skipped, and your output is kept."
Read-Host "Press Enter to close"
exit 1
