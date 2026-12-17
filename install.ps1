# PanGen 2.0-beta.1 installer
# Downloads official ComfyUI portable (Nvidia) and only the model files for
# the modes chosen below. Nothing is uploaded anywhere.
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $Root

function Write-Step {
    param([string]$Text)
    Write-Host ""
    Write-Host "=== $Text ===" -ForegroundColor Cyan
}

function Get-RemoteLength {
    # Exact size from the server (HEAD request), or 0 if it will not say.
    # This matters: a partial 9 GB file can pass a minimum-size check, so
    # "already downloaded" must mean exactly the right number of bytes.
    param([string]$Url)
    $Length = 0
    $Headers = & curl.exe --silent --head --location --retry 3 --retry-delay 2 $Url
    if ($LASTEXITCODE -ne 0) { return 0 }
    foreach ($Line in $Headers) {
        if ($Line -match "^\s*content-length:\s*(\d+)\s*$") {
            # Redirects print their own small lengths first; the last
            # non-zero one belongs to the actual file.
            if ([long]$Matches[1] -gt 0) { $Length = [long]$Matches[1] }
        }
    }
    return $Length
}

function Format-Size {
    param([long]$Bytes)
    if ($Bytes -ge 1GB) { return ("{0:N2} GB" -f ($Bytes / 1GB)) }
    return ("{0:N0} MB" -f ($Bytes / 1MB))
}

function Test-DownloadComplete {
    # Returns $true only when the file is provably finished: exact remote
    # size when the server gives one. Throws if the local file is bigger
    # than the remote one, which resume cannot fix.
    param(
        [string]$Destination,
        [long]$RemoteBytes,
        [long]$MinimumBytes
    )
    if (Test-Path "$Destination.lgdownload.json") {
        throw "A segmented download of this file is already in progress from Setup or Models, and this older script cannot safely continue it. Run PanGen-Setup-2.0-beta.1.exe (same folder and choices) or use Models in the app - the partial resumes there: $Destination"
    }
    if (-not (Test-Path $Destination)) { return $false }
    $Local = (Get-Item $Destination).Length
    if ($RemoteBytes -gt 0) {
        if ($Local -gt $RemoteBytes) {
            throw "Local file is larger than the server copy, so it cannot be resumed safely. Delete it and run Install.bat again: $Destination"
        }
        return ($Local -eq $RemoteBytes)
    }
    # Server would not give a size: never skip on a guess. curl resume
    # below will fetch whatever is missing (or nothing, if complete).
    return $false
}

function Confirm-Download {
    param(
        [string]$Destination,
        [long]$RemoteBytes,
        [long]$MinimumBytes
    )
    if (-not (Test-Path $Destination)) { return "file is missing" }
    $Local = (Get-Item $Destination).Length
    if ($RemoteBytes -gt 0 -and $Local -ne $RemoteBytes) {
        return "size is $Local bytes, server says $RemoteBytes"
    }
    if ($Local -lt $MinimumBytes) {
        return "file is suspiciously small, so it may be an error page"
    }
    return ""
}

function Download-File {
    param(
        [string]$Url,
        [string]$Destination,
        [long]$MinimumBytes = 1000000
    )
    $Folder = Split-Path -Parent $Destination
    New-Item -ItemType Directory -Force -Path $Folder | Out-Null
    $RemoteBytes = Get-RemoteLength -Url $Url
    if (Test-DownloadComplete -Destination $Destination -RemoteBytes $RemoteBytes -MinimumBytes $MinimumBytes) {
        Write-Host "Already downloaded (exact size): $Destination"
        return
    }
    if (Test-Path $Destination) {
        Write-Host ("Resuming {0} from {1}" -f (Split-Path -Leaf $Destination), (Format-Size (Get-Item $Destination).Length))
    }
    Write-Host "Downloading $Url"
    Write-Host "         to $Destination"
    & curl.exe --fail --location --retry 5 --retry-delay 5 --continue-at - --output $Destination $Url
    if ($LASTEXITCODE -ne 0) {
        throw "Download failed (curl exit $LASTEXITCODE): $Url - run Install.bat again and it will resume, not start over."
    }
    $Problem = Confirm-Download -Destination $Destination -RemoteBytes $RemoteBytes -MinimumBytes $MinimumBytes
    if ($Problem -ne "") { throw "Download problem ($Problem): $Destination" }
}

