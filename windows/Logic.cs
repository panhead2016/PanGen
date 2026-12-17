using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace LocalGenerator;

// Pure decision logic, kept free of WinForms so it can be unit-tested
// on Linux (see tests/) even though the program itself is Windows-only.

public enum RunMode { Launcher, Installer, Uninstaller }

public enum Pack { Qwen, QwenEdit, FillQ6, FillQ8, FillQ3, Klein, Upscale, BackgroundRemoval }

/// One DXGI adapter, reduced to the facts profile selection needs.
/// The P/Invoke that fills this lives in Common.cs; the selection
/// itself is pure so Linux tests can use real card fixtures.
public sealed record GpuAdapter(string Name, uint VendorId,
    ulong DedicatedBytes, bool Software = false);

/// What Setup detected, before any manual override.  Vendor is
/// "nvidia", "amd" or "unknown"; Profile is always a known profile
/// ID (the safe Nvidia 8 GB ID when nothing was detected).
public sealed record DetectedGpu(string Name, int VramMib, string Vendor,
    string Profile, string Source, string? Warning = null,
    bool Excluded = false);

public static class Logic
{
    public const string AppName = "PanGen";
    /// The one user-facing release version.  panhead2016, 2026-12-15:
    /// the overnight release was PanGen 1.0 (the earlier builds were
    /// development), bugfixes are 1.1, 1.2..., and the next major
    /// release is 2.0.  Window, Setup, uninstaller, Help and the
    /// Apps entry all read this; the exe metadata in the csproj and
    /// the versioned deliverable names in build.sh are pinned to it
    /// by the tests.  This never replaces the backend build-hash
    /// handshake, which is what proves the code on disk is running.
    public const string Version = "2.0-beta.1";
    public const string DisplayName = AppName + " " + Version;
    public const string SetupFileName = "PanGen-Setup-" + Version + ".exe";
    /// The name before 2026-12-14, for migration only: detecting an
    /// existing install and cleaning up its own old launcher,
    /// shortcuts and registry entry.  Never shown as the app's name,
    /// and nothing under it is ever moved or deleted except those
    /// launchers -- models, output and app-data stay where they are.
    public const string OldAppName = "Local Generator";
    public static readonly string[] OldHelperFiles =
        { "Start Wallpaper Generator.bat", "Stop Wallpaper Generator.bat" };

    /// Setup's default folder: an install beside Setup first, then an
    /// existing PanGen AppData install, then an existing old-name
    /// AppData install (reused in place, never moved), otherwise the
    /// new PanGen folder.
    public static string ChooseInstallDir(string exeDir, bool exeDirHasInstall,
        string oldDir, bool oldDirHasInstall, string newDir, bool newDirHasInstall) =>
        exeDirHasInstall ? exeDir : newDirHasInstall ? newDir : oldDirHasInstall ? oldDir : newDir;
    /// Clean WinForms display text from the one embedded CHANGELOG.md:
    /// same facts and order, without raw markdown punctuation.
    public static string FormatPatchNotes(string markdown)
    {
        var lines = new List<string>();
        foreach (string raw in (markdown ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.TrimEnd();
            if (line.Trim() == "---") { lines.Add(""); continue; }
            if (line.StartsWith("# ")) line = "PanGen Patch Notes";
            else if (line.StartsWith("## ")) line = line[3..].ToUpperInvariant();
            else if (line.StartsWith("### ")) line = line[4..];
            else if (line.StartsWith("- ")) line = "•  " + line[2..];
            line = line.Replace("**", "").Replace("`", "");
            // Single-asterisk emphasis (development names), not bullets.
            if (line.Trim().StartsWith("*") && line.Trim().EndsWith("*"))
                line = line.Replace("*", "");
            lines.Add(line);
        }
        return string.Join("\r\n", lines).Trim();
    }

    public const int ComfyPort = 8188;
    public const int AppPort = 8765;
    public const string AppUrl = "http://127.0.0.1:8765/";

    public static RunMode ModeFor(string exePath, string[] args)
    {
        foreach (var a in args)
        {
            if (a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)) return RunMode.Uninstaller;
            if (a.Equals("--install", StringComparison.OrdinalIgnoreCase)) return RunMode.Installer;
            // Setup's update mode (1.5), whatever the exe is called:
            // the app launches the verified Setup from temp with the
            // exact folder it was running from.
            if (a.Equals("--update", StringComparison.OrdinalIgnoreCase)) return RunMode.Installer;
        }
        var name = Path.GetFileNameWithoutExtension(exePath ?? "");
        if (name.IndexOf("Setup", StringComparison.OrdinalIgnoreCase) >= 0) return RunMode.Installer;
        return RunMode.Launcher;
    }

