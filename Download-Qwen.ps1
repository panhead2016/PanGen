# Download ONLY the PanGen 1.7-beta.1 Qwen 2.1 Outpaint files into an existing
# 16GB install. Five files, up to 4 at once, resumable, exact-size skip. Nothing deleted,
# no reinstall, FLUX models untouched. Download functions are the same as
# install.ps1.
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
        throw "A segmented download of this file is already in progress from Setup or Models, and this older script cannot safely continue it. Run PanGen-Setup-1.7-beta.1.exe (same folder and choices) or use Models in the app - the partial resumes there: $Destination"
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

Write-Host "PanGen 1.7-beta.1 - Qwen 2.1 Outpaint optional model download" -ForegroundColor Green
$ConfigPath = Join-Path $Root "install.json"
if (-not (Test-Path $ConfigPath)) { throw "install.json not found. Put this in your existing PanGen folder and run Install.bat first." }
$Config = Get-Content $ConfigPath -Raw | ConvertFrom-Json
if ($Config.profile -like "amd-*") { throw "This legacy script is Nvidia-only. On AMD 16 GB beta, download Qwen in PanGen Models or PanGen-Setup-1.7-beta.1.exe; AMD 12/8 GB have no Qwen pack. Nothing was changed." }
if ($Config.profile -ne "16gb") { throw "This script is the Nvidia 16 GB Outpaint pack. On Nvidia 12 GB, use Setup or Models for the optional unticked Qwen 2.1 Edit (12GB) pack (17.29 GB, Edit and Just the logo only, no wallpaper); 8 GB has no Qwen." }
Write-Host ""
Write-Host "Training-prompt staged v2 is the default. This pack also keeps the"
Write-Host "original-prompt v7 fallback and older v1 big-zoom-out test;"
Write-Host "v1 is one softer about-1 MP pass and is never chosen automatically."
Write-Host "Qwen-Image-2.1 and the ausboss Outpaint LoRAs are under the Qwen"
Write-Host "Research License: NON-COMMERCIAL use only. Weights download"
Write-Host "separately and are never bundled. About 17.6 GB total, five files:"
Write-Host "  qwen_image_2.1_int8_convrot.safetensors     7.26 GB"
Write-Host "  qwen3vl_8b_int8_convrot.safetensors         9.35 GB"
Write-Host "  qwen_image_2.1_vae_bf16.safetensors         0.68 GB"
Write-Host "  qwen-image-2.1-outpaint-v2.safetensors      0.16 GB"
Write-Host "  qwen-image-2.1-outpaint.safetensors         0.16 GB (v1 test)"
Write-Host "Needs ComfyUI v0.37.0 or newer; this installer fetched the latest"
Write-Host "portable, so a December 2026 install is already new enough."
$Answer = Read-Host "Type YES to download it for non-commercial use"
if ($Answer -ne "YES") { throw "Stopped. No download started." }
$ComfyDir = $Config.comfy_dir
$Items = @(
    @{ Url = "https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/text_encoders/qwen3vl_8b_int8_convrot.safetensors"; Destination = (Join-Path $ComfyDir "models\text_encoders\qwen3vl_8b_int8_convrot.safetensors"); MinimumBytes = 8800000000; RemoteBytes = 0 },
    @{ Url = "https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/diffusion_models/qwen_image_2.1_int8_convrot.safetensors"; Destination = (Join-Path $ComfyDir "models\diffusion_models\qwen_image_2.1_int8_convrot.safetensors"); MinimumBytes = 6800000000; RemoteBytes = 0 },
    @{ Url = "https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/vae/qwen_image_2.1_vae_bf16.safetensors"; Destination = (Join-Path $ComfyDir "models\vae\qwen_image_2.1_vae_bf16.safetensors"); MinimumBytes = 600000000; RemoteBytes = 0 },
    @{ Url = "https://huggingface.co/ausboss/Qwen-Image-2.1-Outpaint-LoRA/resolve/main/qwen-image-2.1-outpaint-v2.safetensors"; Destination = (Join-Path $ComfyDir "models\loras\qwen-image-2.1-outpaint-v2.safetensors"); MinimumBytes = 140000000; RemoteBytes = 0 },
    @{ Url = "https://huggingface.co/ausboss/Qwen-Image-2.1-Outpaint-LoRA/resolve/main/qwen-image-2.1-outpaint.safetensors"; Destination = (Join-Path $ComfyDir "models\loras\qwen-image-2.1-outpaint.safetensors"); MinimumBytes = 140000000; RemoteBytes = 0 }
)
Download-FilesParallel -Items $Items -MaxConcurrent 4
Write-Host ""
Write-Host "Done. Start PanGen 1.7-beta.1: Qwen v2 is the Wallpaper default; Qwen v2 - Original is the manual fallback and Qwen v1 - Big zoom-out (test) stays an explicit test." -ForegroundColor Green
