using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LocalGenerator;

// Pure decision logic, kept free of WinForms so it can be unit-tested
// on Linux (see tests/) even though the program itself is Windows-only.

public enum RunMode { Launcher, Installer, Uninstaller }

public enum Pack { Qwen, QwenEdit, FillQ6, FillQ8, FillQ3, Klein, Klein9B, Krea2, Ideogram, IdeogramGgufQ6, IdeogramGgufQ4, Moss, Upscale, BackgroundRemoval }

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
    public const string Version = "2.2.11";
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

    // Same rule as install.ps1.  11,500 keeps 10GB (~10,240) and 11GB
    // (~11,264) cards on 8GB while a 3060 12GB (~12,282) gets 12GB.
    public static string ProfileForVram(int vramMib) =>
        vramMib >= 14000 ? "16gb" : vramMib >= 11500 ? "12gb" : "8gb";

    /// Setup's graphics line, always naming the profile selected
    /// now -- a hand-picked profile must not leave "the safe 8 GB
    /// profile is selected" standing under a 12 GB choice.
    public static string GpuProfileNote(string name, int vramMib, string profile)
    {
        string selected = profile.Replace("gb", " GB") + " profile selected";
        return vramMib > 0
            ? $"Detected: {name}, {vramMib:N0} MiB VRAM. {selected}."
            : $"Could not detect VRAM with nvidia-smi. {selected}. Change it if you know better.";
    }

    // 8GB needs --lowvram; 12GB fits Q3/Klein with CPU encoders, so it
    // keeps only the headroom; 16GB gets neither.
    public static string[] ComfyVramArgs(string profile) => profile switch
    {
        "8gb" => new[] { "--lowvram", "--vram-headroom", "0.5" },
        "12gb" => new[] { "--vram-headroom", "0.5" },
        _ => Array.Empty<string>(),
    };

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
        profile == "16gb"
            ? new HashSet<Pack> { Pack.Qwen, Pack.Klein, Pack.Upscale, Pack.BackgroundRemoval }
            : new HashSet<Pack> { Pack.Klein, Pack.Upscale, Pack.BackgroundRemoval };

    public static bool IsFill(Pack p) => p is Pack.FillQ6 or Pack.FillQ8 or Pack.FillQ3;
    // Add-ons alone are not a wallpaper install.
    public static bool IsWallpaper(Pack p) => p == Pack.Qwen || p == Pack.Klein9B || p == Pack.Krea2 || p == Pack.Ideogram || p == Pack.IdeogramGgufQ6 || p == Pack.IdeogramGgufQ4 || p == Pack.Moss || IsFill(p);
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

    public static long PackBytes(Pack p) => p switch
    {
        Pack.Qwen => 17_609_000_000L, // includes the 159 MB v1 LoRA in the same pack
        Pack.QwenEdit => 17_290_000_000L, // the base trio exactly: 7.26 + 9.35 + 0.68 GB
        Pack.FillQ6 => 9_860_000_000L,
        Pack.FillQ8 => 12_700_000_000L,
        Pack.FillQ3 => 5_240_000_000L,
        Pack.Klein => 12_500_000_000L,
        // Exact: 9,433,061,528 (fp8 model) + 8,664,848,742 (Qwen3 8B
        // encoder) + 336,211,292 (FLUX.2 VAE, shared with Klein 4B).
        Pack.Klein9B => 18_434_121_562L,
        // Exact: 13,492,686,496 (Turbo int8) + 5,242,467,968
        // (Qwen3-VL encoder) + 253,806,246 (VAE) + 228,587,736
        // (outpaint LoRA).
        Pack.Krea2 => 19_217_548_446L,
        // Exact: 9,588,217,306 (int8 backbone) + 9,350,798,360
        // (Qwen3-VL encoder, shared with Qwen) + 840,052,936
        // (Magic Prompt LoRA) + 336,211,292 (FLUX.2 VAE, shared).
        Pack.Ideogram => 19_115_279_894L,
        // Exact: 8,346,030,400 (molbal Q6_K GGUF backbone) + the
        // INT8 pack's shared trio: 9,350,798,360 (Qwen3-VL encoder)
        // + 840,052,936 (Magic Prompt LoRA) + 336,211,292 (VAE).
        Pack.IdeogramGgufQ6 => 18_873_092_988L,
        // Exact: 6,879,580,480 (molbal Q4_K_M GGUF backbone) + the
        // same shared trio.
        Pack.IdeogramGgufQ4 => 17_406_643_068L,
        // Exact: 5,413,698,958 (Base int8) + 9,748,121,532
        // (Qwen3.5 encoder) + 249,521,340 (small VAE) +
        // 148,693,368 (AnyPaint adapter) + 1,189,176,800 (DMD2).
        Pack.Moss => 16_749_211_998L,
        // Exact: RealESRGAN_x4plus.pth 67,040,989 + 4x_foolhardy_Remacri.pth 67,025,055.
        Pack.Upscale => 134_066_044L,
        // ~224 MB BiRefNet model, rounded up for the CPU onnxruntime wheel.
        Pack.BackgroundRemoval => 240_000_000L,
        _ => 0,
    };

    public static long EstimateBytes(IEnumerable<Pack> packs, bool needsComfy)
    {
        var set = packs.ToHashSet();
        long total = set.Sum(PackBytes);
        // Both Qwen packs can never be ticked on one profile, but
        // the estimate still counts their shared trio once.
        if (set.Contains(Pack.Qwen) && set.Contains(Pack.QwenEdit))
            total -= PackBytes(Pack.QwenEdit);
        // The Qwen3-VL encoder file rides in the Qwen trio, the
        // Ideogram INT8 pack and both Ideogram GGUF packs (2.2.2);
        // the FLUX.2 VAE rides in Klein, Klein 9B and all three
        // Ideogram packs.  Count each shared file once however
        // many of its carriers are ticked.
        int encoderCarriers = (set.Any(IsQwen) ? 1 : 0)
            + (set.Contains(Pack.Ideogram) ? 1 : 0)
            + (set.Contains(Pack.IdeogramGgufQ6) ? 1 : 0)
            + (set.Contains(Pack.IdeogramGgufQ4) ? 1 : 0);
        if (encoderCarriers > 1) total -= (encoderCarriers - 1) * 9_350_798_360L;
        int vaeCarriers = (set.Contains(Pack.Klein) ? 1 : 0)
            + (set.Contains(Pack.Klein9B) ? 1 : 0)
            + (set.Contains(Pack.Ideogram) ? 1 : 0)
            + (set.Contains(Pack.IdeogramGgufQ6) ? 1 : 0)
            + (set.Contains(Pack.IdeogramGgufQ4) ? 1 : 0);
        if (vaeCarriers > 1) total -= (vaeCarriers - 1) * 336_211_292L;
        if (set.Any(IsFill)) total += FillSharedBytes;
        if (needsComfy) total += ComfyBytes;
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