    // Six beta profiles.  The Nvidia IDs are deliberately the exact
    // 1.5 IDs, so an old install.json, History entry or sidecar needs
    // no migration and a Nvidia install writes back what it always
    // wrote.  Vendor lives in the profile ID; size/model tables stay
    // keyed by tier and are reached through ProfileTier.
    // Picker order keeps the 1.5 Nvidia order first, then AMD.
    public static readonly string[] ProfileIds =
        { "16gb", "12gb", "8gb", "amd-16gb", "amd-12gb", "amd-8gb" };

    public static bool IsKnownProfile(string? profile) =>
        profile != null && ProfileIds.Contains(profile.Trim().ToLowerInvariant());

    /// A known ID, or the safe legacy 8 GB ID.  Unknown never becomes
    /// 16 GB and an unknown AMD-like string never becomes AMD.
    public static string NormalizeProfile(string? profile)
    {
        string id = (profile ?? "").Trim().ToLowerInvariant();
        return ProfileIds.Contains(id) ? id : "8gb";
    }

    public static string ProfileVendor(string? profile) =>
        NormalizeProfile(profile).StartsWith("amd-") ? "amd" : "nvidia";

    public static string ProfileTier(string? profile)
    {
        string id = NormalizeProfile(profile);
        return id.StartsWith("amd-") ? id[4..] : id;
    }

    /// The one clean name every C# surface shows.
    public static string ProfileDisplayName(string? profile)
    {
        string id = NormalizeProfile(profile);
        string tier = ProfileTier(id).Replace("gb", " GB");
        return (ProfileVendor(id) == "amd" ? "AMD " : "Nvidia ") + tier;
    }

    public static string ProfilePickerLabel(string profile) =>
        ProfileDisplayName(profile) + (NormalizeProfile(profile) switch
        {
            "16gb" => " — Qwen wallpapers and Edit, full-resolution iPhone/iPad attempts",
            "12gb" => " — larger Klein and FLUX Q3_K_S sizes, optional Qwen Edit; no Qwen wallpaper",
            "8gb" => " — CPU text encoders, tiled VAE (32 GB RAM recommended)",
            "amd-16gb" => " — beta: Qwen wallpaper/Edit test path, Klein, upscale; Fill Q6_K experimental",
            "amd-12gb" => " — beta: Klein, upscale; Fill Q3_K_S experimental; no Qwen",
            _ => " — beta: reduced Klein sizes, upscale, background removal; no Qwen or Fill",
        });