function Download-FilesParallel {
    # Several independent files at once, one ordinary connection each.
    # Same URLs, same resume (--continue-at -), same destinations as the
    # old one-at-a-time installer, so partial downloads carry over.
    # Uses Start-Job, which works in Windows PowerShell 5.1.
    param(
        [array]$Items,
        [int]$MaxConcurrent = 4
    )
    $Queue = New-Object System.Collections.ArrayList
    foreach ($Item in $Items) {
        $Folder = Split-Path -Parent $Item.Destination
        New-Item -ItemType Directory -Force -Path $Folder | Out-Null
        $Item.RemoteBytes = Get-RemoteLength -Url $Item.Url
        if (Test-DownloadComplete -Destination $Item.Destination -RemoteBytes $Item.RemoteBytes -MinimumBytes $Item.MinimumBytes) {
            Write-Host ("Already downloaded (exact size): {0}" -f (Split-Path -Leaf $Item.Destination))
        } else {
            if (Test-Path $Item.Destination) {
                Write-Host ("Will resume {0} from {1}" -f (Split-Path -Leaf $Item.Destination), (Format-Size (Get-Item $Item.Destination).Length))
            }
            [void]$Queue.Add($Item)
        }
    }
    if ($Queue.Count -eq 0) { return }
    Write-Host ("Downloading {0} files, up to {1} at a time. Progress every 15 seconds; the server may still cap the total speed." -f $Queue.Count, $MaxConcurrent)

    $Running = New-Object System.Collections.ArrayList
    $Failures = New-Object System.Collections.ArrayList
    $Tick = 0
    while ($Queue.Count -gt 0 -or $Running.Count -gt 0) {
        while ($Queue.Count -gt 0 -and $Running.Count -lt $MaxConcurrent) {
            $Item = $Queue[0]
            $Queue.RemoveAt(0)
            $Job = Start-Job -ScriptBlock {
                param($Url, $Destination)
                $ErrorActionPreference = "Continue"
                $Output = & curl.exe --fail --location --retry 5 --retry-delay 5 --continue-at - --silent --show-error --output $Destination $Url 2>&1
                $Code = $LASTEXITCODE
                [pscustomobject]@{ ExitCode = $Code; Output = (($Output | Out-String).Trim()) }
            } -ArgumentList $Item.Url, $Item.Destination
            [void]$Running.Add(@{ Item = $Item; Job = $Job })
            Write-Host ("Started: {0}" -f (Split-Path -Leaf $Item.Destination))
        }
        Start-Sleep -Seconds 5
        $Tick++
        # NotStarted/Running jobs stay; only truly finished ones are collected.
        $Done = @($Running | Where-Object { $_.Job.State -in @("Completed", "Failed", "Stopped") })
        foreach ($Entry in $Done) {
            $Item = $Entry.Item
            $Name = Split-Path -Leaf $Item.Destination
            $Result = Receive-Job -Job $Entry.Job -ErrorAction SilentlyContinue
            Remove-Job -Job $Entry.Job -Force -ErrorAction SilentlyContinue
            [void]$Running.Remove($Entry)
            if (-not $Result -or $Result.ExitCode -ne 0) {
                $Detail = if ($Result) { "curl exit $($Result.ExitCode). $($Result.Output)" } else { "download job did not report a result" }
                [void]$Failures.Add("${Name}: $Detail")
                Write-Host ("FAILED: {0} ({1})" -f $Name, $Detail) -ForegroundColor Red
                continue
            }
            $Problem = Confirm-Download -Destination $Item.Destination -RemoteBytes $Item.RemoteBytes -MinimumBytes $Item.MinimumBytes
            if ($Problem -ne "") {
                [void]$Failures.Add("${Name}: $Problem")
                Write-Host ("FAILED: {0} ({1})" -f $Name, $Problem) -ForegroundColor Red
            } else {
                Write-Host ("Finished: {0} ({1})" -f $Name, (Format-Size (Get-Item $Item.Destination).Length)) -ForegroundColor Green
            }
        }
        if ($Tick % 3 -eq 0 -and $Running.Count -gt 0) {
            foreach ($Entry in $Running) {
                $Item = $Entry.Item
                $Name = Split-Path -Leaf $Item.Destination
                $Local = if (Test-Path $Item.Destination) { (Get-Item $Item.Destination).Length } else { 0 }
                if ($Item.RemoteBytes -gt 0) {
                    $Percent = [math]::Floor(100 * $Local / $Item.RemoteBytes)
                    Write-Host ("  {0}: {1} of {2} ({3}%)" -f $Name, (Format-Size $Local), (Format-Size $Item.RemoteBytes), $Percent)
                } else {
                    Write-Host ("  {0}: {1} so far" -f $Name, (Format-Size $Local))
                }
            }
        }
    }
    if ($Failures.Count -gt 0) {
        throw ("Some downloads failed:`n  " + ($Failures -join "`n  ") + "`nRun Install.bat again with the same choices - finished files are skipped and partials resume.")
    }
}

