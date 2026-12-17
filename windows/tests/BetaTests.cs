using System;
using System.Linq;
using LocalGenerator;

// 2.0-beta.1: six profiles, detection fixtures, beta versions,
// vendor routing and Nvidia regression.  No AMD hardware is claimed:
// these are the pure rules the beta must obey before one runs it.
static class BetaTests
{
    public static void Run(Action<bool, string> Check)
    {
        string[] ids = { "8gb", "12gb", "16gb", "amd-8gb", "amd-12gb", "amd-16gb" };
        string[] names = { "Nvidia 8 GB", "Nvidia 12 GB", "Nvidia 16 GB",
                           "AMD 8 GB", "AMD 12 GB", "AMD 16 GB" };
        Check(ids.Select(Logic.ProfileDisplayName).SequenceEqual(names)
              && Logic.ProfileIds.Length == 6
              && Logic.ProfileIds.SequenceEqual(
                  new[] { "16gb", "12gb", "8gb", "amd-16gb", "amd-12gb", "amd-8gb" })
              && Logic.ProfileIds.All(id => Logic.ProfilePickerLabel(id)
                  .StartsWith(Logic.ProfileDisplayName(id))),
              "beta: six exact clean profile names, Nvidia order then AMD");
        Check(ids.All(id => Logic.NormalizeProfile(id) == id)
              && Logic.NormalizeProfile(" AMD-16GB ") == "amd-16gb"
              && Logic.NormalizeProfile("amd-24gb") == "8gb"
              && Logic.NormalizeProfile(null) == "8gb"
              && Logic.ProfileVendor("amd-12gb") == "amd"
              && Logic.ProfileTier("amd-12gb") == "12gb"
              && Logic.ProfileVendor("12gb") == "nvidia",
              "beta: old Nvidia IDs unchanged, unknown is safe 8 GB, vendor/tier derive");

        ulong GiB(ulong n) => n * 1024UL * 1024 * 1024;
        DetectedGpu? One(string name, ulong gib) =>
            Logic.SelectAmdGpu(new[] { new GpuAdapter(name, 0x1002, GiB(gib)) });
        Check(One("AMD Radeon RX 9070 XT", 16)?.Profile == "amd-16gb"
              && One("AMD Radeon RX 7800 XT", 16)?.Profile == "amd-16gb"
              && One("AMD Radeon RX 7700 XT", 12)?.Profile == "amd-12gb"
              && One("AMD Radeon RX 9060 XT", 8)?.Profile == "amd-8gb"
              && One("AMD Radeon RX 9060 XT", 16)?.Profile == "amd-16gb",
              "beta: RX 9070 XT/7800 XT 16, 7700 XT 12, 9060 XT 8 and 16 fixtures");
        var excluded = One("AMD Radeon RX 7600 XT", 16);
        var rdna2 = One("AMD Radeon RX 6800 XT", 16);
        Check(excluded is { Excluded: true } && excluded.Warning!.Contains("not supported")
              && rdna2 is { Excluded: true } && rdna2.Warning!.Contains("RDNA2")
              && !excluded.Warning!.Contains("AMD AMD") && !rdna2.Warning!.Contains("AMD AMD"),
              "beta: RX 7600/XT and RDNA2 excluded plainly");
        var mixed = Logic.SelectAmdGpu(new[]
        {
            new GpuAdapter("AMD Radeon(TM) Graphics", 0x1002, GiB(2)),
            new GpuAdapter("Microsoft Basic Render Driver", 0x1002, GiB(16), Software: true),
            new GpuAdapter("AMD Radeon RX 9070 XT", 0x1002, GiB(16)),
            new GpuAdapter("NVIDIA GeForce RTX 4070", 0x10DE, GiB(12)),
        });
        Check(mixed?.Name.Contains("9070") == true && mixed.Profile == "amd-16gb"
              && Logic.SelectAmdGpu(new[] { new GpuAdapter("AMD Radeon(TM) Graphics", 0x1002, GiB(8)) }) == null,
              "beta: iGPU, software adapter and other vendor never win");
        Check(Logic.ProfileForVram(16376) == "16gb" && Logic.ProfileForVram(12282) == "12gb"
              && Logic.ProfileFor("amd", 14000) == "amd-16gb"
              && Logic.ProfileFor("amd", 13999) == "amd-12gb",
              "beta: Nvidia thresholds exact, AMD shares them");

        Check(Logic.ComfyArgs("16gb").Length == 0
              && Logic.ComfyArgs("12gb").SequenceEqual(new[] { "--vram-headroom", "0.5" })
              && Logic.ComfyArgs("8gb").SequenceEqual(new[] { "--lowvram", "--vram-headroom", "0.5" }),
              "beta: Nvidia ComfyUI flags byte for byte stable");
        Check(Logic.ComfyArgs("amd-16gb").SequenceEqual(
                  new[] { "--windows-standalone-build", "--disable-async-offload" })
              && Logic.ComfyArgs("amd-12gb").SequenceEqual(new[] {
                  "--windows-standalone-build", "--disable-async-offload",
                  "--vram-headroom", "0.5" })
              && Logic.ComfyArgs("amd-8gb").SequenceEqual(new[] {
                  "--windows-standalone-build", "--disable-async-offload", "--lowvram",
                  "--disable-pinned-memory", "--vram-headroom", "0.5" }),
              "beta: AMD flags per profile, dynamic VRAM never a default");
        Check(Catalog.ComfyFor("16gb").Url.EndsWith("ComfyUI_windows_portable_nvidia.7z")
              && Catalog.ComfyFor("amd-16gb").Url ==
                  "https://github.com/Comfy-Org/ComfyUI/releases/latest/download/ComfyUI_windows_portable_amd.7z"
              && Catalog.ComfyFor("amd-8gb").Archive != Catalog.ComfyFor("8gb").Archive,
              "beta: official vendor portable, partials can never cross-resume");
        Check(Logic.ExistingComfyVendorError("amd-16gb", "16gb", true)!.Contains("fresh folder")
              && Logic.ExistingComfyVendorError("16gb", "amd-16gb", true) != null
              && Logic.ExistingComfyVendorError("amd-12gb", "amd-16gb", true) == null
              && Logic.ExistingComfyVendorError("12gb", null, true) == null
              && Logic.ExistingComfyVendorError("amd-16gb", null, true) != null
              && Logic.ExistingComfyVendorError("amd-16gb", "16gb", false) == null
              && Logic.ExistingComfyVendorError("amd-16gb", "16gb", true,
                  "ComfyUI_windows_portable_amd") == null,
              "beta: vendor switch refused, same vendor and legacy Nvidia reuse safe");

        Check(Logic.PackEnabled("amd-16gb", Pack.Qwen) && Logic.PackEnabled("amd-16gb", Pack.FillQ6)
              && !Logic.PackEnabled("amd-16gb", Pack.FillQ3) && !Logic.PackEnabled("amd-16gb", Pack.FillQ8)
              && Logic.PackEnabled("amd-12gb", Pack.FillQ3) && !Logic.PackEnabled("amd-12gb", Pack.Qwen)
              && !Logic.PackEnabled("amd-8gb", Pack.FillQ3) && !Logic.PackEnabled("amd-8gb", Pack.Qwen)
              && ids.All(id => Logic.PackEnabled(id, Pack.Klein)
                  && Logic.PackEnabled(id, Pack.Upscale)
                  && Logic.PackEnabled(id, Pack.BackgroundRemoval))
              && ids.All(id => !Logic.DefaultPacks(id).Any(Logic.IsFill))
              && Logic.DefaultPacks("amd-16gb").Contains(Pack.Qwen)
              && !Logic.DefaultPacks("amd-12gb").Contains(Pack.Qwen),
              "beta: AMD model gates, experimental Fill always unticked");
        Check(Logic.PackEnabled("16gb", Pack.Qwen) && Logic.PackEnabled("16gb", Pack.FillQ8)
              && !Logic.PackEnabled("16gb", Pack.QwenEdit)
              && Logic.PackEnabled("12gb", Pack.QwenEdit)
              && !Logic.DefaultPacks("12gb").Contains(Pack.QwenEdit)
              && Logic.PackEnabled("8gb", Pack.FillQ6) && !Logic.PackEnabled("12gb", Pack.Qwen)
              && !Logic.PackEnabled("amd-16gb", Pack.QwenEdit)
              && !Logic.PackEnabled("amd-12gb", Pack.QwenEdit)
              && !Logic.PackEnabled("amd-8gb", Pack.QwenEdit),
              "beta: Nvidia stable 1.6.1 packs; AMD Qwen 16 GB only, no AMD QwenEdit pack");

        PanVersion V(string s) { PanVersion.TryParse(s, out var v); return v; }
        Check(V("1.5") < V("1.6-beta.1") && V("1.6-beta.1") < V("1.6-beta.2")
              && V("1.6-beta.2") < V("1.6") && V("1.6-beta.10") > V("1.6-beta.9")
              && V("1.6.0-beta.1") == V("1.6-beta.1")
              && V("1.6.0-beta.1").GetHashCode() == V("1.6-beta.1").GetHashCode()
              && V("v1.6-beta.1").ToString() == "1.6-beta.1"
              && V("1.6").ToString() == "1.6",
              "beta: 1.5 < 1.6-beta.1 < beta.2 < full 1.6, hash and text preserve beta");
        Check(new[] { "1.6-beta", "1.6-rc.1", "1.6-alpha.1", "1.6-beta.x", "1.6-beta.1.2" }
                  .All(s => !PanVersion.TryParse(s, out _))
              && V("2.0-beta.1") > V("1.7-beta.1") && V("2.0-beta.1") > V("1.6.1")
              && V("2.0-beta.1") < V("2.0")
              && !UpdateRules.ShouldPrompt(V("1.6.1"), V("2.0-beta.1"), null)
              && !UpdateRules.ShouldPrompt(V("2.0"), V("2.0-beta.1"), null)
              && !UpdateRules.ShouldPrompt(V("2.1"), V("2.0-beta.1"), null)
              && UpdateRules.BetaStableRefusal(V("1.6.1"), V("2.0-beta.1")) == null
              && UpdateRules.BetaStableRefusal(V("2.0"), V("2.0-beta.1"))!
                    .Contains("will not install stable over this")
              && UpdateRules.BetaStableRefusal(V("2.1"), V("2.0-beta.1")) != null
              && UpdateRules.ShouldPrompt(V("2.1"), V("2.0"), null),
              "beta: 2.0-beta.1 > 1.7-beta.1 and stable 1.6.1, < 2.0; stable never prompts a beta");
        Check(Logic.Version == "2.0-beta.1" && Logic.SetupFileName == "PanGen-Setup-2.0-beta.1.exe"
              && ids.All(id => Logic.ProfileNote(id).StartsWith(Logic.ProfileDisplayName(id)))
              && Logic.ProfileNote("amd-16gb").Contains("untested on real AMD hardware"),
              "beta: version and honest profile notes");
        Check(Logic.ProfileNote("amd-12gb").Contains("Klein")
              && Logic.ProfileNote("amd-16gb").Contains("Safe")
              && UpdateModels.Detected("C:\\ComfyUI", _ => true, "amd-16gb")
                    .Contains(Pack.Qwen)
              && !UpdateModels.Detected("C:\\ComfyUI", _ => true, "amd-16gb")
                    .Contains(Pack.QwenEdit)
              && !UpdateModels.Detected("C:\\ComfyUI", _ => true, "amd-12gb")
                    .Any(x => x is Pack.Qwen or Pack.QwenEdit or Pack.FillQ8)
              && UpdateModels.Detected("C:\\ComfyUI", _ => true, "12gb")
                    .Contains(Pack.QwenEdit),
              "beta: update model reporting is six-profile aware");
    }
}