    /// Help's profile note when the backend cannot supply its own.
    /// Same facts as the backend's _profile_note; /ui-info wins.
    public static string ProfileNote(string? profile)
    {
        string id = NormalizeProfile(profile);
        string name = ProfileDisplayName(id);
        return id switch
        {
            "amd-16gb" => $"{name} profile — AMD beta, untested on real AMD hardware: the same Qwen INT8 ConvRot + ausboss test path as Nvidia 16 GB (Qwen v2 about 1.75 MP a stage, Safe about 1 MP; test Safe first and check the picture is not black), Qwen Edit and Cut out a logo from the same pack as an experimental test path (Standard about 2.36 MP, Safe about 0.98 MP; Safe first), Klein FP8 Edit/Create, core tiled upscale and CPU background removal. FLUX.1 Fill Q6_K is experimental and unticked in Setup; Q8_0 is disabled. Windows 11, latest Adrenalin driver, 32 GB system RAM recommended.",
            "amd-12gb" => $"{name} profile — AMD beta, untested on real AMD hardware: Klein FP8 with its text encoder on CPU, edits about 1 MP (Safe 0.6 MP), tiled VAE, upscale and CPU background removal. FLUX.1 Fill Q3_K_S is experimental and unticked in Setup; Qwen, Q6_K and Q8_0 are disabled. Qwen Edit is not offered here: RTX 3060 CUDA results do not prove Windows ROCm INT8, and no credible single-card Windows AMD 12 GB edit run was found, so Klein stays the editor. Windows 11, latest Adrenalin driver, 32 GB system RAM recommended.",
            "amd-8gb" => $"{name} profile — AMD beta, untested on real AMD hardware: Klein FP8 only, text encoder on CPU, tiled VAE, reduced sizes (768 square, edits about 0.6 MP), upscale capped at 32 MP final, and CPU background removal. Qwen and FLUX.1 Fill are not available on this profile in the AMD beta, and RX 7600/XT and RDNA2 are not supported.",
            "12gb" => $"{name} profile: Klein's text encoder runs on CPU, edits generate at about 1 MP (Safe 0.6 MP), and Create generates bigger than 8GB (1248 square, 1632x912 landscape) with tiled VAE and no --lowvram. Optional Qwen Edit (17.29 GB, unticked) does smarter Edit and Cut out a logo at about 1 MP, slow and not yet run in PanGen on a real 3060; no Qwen wallpaper. Extend is FLUX.1 Fill Q3_K_S (Q6_K at 9.86 GB would spill on 12GB) with CPU text encoders and tiled VAE: iPhone 896x1952, iPad 1152x1536, ultrawide 2496x704, Mac 1632x1056, 16:9 frames 1760x992, all native. This is NOT full-res generation; the real photo is still composited back at final size. Untested on a real 3060 12GB yet.",
            "8gb" => $"{name} profile: Klein is the edit model (Qwen is not offered: its text encoder alone is 9.35 GB); Klein's text encoder runs on CPU and edits generate at about 1 MP (Safe 0.6 MP), so expect slower runs and keep system RAM free. Extend is FLUX.1 Fill Q3_K_S with CPU text encoders and tiled VAE: iPhone 768x1664, iPad 960x1280, ultrawide 2048x576, Mac 1360x880, 16:9 frames 1456x816, all native. This is NOT full-res generation; the real photo is still composited back at final size.",
            _ => $"{name} profile: Qwen Extend generates the whole scene at about 1.75 MP a stage (Safe about 1 MP), staging automatically when a frame is too extreme for one pass. FLUX Fill Standard is full/working resolution built strip by strip — iPhone 1328x2864, iPad 1328x1760, ultrawide 3760x1056, Mac 3024x1968, 3840x2160, 2560x1440, 1920x1088 — and can be very slow. Direct 7680x2160 generation is never claimed. Edit and Cut out a logo default to the same Qwen pack when installed (no new download), with Klein (fast) beside it.",
        };
    }

    // Same thresholds as 1.5/install.ps1.  11,500 keeps 10/11 GB cards
    // on 8 GB while a 3060 12 GB (~12,282 MiB) gets 12 GB.
    public static string ProfileForVram(int vramMib) =>
        vramMib >= 14000 ? "16gb" : vramMib >= 11500 ? "12gb" : "8gb";

    /// Setup's graphics line, always naming the profile selected
    /// now -- a hand-picked profile must not leave "the safe 8 GB
    /// profile is selected" standing under a 12 GB choice.
    public static string GpuProfileNote(string name, int vramMib, string profile)
    {
        string selected = ProfileDisplayName(profile) + " profile selected";
        return vramMib > 0
            ? $"Detected: {name}, {vramMib:N0} MiB VRAM. {selected}."
            : $"Could not detect the graphics card. {selected}. Change it if you know better.";
    }

    public static string ProfileFor(string vendor, int vramMib) =>
        vendor == "amd" ? "amd-" + ProfileForVram(vramMib)
                        : ProfileForVram(vramMib);