Write-Host "PanGen 2.0-beta.1 - one-time setup" -ForegroundColor Green
Write-Host "This legacy script is Nvidia-only. For AMD 8 GB / AMD 12 GB / AMD 16 GB beta profiles, close this and run PanGen-Setup-2.0-beta.1.exe instead."
Write-Host "PanGen is its own native Windows app; ComfyUI and a local backend"
Write-Host "run behind the scenes, and the models download separately below."
Write-Host "You need a current Nvidia driver. Disk needed depends on the GPU profile below."
Write-Host ""

Write-Step "Graphics card profile"
$GpuName = "Unknown Nvidia GPU"
$VramMiB = 0
$SmiCommand = Get-Command nvidia-smi.exe -ErrorAction SilentlyContinue
$SmiPath = if ($SmiCommand) { $SmiCommand.Source } else { Join-Path $env:SystemRoot "System32\nvidia-smi.exe" }
if (Test-Path $SmiPath) {
    try {
        $Line = (& $SmiPath --query-gpu=name,memory.total --format=csv,noheader,nounits | Select-Object -First 1)
        if ($Line -match "^(.+),\s*(\d+)\s*$") {
            $GpuName = $Matches[1].Trim()
            $VramMiB = [int]$Matches[2]
        }
    } catch {
        Write-Host "nvidia-smi was found but could not be read; choose a profile manually." -ForegroundColor Yellow
    }
}
# >=14,000 MiB = 16GB; >=11,500 = 12GB (3060 12GB ~12,282; 10/11GB cards
# stay 8GB); otherwise the safe 8GB profile.
$Profile = if ($VramMiB -ge 14000) { "16gb" } elseif ($VramMiB -ge 11500) { "12gb" } else { "8gb" }
# An existing install knows its own profile; a detection failure must
# never silently downgrade it.  The override prompt below still wins.
$SavedConfig = Join-Path $Root "install.json"
if (Test-Path $SavedConfig) {
    try {
        $SavedProfile = (Get-Content $SavedConfig -Raw | ConvertFrom-Json).profile
        if ($SavedProfile -like "amd-*") { throw "This is an AMD beta install. This legacy script is Nvidia-only; run PanGen-Setup-2.0-beta.1.exe instead. Nothing was changed." }
        if ($SavedProfile -in @("16gb", "12gb", "8gb")) {
            $Profile = $SavedProfile
            Write-Host "Profile restored from this install: $Profile"
        }
    } catch { Write-Host "Existing install.json could not be read; using the detected profile." -ForegroundColor Yellow }
}
if ($VramMiB -gt 0) {
    Write-Host "Detected: $GpuName, $VramMiB MiB VRAM"
} else {
    Write-Host "Could not detect VRAM with nvidia-smi. Defaulting to the safe 8GB profile." -ForegroundColor Yellow
}
Write-Host "Selected profile: $Profile"
Write-Host "  16gb = FLUX Fill Q6_K recommended (Q8_0 can spill and crawl on 16GB), Full Res iPhone/iPad attempts"
Write-Host "  12gb = FLUX Fill Q3_K_S, larger Klein/Extend sizes, CPU text encoders, tiled VAE; optional Qwen Edit in Setup/Models, no Qwen wallpaper"
Write-Host "  8gb  = FLUX Fill Q3_K_S, CPU text encoders, tiled VAE, smaller native resolutions"
$Override = Read-Host "Press Enter to keep $Profile, or type 8, 12 or 16 to override"
if ($Override -eq "8") { $Profile = "8gb" }
elseif ($Override -eq "12") { $Profile = "12gb" }
elseif ($Override -eq "16") { $Profile = "16gb" }
elseif ($Override -ne "") { throw "Please type 8, 12, 16, or just press Enter." }

