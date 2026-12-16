# OPTIONAL: downloads ONLY the higher-quality FLUX.1 Fill Q8_0 model
# (12.7 GB) into an existing 16GB install, so it appears in the app model
# chooser. In a real 16GB test Q8_0 was still on
# pass 1 of 16 after 300 seconds, almost certainly VRAM spilling.
# No reinstall, resume supported, nothing deleted.
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $Root
$ConfigPath = Join-Path $Root "install.json"
if (-not (Test-Path $ConfigPath)) { throw "install.json not found. Put this script in your existing generator folder." }
$Config = Get-Content $ConfigPath -Raw | ConvertFrom-Json
if ($Config.profile -like "amd-*") { throw "Q8_0 is disabled on every AMD beta profile. Nothing was changed." }
if ($Config.profile -ne "16gb") { throw "Q8_0 is for the Nvidia 16 GB profile only." }
Write-Host "Warning: Q8_0 is the best-quality quant but may be extremely slow on 16GB. Qwen 2.1 Outpaint is the recommended default when installed."
Write-Host "FLUX.1 Fill is under the FLUX.1-dev Non-Commercial License, same as your current model."
$Answer = Read-Host "Type YES if you have accepted it at huggingface.co/black-forest-labs/FLUX.1-Fill-dev"
if ($Answer -ne "YES") { throw "Stopped. No download started." }
$File = "flux1-fill-dev-Q8_0.gguf"
$Url = "https://huggingface.co/YarvixPA/FLUX.1-Fill-dev-GGUF/resolve/main/$File"
$UnetDir = Join-Path $Config.comfy_dir "models\unet"
$DiffusionDir = Join-Path $Config.comfy_dir "models\diffusion_models"
New-Item -ItemType Directory -Force -Path $UnetDir, $DiffusionDir | Out-Null
$Destination = Join-Path $UnetDir $File
if (Test-Path "$Destination.lgdownload.json") { throw "A segmented download of this file is already in progress from Setup or Models, and this older script cannot safely continue it. Run PanGen-Setup-1.6-beta.1.exe (same folder and choices) or use Models in the app - the partial resumes there." }
Write-Host "Downloading or resuming $File (12.7 GB)..."
& curl.exe --fail --location --retry 5 --retry-delay 5 --continue-at - --output $Destination $Url
if ($LASTEXITCODE -ne 0) { throw "Download failed (curl exit $LASTEXITCODE). Run this again to resume." }
if ((Get-Item $Destination).Length -lt 12000000000) { throw "Downloaded file is suspiciously small: $Destination" }
$Link = Join-Path $DiffusionDir $File
if (-not (Test-Path $Link)) {
    try { New-Item -ItemType HardLink -Path $Link -Target $Destination | Out-Null }
    catch { Write-Host "Hard link skipped; ComfyUI-GGUF also reads models\unet." }
}
Write-Host ""
Write-Host "Done. Q8_0 will now appear in the app model chooser. Start the generator again."