    /// ComfyUI launch flags for one profile.  Nvidia lists are byte
    /// for byte the 1.5 lists.  AMD uses the official portable's
    /// --windows-standalone-build and values a correct slow result
    /// over async-offload crashes; dynamic VRAM is deliberately not
    /// a default (see diagnostics: it is the named HIP-OOM retry to
    /// test next, not something PanGen restarts ComfyUI for blindly).
    public static string[] ComfyVramArgs(string profile) =>
        NormalizeProfile(profile) switch
        {
            "8gb" => new[] { "--lowvram", "--vram-headroom", "0.5" },
            "12gb" => new[] { "--vram-headroom", "0.5" },
            "amd-16gb" => new[] { "--windows-standalone-build",
                "--disable-async-offload" },
            "amd-12gb" => new[] { "--windows-standalone-build",
                "--disable-async-offload", "--vram-headroom", "0.5" },
            "amd-8gb" => new[] { "--windows-standalone-build",
                "--disable-async-offload", "--lowvram",
                "--disable-pinned-memory", "--vram-headroom", "0.5" },
            _ => Array.Empty<string>(),
        };

    public static string[] ComfyArgs(string profile) => ComfyVramArgs(profile);

    /// Why an AMD card is outside the AMD beta portable promise, or null.
    /// RX 7600/XT (gfx1102) is not in the ROCm 7.2.1 Windows matrix
    /// found for the portable; RDNA2 and older are not either.
    public static string? ExcludedAmdReason(string? name)
    {
        var m = Regex.Match(name ?? "", @"\bRX\s*(\d{3,4})\b",
            RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        int model = int.Parse(m.Groups[1].Value);
        if (model == 7600)
            return "RX 7600/XT is not supported by the AMD beta portable "
                + "(its gfx1102 architecture is not in the Windows ROCm "
                + "matrix found for that build). PanGen will not pretend "
                + "otherwise.";
        if (model < 7000)
            return "RDNA2 and older AMD cards are not supported by the "
                + "AMD beta portable. PanGen will not pretend otherwise.";
        return null;
    }

    /// The largest plausible discrete AMD adapter, or null.  Software
    /// adapters, other vendors, integrated graphics (no RX/R9700/PRO
    /// discrete name) and small dedicated-memory results are ignored,
    /// so an iGPU beside a discrete card can never win.
    public static DetectedGpu? SelectAmdGpu(IEnumerable<GpuAdapter> adapters)
    {
        var candidates = (adapters ?? Enumerable.Empty<GpuAdapter>())
            .Where(a => a.VendorId == 0x1002 && !a.Software
                && a.DedicatedBytes >= 6UL * 1024 * 1024 * 1024
                && Regex.IsMatch(a.Name ?? "",
                    @"\bRX\s*\d{3,4}\b|\bR9700\b|Radeon\s+(AI\s+)?PRO",
                    RegexOptions.IgnoreCase))
            .OrderByDescending(a => a.DedicatedBytes)
            .ToList();
        if (candidates.Count == 0) return null;
        var best = candidates[0];
        int mib = (int)(best.DedicatedBytes / (1024UL * 1024UL));
        string? excluded = ExcludedAmdReason(best.Name);
        return new DetectedGpu((best.Name ?? "AMD GPU").Trim(), mib, "amd",
            ProfileFor("amd", mib), "DXGI", excluded, excluded != null);
    }

    /// The fresh-folder rule.  An existing ComfyUI environment is one
    /// vendor's Python/PyTorch build; changing vendor in that folder
    /// would silently reuse the wrong environment.  Returns the plain
    /// refusal, or null when reuse is safe.  A legacy folder with no
    /// recorded vendor may still be reused as Nvidia (that is what
    /// every pre-beta PanGen install was), never assumed to be AMD.
    public static string? ExistingComfyVendorError(string selectedProfile,
        string? savedProfile, bool comfyExists, string? comfyBuild = null)
    {
        if (!comfyExists) return null;
        string selected = ProfileVendor(selectedProfile);
        string build = (comfyBuild ?? "").ToLowerInvariant();
        string? existing = build.Contains("amd") ? "amd"
            : build.Contains("nvidia") ? "nvidia"
            : IsKnownProfile(savedProfile) ? ProfileVendor(savedProfile)
            : null;
        if (existing == null && selected == "nvidia") return null;
        if (existing == selected) return null;
        string what = existing == null
            ? "a ComfyUI whose vendor PanGen cannot prove"
            : existing == "amd" ? "an AMD ComfyUI" : "a Nvidia ComfyUI";
        return $"This folder already has {what}, and the "
            + $"{ProfileDisplayName(selectedProfile)} profile needs its own "
            + "ComfyUI build. Setup will not reuse or delete the wrong "
            + "environment, and it will not move your models or output. "
            + "Pick a fresh folder for this vendor, or pick a "
            + (existing == "amd" ? "AMD" : "Nvidia")
            + " profile for this folder.";
    }

    // "NVIDIA GeForce RTX 4070 Ti SUPER, 16376" -> (name, 16376)
    public static (string Name, int VramMib) ParseNvidiaSmi(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return ("Unknown Nvidia GPU", 0);
        var i = line.LastIndexOf(',');
        if (i <= 0) return ("Unknown Nvidia GPU", 0);
        if (!int.TryParse(line[(i + 1)..].Trim(), out var mib)) return ("Unknown Nvidia GPU", 0);
        return (line[..i].Trim(), mib);
    }

    // Recommended defaults.  QwenEdit is in none of them: 17.29 GB,
    // slow and untested in PanGen is an explicit tick, never a
    // surprise.  16GB: Qwen (wallpaper and edit) + Klein,
    // FLUX Fill Q6_K left unchecked (it is still required for masked/brush
    // edits, so its description says so). 8/12GB: Klein (the edit-focused
    // route), Q3_K_S unchecked. The two small add-ons — AI Upscale and
    // AI Background Removal — are ticked on both profiles.
    public static HashSet<Pack> DefaultPacks(string profile) =>
        ProfileTier(profile) == "16gb"
            ? new HashSet<Pack> { Pack.Qwen, Pack.Klein, Pack.Upscale, Pack.BackgroundRemoval }
            : new HashSet<Pack> { Pack.Klein, Pack.Upscale, Pack.BackgroundRemoval };

    /// Which packs Setup may offer.  Nvidia matches stable 1.6.1:
    /// Qwen/Q8 only at 16 GB, the optional Qwen Edit trio only at
    /// 12 GB, everything else offered.  AMD beta: Qwen (wallpaper
    /// and experimental Edit, one pack) AMD 16 GB only -- no AMD
    /// 12 GB Qwen Edit pack, because RTX 3060 CUDA evidence does
    /// not prove Windows ROCm INT8 -- Fill Q6_K experimental at
    /// AMD 16 GB, Q3_K_S experimental at AMD 12 GB, no Fill at
    /// AMD 8 GB, Q8_0 never.  Experimental packs are enabled but
    /// never default-ticked.
    public static bool PackEnabled(string profile, Pack pack)
    {
        string id = NormalizeProfile(profile);
        if (ProfileVendor(id) == "nvidia")
            return pack switch
            {
                Pack.Qwen or Pack.FillQ8 => id == "16gb",
                Pack.QwenEdit => id == "12gb",
                _ => true,
            };
        return pack switch
        {
            Pack.Qwen or Pack.FillQ6 => id == "amd-16gb",
            Pack.FillQ3 => id == "amd-12gb",
            Pack.FillQ8 or Pack.QwenEdit => false,
            _ => true,
        };
    }

    public static bool IsFill(Pack p) => p is Pack.FillQ6 or Pack.FillQ8 or Pack.FillQ3;
    // Add-ons alone are not a wallpaper install.
    public static bool IsWallpaper(Pack p) => p == Pack.Qwen || IsFill(p);
    public static bool IsQwen(Pack p) => p is Pack.Qwen or Pack.QwenEdit;

    // The upscale pack bundles 4x_foolhardy_Remacri (CC BY-NC-SA 4.0,
    // personal/non-commercial) alongside RealESRGAN (BSD-3-Clause), so it
    // — and only it — needs the extra licence tick.
    public static bool RequiresUpscaleLicence(IEnumerable<Pack> packs) => packs.Contains(Pack.Upscale);

    // CPU inference for BiRefNet. Deliberately the plain package, never
    // onnxruntime-gpu (huge, and its CUDA needs can clash with ComfyUI's).
    public const string OnnxRuntimePackage = "onnxruntime";

    // Approximate download sizes in bytes. The FLUX.1 text encoders + VAE
    // (~5.7 GB) are shared, so they are counted once however many Fill
    // quantizations are ticked. ComfyUI portable is only counted when a
    // fresh copy is needed.
    public const long FillSharedBytes = 5_700_000_000L;
    public const long ComfyBytes = 2_000_000_000L;
    // Recent AMD portables were about 1.5-1.7 GB; the exact current
    // asset size is the downloader's job, this is planning only.
    public const long AmdComfyBytes = 1_700_000_000L;

    public static long PackBytes(Pack p) => p switch
    {
        Pack.Qwen => 17_609_000_000L, // includes the 159 MB v1 LoRA in the same pack
        Pack.QwenEdit => 17_290_000_000L, // the base trio exactly: 7.26 + 9.35 + 0.68 GB
        Pack.FillQ6 => 9_860_000_000L,
        Pack.FillQ8 => 12_700_000_000L,
        Pack.FillQ3 => 5_240_000_000L,
        Pack.Klein => 12_500_000_000L,
        // Exact: RealESRGAN_x4plus.pth 67,040,989 + 4x_foolhardy_Remacri.pth 67,025,055.
        Pack.Upscale => 134_066_044L,
        // ~224 MB BiRefNet model, rounded up for the CPU onnxruntime wheel.
        Pack.BackgroundRemoval => 240_000_000L,
        _ => 0,
    };

    public static long EstimateBytes(IEnumerable<Pack> packs, bool needsComfy) =>
        EstimateBytes(packs, needsComfy, "16gb");

    public static long EstimateBytes(IEnumerable<Pack> packs, bool needsComfy,
        string profile)
    {
        var set = packs.ToHashSet();
        long total = set.Sum(PackBytes);
        // Both Qwen packs can never be ticked on one profile, but
        // the estimate still counts their shared trio once.
        if (set.Contains(Pack.Qwen) && set.Contains(Pack.QwenEdit))
            total -= PackBytes(Pack.QwenEdit);
        if (set.Any(IsFill)) total += FillSharedBytes;
        if (needsComfy)
            total += ProfileVendor(profile) == "amd" ? AmdComfyBytes : ComfyBytes;
        return total;
    }

    public static string InstallMode(bool wallpaper, bool logoGeneral,
        bool qwenEdit = false) =>
        wallpaper && (logoGeneral || qwenEdit) ? "all"
        : logoGeneral ? "logo_general"
        : qwenEdit ? "qwen_edit"   // never "wallpaper" for an edit-only pack
        : "wallpaper";

    // The Fill file install.json should name, best first, or null when no
    // Fill pack was selected this run.
    public static string? ModelFileFor(IEnumerable<Pack> packs)
    {
        var set = packs.ToHashSet();
        if (set.Contains(Pack.FillQ6)) return "flux1-fill-dev-Q6_K.gguf";
        if (set.Contains(Pack.FillQ3)) return "flux1-fill-dev-Q3_K_S.gguf";
        if (set.Contains(Pack.FillQ8)) return "flux1-fill-dev-Q8_0.gguf";
        return null;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes >= 1_000_000_000L) return $"{bytes / 1_000_000_000.0:0.0} GB";
        if (bytes >= 1_000_000L) return $"{bytes / 1_000_000.0:0} MB";
        return $"{bytes} bytes";
    }
}

/// Which queued progress updates are still allowed to touch the window.
///
/// The bug this exists for (panhead2016, 2026-12-14): Setup sat on a moving
/// "Finishing up" bar while Launch was already waiting at the bottom.
/// Phase/Bytes queue their UI update with BeginInvoke, the rest of
/// "Finishing up" is fast and synchronous, so the finished state was
/// written in the same call stack and the queued Phase callback ran
/// afterwards, overwriting the status and restarting the marquee.
///
/// So every run gets a generation number, queued callbacks capture it
/// when they are queued and check it when they run, and the terminal
/// state (finished, failed or cancelled) closes the gate BEFORE the
/// final UI update.  A stale callback can then never overwrite a
/// terminal state, and a callback from an earlier run can never
/// overwrite a later run either.
public sealed class ProgressGate
{
    private int _run;
    private bool _live;

    /// Start a run; returns its generation.
    public int Begin() { _live = true; return ++_run; }

    /// The generation a callback queued right now belongs to.
    public int Current => _run;

    /// May a callback from `run` still update the window?
    public bool Live(int run) => _live && run == _run;

    /// Terminal: no queued progress callback may touch the window again.
    public void Finish() { _live = false; _run++; }
}