if ($Profile -eq "16gb") {
    $ModelFile = "flux1-fill-dev-Q6_K.gguf"; $ModelMinimum = 9000000000
    $WallpaperModelText = "about 15.6 GB"
} else {
    $ModelFile = "flux1-fill-dev-Q3_K_S.gguf"; $ModelMinimum = 4800000000
    $WallpaperModelText = "about 11.0 GB"
    Write-Host "$Profile note: 32 GB system RAM is strongly recommended. 16 GB RAM may work but can swap to disk and crawl." -ForegroundColor Yellow
}

Write-Step "What do you want to install?"
Write-Host "  1 = Everything: Wallpaper + Logo + General (press Enter)"
Write-Host "  2 = Logo + General only - best for pinball logos; skips the"
Write-Host "      wallpaper model and its Hugging Face licence step"
Write-Host "  3 = Wallpaper only"
$ModeAnswer = Read-Host "Type 1, 2, or 3"
if ($ModeAnswer -eq "" -or $ModeAnswer -eq "1") {
    $InstallWallpaper = $true; $InstallLogo = $true; $InstallMode = "all"
} elseif ($ModeAnswer -eq "2") {
    $InstallWallpaper = $false; $InstallLogo = $true; $InstallMode = "logo_general"
} elseif ($ModeAnswer -eq "3") {
    $InstallWallpaper = $true; $InstallLogo = $false; $InstallMode = "wallpaper"
} else {
    throw "Please type 1, 2, 3, or just press Enter."
}

if ($InstallMode -eq "all" -and $Profile -eq "16gb") {
    $DiskText = "roughly 58 GB"; $DiskWarningGB = 53
} elseif ($InstallMode -eq "all") {
    $DiskText = "roughly 53 GB"; $DiskWarningGB = 48
} elseif ($InstallMode -eq "logo_general") {
    $DiskText = "roughly 25 GB"; $DiskWarningGB = 22
} elseif ($Profile -eq "16gb") {
    $DiskText = "roughly 42 GB"; $DiskWarningGB = 35
} else {
    $DiskText = "roughly 40 GB"; $DiskWarningGB = 35
}
Write-Host "Using $Profile profile. Have $DiskText free on this drive."
if ($InstallWallpaper) { Write-Host "Wallpaper model files: $WallpaperModelText ($ModelFile)." }
if ($InstallLogo) { Write-Host "Logo/General model files: about 12.5 GB (FLUX.2 Klein 4B, Apache 2.0)." }
$InstallQwen = $false
if ($InstallWallpaper -and $Profile -eq "16gb") {
    Write-Host ""
    Write-Host "Recommended Qwen 2.1 Outpaint + Edit, about 17.6 GB."
    Write-Host "Training-prompt staged v2 is the default. The same pack keeps"
    Write-Host "the original-prompt v7 fallback and the older v1 big-zoom-out"
    Write-Host "LoRA test (one softer about-1 MP pass). V1 is never chosen"
    Write-Host "automatically. FLUX Q6_K is fallback."
    Write-Host "Qwen Research License (NON-COMMERCIAL use only). Weights are"
    Write-Host "downloaded separately and are never bundled. You can also add"
    Write-Host "the pack later any time with Download Qwen Model.bat."
    $QwenAnswer = Read-Host "Add Qwen 2.1 Outpaint now? Type YES, or press Enter to skip"
    $InstallQwen = ($QwenAnswer -eq "YES")
}
Write-Host "Only the selected modes will be downloaded. Run Install.bat again later to change modes."

$Drive = Get-PSDrive -Name ([System.IO.Path]::GetPathRoot($Root).Substring(0,1))
if ($Drive.Free -lt ($DiskWarningGB * 1GB)) {
    Write-Host "WARNING: less than $DiskWarningGB GB appears free on this drive." -ForegroundColor Yellow
    $Answer = Read-Host "Continue anyway? Type YES"
    if ($Answer -ne "YES") { exit 1 }
}

if ($InstallWallpaper) {
Write-Step "FLUX.1 Fill licence - please read this"
Write-Host "FLUX.1 Fill [dev] is under the Black Forest Labs FLUX.1-dev"
Write-Host "Non-Commercial License and Acceptable Use Policy. The official"
Write-Host "Hugging Face repo is gated. The GGUF conversion used here does"
Write-Host "NOT remove those terms."
Write-Host ""
Write-Host "Official page: https://huggingface.co/black-forest-labs/FLUX.1-Fill-dev"
Write-Host "Licence:       https://huggingface.co/black-forest-labs/FLUX.1-Fill-dev/blob/main/LICENSE.md"
Write-Host ""
# Address printed only, never opened: nothing in this program launches a
# browser or a web page, not even for a licence.
Write-Host "Copy the official page address above, sign in there and accept the licence."
$Accepted = Read-Host "Have you accepted the FLUX.1-dev Non-Commercial License? Type YES to continue"
if ($Accepted -ne "YES") {
    Write-Host "Stopping. No model was downloaded."
    exit 1
}
}

Write-Step "ComfyUI portable (official Nvidia build)"
$Archive = Join-Path $Root "downloads\ComfyUI_windows_portable_nvidia.7z"
Download-File -Url "https://github.com/Comfy-Org/ComfyUI/releases/latest/download/ComfyUI_windows_portable_nvidia.7z" -Destination $Archive -MinimumBytes 500000000

$MainPy = Get-ChildItem -Path $Root -Recurse -Filter "main.py" -ErrorAction SilentlyContinue |
    Where-Object { $_.Directory.Name -eq "ComfyUI" } | Select-Object -First 1
if (-not $MainPy) {
    Write-Host "Extracting ComfyUI. This can take a while..."
    & tar.exe -xf $Archive -C $Root
    if ($LASTEXITCODE -ne 0) {
        $SevenZip = @("C:\Program Files\7-Zip\7z.exe", "C:\Program Files (x86)\7-Zip\7z.exe") |
            Where-Object { Test-Path $_ } | Select-Object -First 1
        if ($SevenZip) {
            & $SevenZip x $Archive "-o$Root" -y
        }
        if ($LASTEXITCODE -ne 0) {
            throw "Could not extract the .7z with Windows tar.exe or 7-Zip. Install 7-Zip from https://www.7-zip.org/ , extract downloads\ComfyUI_windows_portable_nvidia.7z into this folder, then run Install.bat again."
        }
    }
    $MainPy = Get-ChildItem -Path $Root -Recurse -Filter "main.py" |
        Where-Object { $_.Directory.Name -eq "ComfyUI" } | Select-Object -First 1
}
if (-not $MainPy) { throw "ComfyUI main.py was not found after extraction." }
$ComfyDir = $MainPy.Directory.FullName
$PortableDir = Split-Path -Parent $ComfyDir
$Python = Join-Path $PortableDir "python_embeded\python.exe"
if (-not (Test-Path $Python)) {
    $Found = Get-ChildItem -Path $Root -Recurse -Filter "python.exe" |
        Where-Object { $_.Directory.Name -eq "python_embeded" } | Select-Object -First 1
    if (-not $Found) { throw "ComfyUI embedded Python was not found." }
    $Python = $Found.FullName
}
Write-Host "ComfyUI: $ComfyDir"
Write-Host "Python:  $Python"

if ($InstallWallpaper) {
Write-Step "ComfyUI-GGUF custom node"
$NodeDir = Join-Path $ComfyDir "custom_nodes\ComfyUI-GGUF"
if (-not (Test-Path (Join-Path $NodeDir "nodes.py"))) {
    $NodeZip = Join-Path $Root "downloads\ComfyUI-GGUF-main.zip"
    Download-File -Url "https://github.com/city96/ComfyUI-GGUF/archive/refs/heads/main.zip" -Destination $NodeZip -MinimumBytes 10000
    $Temp = Join-Path $Root "downloads\gguf-extract"
    if (Test-Path $Temp) { Remove-Item $Temp -Recurse -Force }
    Expand-Archive -Path $NodeZip -DestinationPath $Temp -Force
    $Extracted = Get-ChildItem -Path $Temp -Directory | Select-Object -First 1
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $NodeDir) | Out-Null
    Move-Item -Path $Extracted.FullName -Destination $NodeDir
}
& $Python -s -m pip install -r (Join-Path $NodeDir "requirements.txt")
if ($LASTEXITCODE -ne 0) { throw "Installing ComfyUI-GGUF requirements failed." }
}
& $Python -s -m pip install Pillow
if ($LASTEXITCODE -ne 0) { throw "Installing Pillow failed." }

$UnetDir = Join-Path $ComfyDir "models\unet"
$TextDir = Join-Path $ComfyDir "models\text_encoders"
$VaeDir  = Join-Path $ComfyDir "models\vae"
$DiffusionDir = Join-Path $ComfyDir "models\diffusion_models"
foreach ($Dir in @($UnetDir, $TextDir, $VaeDir, $DiffusionDir)) {
    New-Item -ItemType Directory -Force -Path $Dir | Out-Null
}
# All selected model files go into one list and download up to 4 at a time
# (largest first). ComfyUI itself was extracted above, before any of this,
# so there is no race on folders; the hard link is made after downloads.
$ModelDownloads = New-Object System.Collections.ArrayList
if ($InstallWallpaper) {
    [void]$ModelDownloads.Add(@{ Url = "https://huggingface.co/YarvixPA/FLUX.1-Fill-dev-GGUF/resolve/main/$ModelFile"; Destination = (Join-Path $UnetDir $ModelFile); MinimumBytes = $ModelMinimum; RemoteBytes = 0 })
    [void]$ModelDownloads.Add(@{ Url = "https://huggingface.co/comfyanonymous/flux_text_encoders/resolve/main/t5xxl_fp8_e4m3fn_scaled.safetensors"; Destination = (Join-Path $TextDir "t5xxl_fp8_e4m3fn_scaled.safetensors"); MinimumBytes = 4500000000; RemoteBytes = 0 })
    [void]$ModelDownloads.Add(@{ Url = "https://huggingface.co/comfyanonymous/flux_text_encoders/resolve/main/clip_l.safetensors"; Destination = (Join-Path $TextDir "clip_l.safetensors"); MinimumBytes = 200000000; RemoteBytes = 0 })
    [void]$ModelDownloads.Add(@{ Url = "https://huggingface.co/Comfy-Org/Lumina_Image_2.0_Repackaged/resolve/main/split_files/vae/ae.safetensors"; Destination = (Join-Path $VaeDir "ae.safetensors"); MinimumBytes = 300000000; RemoteBytes = 0 })
}
if ($InstallLogo) {
    [void]$ModelDownloads.Add(@{ Url = "https://huggingface.co/black-forest-labs/FLUX.2-klein-4b-fp8/resolve/main/flux-2-klein-4b-fp8.safetensors"; Destination = (Join-Path $DiffusionDir "flux-2-klein-4b-fp8.safetensors"); MinimumBytes = 3800000000; RemoteBytes = 0 })
    [void]$ModelDownloads.Add(@{ Url = "https://huggingface.co/Comfy-Org/vae-text-encorder-for-flux-klein-4b/resolve/main/split_files/text_encoders/qwen_3_4b.safetensors"; Destination = (Join-Path $TextDir "qwen_3_4b.safetensors"); MinimumBytes = 7500000000; RemoteBytes = 0 })
    [void]$ModelDownloads.Add(@{ Url = "https://huggingface.co/Comfy-Org/vae-text-encorder-for-flux-klein-4b/resolve/main/split_files/vae/flux2-vae.safetensors"; Destination = (Join-Path $VaeDir "flux2-vae.safetensors"); MinimumBytes = 300000000; RemoteBytes = 0 })
}
if ($InstallQwen) {
    [void]$ModelDownloads.Add(@{ Url = "https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/text_encoders/qwen3vl_8b_int8_convrot.safetensors"; Destination = (Join-Path $TextDir "qwen3vl_8b_int8_convrot.safetensors"); MinimumBytes = 8800000000; RemoteBytes = 0 })
    [void]$ModelDownloads.Add(@{ Url = "https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/diffusion_models/qwen_image_2.1_int8_convrot.safetensors"; Destination = (Join-Path $DiffusionDir "qwen_image_2.1_int8_convrot.safetensors"); MinimumBytes = 6800000000; RemoteBytes = 0 })
    [void]$ModelDownloads.Add(@{ Url = "https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/vae/qwen_image_2.1_vae_bf16.safetensors"; Destination = (Join-Path $VaeDir "qwen_image_2.1_vae_bf16.safetensors"); MinimumBytes = 600000000; RemoteBytes = 0 })
    [void]$ModelDownloads.Add(@{ Url = "https://huggingface.co/ausboss/Qwen-Image-2.1-Outpaint-LoRA/resolve/main/qwen-image-2.1-outpaint-v2.safetensors"; Destination = (Join-Path $ComfyDir "models\loras\qwen-image-2.1-outpaint-v2.safetensors"); MinimumBytes = 140000000; RemoteBytes = 0 })
    [void]$ModelDownloads.Add(@{ Url = "https://huggingface.co/ausboss/Qwen-Image-2.1-Outpaint-LoRA/resolve/main/qwen-image-2.1-outpaint.safetensors"; Destination = (Join-Path $ComfyDir "models\loras\qwen-image-2.1-outpaint.safetensors"); MinimumBytes = 140000000; RemoteBytes = 0 })
}
Write-Step "Model files (parallel, resumable)"
if ($InstallWallpaper) { Write-Host "Wallpaper models: $WallpaperModelText" }
if ($InstallLogo) { Write-Host "Logo/General models: FLUX.2 Klein 4B, Apache 2.0, about 12.5 GB" }
$SortedDownloads = @($ModelDownloads | Sort-Object { $_.MinimumBytes } -Descending)
Download-FilesParallel -Items $SortedDownloads -MaxConcurrent 4

if ($InstallWallpaper) {
    # Current ComfyUI may list diffusion_models before the legacy unet folder.
    # A hard link makes the same file visible in both places with no extra space.
    $Link = Join-Path $DiffusionDir $ModelFile
    if (-not (Test-Path $Link)) {
        try {
            New-Item -ItemType HardLink -Path $Link -Target (Join-Path $UnetDir $ModelFile) | Out-Null
        } catch {
            Write-Host "Hard link not created; the model is still in models\unet as documented." -ForegroundColor Yellow
        }
    }
}

$Config = [ordered]@{ comfy_dir = $ComfyDir; python = $Python; profile = $Profile; gpu_name = $GpuName; vram_mib = $VramMiB; model_file = $ModelFile; wallpaper = $InstallWallpaper; logo_general = $InstallLogo; install_mode = $InstallMode }
$Config | ConvertTo-Json | Set-Content -Path (Join-Path $Root "install.json") -Encoding UTF8
New-Item -ItemType Directory -Force -Path (Join-Path $Root "output") | Out-Null

Write-Host ""
Write-Host "PanGen 2.0-beta.1 setup finished." -ForegroundColor Green
Write-Host "Next: start 'PanGen.exe' (or 'Start PanGen.bat')."
Write-Host "It is a native Windows app, not a browser page. The exe is not code-signed,"
Write-Host "so Windows SmartScreen may warn the first time: More info, then Run anyway."
if ($InstallMode -eq "logo_general") { Write-Host "Logo/General only: no wallpaper model was installed, so Extend and masked edits need a model added later." }
Write-Host "First generation loads the model, so give it a few minutes."
Read-Host "Press Enter to close"
