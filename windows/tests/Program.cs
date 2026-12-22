using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LocalGenerator;

// Run: HOME=/home/hatch/tmp_dotnet ~/dotnet/dotnet run --project windows/tests
int passed = 0;
void Check(bool ok, string what)
{
    if (!ok) throw new Exception("FAIL: " + what);
    passed++; Console.WriteLine("  ok  " + what);
}

// Mode selection
Check(Logic.ModeFor(@"C:\x\PanGen.exe", Array.Empty<string>()) == RunMode.Launcher, "program name launches");
Check(Logic.ModeFor(@"C:\x\PanGen-Setup.exe", Array.Empty<string>()) == RunMode.Installer, "Setup name installs");
Check(Logic.ModeFor("a.exe", new[] { "--install" }) == RunMode.Installer, "--install");
Check(Logic.ModeFor("Setup.exe", new[] { "--uninstall" }) == RunMode.Uninstaller, "--uninstall wins over Setup name");

// GPU / profile (same 14,000 MiB rule as install.ps1)
Check(new[] { 0, 8192, 10240, 11264, 11499 }.All(v => Logic.ProfileForVram(v) == "8gb")
      && new[] { 11500, 12282, 12288, 13999 }.All(v => Logic.ProfileForVram(v) == "12gb")
      && new[] { 14000, 16376 }.All(v => Logic.ProfileForVram(v) == "16gb"),
      "profile thresholds: 3060 12GB is 12gb, 10/11GB cards stay 8gb");
Check(Logic.ComfyVramArgs("8gb").Contains("--lowvram")
      && !Logic.ComfyVramArgs("12gb").Contains("--lowvram") && Logic.ComfyVramArgs("12gb").Length == 2
      && Logic.ComfyVramArgs("16gb").Length == 0, "ComfyUI VRAM args per profile");
var gpu = Logic.ParseNvidiaSmi("NVIDIA GeForce RTX 4070 Ti SUPER, 16376");
Check(gpu.Name == "NVIDIA GeForce RTX 4070 Ti SUPER" && gpu.VramMib == 16376, "nvidia-smi parse");
Check(Logic.ParseNvidiaSmi("garbage").VramMib == 0 && Logic.ParseNvidiaSmi(null).VramMib == 0, "nvidia-smi garbage");

// Defaults: 16GB Qwen+Klein, 8GB Klein; Fill unchecked on both (its
// description says masked/brush edits need it), both small add-ons ticked.
Check(Logic.DefaultPacks("16gb").SetEquals(new[] { Pack.Qwen, Pack.Klein, Pack.Upscale, Pack.BackgroundRemoval }), "16GB defaults");
Check(Logic.DefaultPacks("8gb").SetEquals(new[] { Pack.Klein, Pack.Upscale, Pack.BackgroundRemoval }), "8GB defaults: Klein plus both add-ons, no Fill/Qwen");
Check(Logic.DefaultPacks("12gb").SetEquals(new[] { Pack.Klein, Pack.Upscale, Pack.BackgroundRemoval }), "12GB defaults: the other install's Klein plus add-ons, Qwen Edit unticked, no Fill");
Check(!Logic.DefaultPacks("16gb").Any(Logic.IsFill) && !Logic.DefaultPacks("8gb").Any(Logic.IsFill) && !Logic.DefaultPacks("12gb").Any(Logic.IsFill), "Fill stays unchecked by default");
// Remacri (CC BY-NC-SA) licence tick only when Upscale is selected
Check(Logic.RequiresUpscaleLicence(new[] { Pack.Klein, Pack.Upscale })
      && !Logic.RequiresUpscaleLicence(new[] { Pack.Klein, Pack.BackgroundRemoval })
      && !Logic.RequiresUpscaleLicence(Array.Empty<Pack>()), "upscale licence gate only with Upscale");
Check(Logic.OnnxRuntimePackage == "onnxruntime", "CPU onnxruntime, never onnxruntime-gpu");
Check(!Logic.IsWallpaper(Pack.Upscale) && !Logic.IsWallpaper(Pack.BackgroundRemoval)
      && !Logic.IsWallpaper(Pack.Klein) && Logic.IsWallpaper(Pack.Qwen) && Logic.IsWallpaper(Pack.FillQ3),
      "add-ons alone are not a wallpaper install");

// Estimates: shared Fill encoders counted once, ComfyUI only when fresh
Check(Logic.EstimateBytes(new[] { Pack.FillQ6, Pack.FillQ8 }, false)
      == Logic.PackBytes(Pack.FillQ6) + Logic.PackBytes(Pack.FillQ8) + Logic.FillSharedBytes, "shared encoders once");
Check(Logic.EstimateBytes(new[] { Pack.Klein }, true) - Logic.EstimateBytes(new[] { Pack.Klein }, false)
      == Logic.ComfyBytes, "ComfyUI only when fresh");
Check(Logic.PackBytes(Pack.Upscale) == 67_040_989L + 67_025_055L, "upscale bytes are the two exact files");
Check(Logic.EstimateBytes(new[] { Pack.Upscale, Pack.BackgroundRemoval }, false)
      == Logic.PackBytes(Pack.Upscale) + Logic.PackBytes(Pack.BackgroundRemoval)
      && Logic.PackBytes(Pack.BackgroundRemoval) >= 224_000_000L, "add-on total, BiRefNet plus runtime allowance");
Check(Logic.EstimateBytes(Logic.DefaultPacks("8gb"), false)
      == Logic.PackBytes(Pack.Klein) + Logic.PackBytes(Pack.Upscale) + Logic.PackBytes(Pack.BackgroundRemoval),
      "8GB default total includes both add-ons, no Fill shared files");
Check(Logic.InstallMode(true, true) == "all" && Logic.InstallMode(false, true) == "logo_general"
      && Logic.InstallMode(true, false) == "wallpaper", "install_mode");
Check(Logic.ModelFileFor(new[] { Pack.FillQ8, Pack.FillQ6 }) == "flux1-fill-dev-Q6_K.gguf"
      && Logic.ModelFileFor(new[] { Pack.Klein }) == null, "model_file pick");

// Catalog: exactly install.ps1's files and destinations
var comfy = Path.Combine(Path.GetTempPath(), "lg-test", "ComfyUI");
var klein = Catalog.ModelsFor(new[] { Pack.Klein }, comfy);
Check(klein.Count == 3 && klein.All(i => !i.Url.Contains("Fill")), "Klein pack is 3 files, no Fill");
var all = Catalog.ModelsFor(Enum.GetValues<Pack>(), comfy);
Check(all.Count == 3 + 3 + 3 + 5 + 2 + 1 + 2 + 4 + 2 + 5 + 2, "all packs = 3 Fill ggufs + 3 shared + 3 Klein + 5 Qwen + 2 upscalers + BiRefNet + 2 Klein 9B (its VAE is Klein's) + 4 Krea 2 + 2 Ideogram (encoder is Qwen's, VAE is Klein's) + 5 MOSS + 2 Ideogram GGUF backbones (their encoder, LoRA and VAE are the INT8 pack's)");
Check(all.Select(i => i.Destination).Distinct().Count() == all.Count, "no duplicate destinations");
Check(all.Any(i => i.Url == "https://huggingface.co/YarvixPA/FLUX.1-Fill-dev-GGUF/resolve/main/flux1-fill-dev-Q8_0.gguf"
                   && i.Destination.EndsWith(Path.Combine("models", "unet", "flux1-fill-dev-Q8_0.gguf"))), "Q8 url/destination");
Check(all.Any(i => i.Destination.EndsWith(Path.Combine("models", "loras", "qwen-image-2.1-outpaint-v2.safetensors"))), "Qwen LoRA destination");
Check(Catalog.ModelsFor(new[] { Pack.Qwen }, comfy).Count == 5, "Qwen alone needs no Fill shared files");
Check(all.Any(i => i.Url == "https://huggingface.co/ausboss/Qwen-Image-2.1-Outpaint-LoRA/resolve/main/qwen-image-2.1-outpaint.safetensors"
                   && i.Destination.EndsWith(Path.Combine("models", "loras", "qwen-image-2.1-outpaint.safetensors"))
                   && i.MinimumBytes == 140_000_000L)
      && Logic.PackBytes(Pack.Qwen) == 17_450_000_000L + 159_000_000L,
      "v1 LoRA rides in the one Qwen pack, same repo pattern as v2, bytes counted");
var klein9b = Catalog.ModelsFor(new[] { Pack.Klein9B }, comfy);
Check(klein9b.Count == 3
      && klein9b.Any(i => i.Url == "https://huggingface.co/black-forest-labs/FLUX.2-klein-9b-fp8/resolve/main/flux-2-klein-9b-fp8.safetensors"
                          && i.Destination.EndsWith(Path.Combine("models", "diffusion_models", "flux-2-klein-9b-fp8.safetensors"))
                          && i.MinimumBytes == 9_000_000_000L)
      && klein9b.Any(i => i.Url.Contains("Comfy-Org/Flux-2-Klein-9B") && i.Destination.EndsWith(Path.Combine("models", "text_encoders", "qwen_3_8b_fp8mixed.safetensors")))
      && klein9b.Any(i => i.Destination.EndsWith(Path.Combine("models", "vae", "flux2-vae.safetensors"))),
      "Klein 9B pack: gated BFL fp8 model + Comfy-Org encoder + the shared FLUX.2 VAE");
Check(Logic.PackBytes(Pack.Klein9B) == 9_433_061_528L + 8_664_848_742L + 336_211_292L
      && Logic.EstimateBytes(new[] { Pack.Klein, Pack.Klein9B }, false)
         == Logic.PackBytes(Pack.Klein) + Logic.PackBytes(Pack.Klein9B) - 336_211_292L,
      "Klein 9B bytes are the three exact files; the shared VAE counts once");
Check(Logic.IsWallpaper(Pack.Klein9B) && !Logic.DefaultPacks("16gb").Contains(Pack.Klein9B)
      && !Logic.DefaultPacks("12gb").Contains(Pack.Klein9B), "Klein 9B is a wallpaper pack, never a default tick");
var krea2 = Catalog.ModelsFor(new[] { Pack.Krea2 }, comfy);
Check(krea2.Count == 4
      && krea2.Any(i => i.Url == "https://huggingface.co/Comfy-Org/Krea-2/resolve/main/diffusion_models/krea2_turbo_int8_convrot.safetensors"
                          && i.Destination.EndsWith(Path.Combine("models", "diffusion_models", "krea2_turbo_int8_convrot.safetensors"))
                          && i.MinimumBytes == 13_000_000_000L)
      && krea2.Any(i => i.Url.Contains("Comfy-Org/Krea-2") && i.Destination.EndsWith(Path.Combine("models", "text_encoders", "qwen3vl_4b_fp8_scaled.safetensors")))
      && krea2.Any(i => i.Destination.EndsWith(Path.Combine("models", "vae", "qwen_image_vae.safetensors")))
      && krea2.Any(i => i.Url == "https://huggingface.co/yijunwang2/krea2-outpaint/resolve/main/krea2_outpaint_rank32.safetensors"
                          && i.Destination.EndsWith(Path.Combine("models", "loras", "krea2_outpaint_rank32.safetensors"))),
      "Krea 2 pack: Turbo int8 + Qwen3-VL encoder + its own VAE + the community outpaint LoRA");
Check(Logic.PackBytes(Pack.Krea2) == 13_492_686_496L + 5_242_467_968L + 253_806_246L + 228_587_736L
      && Logic.IsWallpaper(Pack.Krea2) && !Logic.DefaultPacks("16gb").Contains(Pack.Krea2),
      "Krea 2 bytes are the four exact files; a wallpaper pack, never a default tick");
var ideoGgufQ6 = Catalog.ModelsFor(new[] { Pack.IdeogramGgufQ6 }, comfy);
Check(ideoGgufQ6.Count == 4
      && ideoGgufQ6.Any(i => i.Url == "https://huggingface.co/molbal/Ideogram-4.6-gguf/resolve/main/ideogram_4.6_dev-Q6_K.gguf"
                          && i.Destination.EndsWith(Path.Combine("models", "unet", "ideogram_4.6_dev-Q6_K.gguf"))
                          && i.MinimumBytes == 8_000_000_000L)
      && ideoGgufQ6.Any(i => i.Destination.EndsWith(Path.Combine("models", "text_encoders", "qwen3vl_8b_int8_convrot.safetensors")))
      && ideoGgufQ6.Any(i => i.Destination.EndsWith(Path.Combine("models", "loras", "qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16.safetensors")))
      && ideoGgufQ6.Any(i => i.Destination.EndsWith(Path.Combine("models", "vae", "flux2-vae.safetensors"))),
      "Ideogram GGUF Q6_K pack: molbal backbone in unet + the INT8 pack's encoder, LoRA and VAE");
var ideoGgufQ4 = Catalog.ModelsFor(new[] { Pack.IdeogramGgufQ4 }, comfy);
Check(ideoGgufQ4.Count == 4
      && ideoGgufQ4.Any(i => i.Url == "https://huggingface.co/molbal/Ideogram-4.6-gguf/resolve/main/ideogram_4.6_dev-Q4_K_M.gguf"
                          && i.Destination.EndsWith(Path.Combine("models", "unet", "ideogram_4.6_dev-Q4_K_M.gguf"))
                          && i.MinimumBytes == 6_600_000_000L),
      "Ideogram GGUF Q4_K_M pack: the lighter molbal backbone, same shared files");
Check(Logic.PackBytes(Pack.IdeogramGgufQ6) == 8_346_030_400L + 9_350_798_360L + 840_052_936L + 336_211_292L
      && Logic.PackBytes(Pack.IdeogramGgufQ4) == 6_879_580_480L + 9_350_798_360L + 840_052_936L + 336_211_292L
      && Logic.IsWallpaper(Pack.IdeogramGgufQ6) && Logic.IsWallpaper(Pack.IdeogramGgufQ4)
      && !Logic.DefaultPacks("16gb").Contains(Pack.IdeogramGgufQ6)
      && Logic.EstimateBytes(new[] { Pack.IdeogramGgufQ6, Pack.IdeogramGgufQ4 }, false)
         == Logic.PackBytes(Pack.IdeogramGgufQ6) + Logic.PackBytes(Pack.IdeogramGgufQ4)
            - 9_350_798_360L - 336_211_292L
      && Logic.EstimateBytes(new[] { Pack.Qwen, Pack.Ideogram, Pack.IdeogramGgufQ6 }, false)
         == Logic.PackBytes(Pack.Qwen) + Logic.PackBytes(Pack.Ideogram)
            + Logic.PackBytes(Pack.IdeogramGgufQ6) - 2 * 9_350_798_360L - 336_211_292L,
      "Ideogram GGUF bytes are the exact files; shared encoder and VAE count once per install");

var upscale = Catalog.ModelsFor(new[] { Pack.Upscale }, comfy);
Check(upscale.Count == 2 && upscale.All(i => i.Destination.Contains(Path.Combine("models", "upscale_models"))),
      "both upscalers land in models/upscale_models");
Check(upscale.Any(i => i.Url == "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.1.0/RealESRGAN_x4plus.pth"
                       && i.Destination.EndsWith(Path.Combine("upscale_models", "RealESRGAN_x4plus.pth"))), "RealESRGAN url/destination");
Check(upscale.Any(i => i.Url == "https://huggingface.co/FacehugmanIII/4x_foolhardy_Remacri/resolve/main/4x_foolhardy_Remacri.pth?download=true"
                       && i.Destination.EndsWith(Path.Combine("upscale_models", "4x_foolhardy_Remacri.pth"))), "Remacri url/destination");
var bg = Catalog.ModelsFor(new[] { Pack.BackgroundRemoval }, comfy);
Check(bg.Count == 1
      && bg[0].Url == "https://github.com/danielgatis/rembg/releases/download/v0.0.0/BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx"
      && bg[0].Destination.EndsWith(Path.Combine("models", "background_removal", "BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx")),
      "BiRefNet url and models/background_removal destination the app expects");
Check(Catalog.ModelsFor(new[] { Pack.Klein }, comfy).All(i => !i.Destination.Contains("upscale") && !i.Destination.Contains("background")),
      "add-ons are not downloaded unless ticked");

// Downloader against an in-process fake server (this VM blocks loopback
// TCP): exact-skip, 206 resume, 200 restart, oversized refusal.
var data = new byte[400_000];
new Random(7).NextBytes(data);
var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "lg-dl-" + Guid.NewGuid().ToString("N"))).FullName;

async Task RunCase(string name, bool honourRange, int preExisting, bool expectGet)
{
    var server = new FakeServer(data, honourRange);
    var dest = Path.Combine(dir, name);
    if (preExisting > 0) File.WriteAllBytes(dest, data[..preExisting]);
    long lastDone = 0, lastTotal = 0;
    var dl = new Downloader(_ => { }, (d, t, _) => { lastDone = d; lastTotal = t; }, server);
    await dl.DownloadManyAsync(new List<DownloadItem>
        { new() { Url = "https://example.invalid/model.bin", Destination = dest, MinimumBytes = 1000 } },
        1, CancellationToken.None);
    Check(File.ReadAllBytes(dest).SequenceEqual(data), name + ": bytes exact");
    Check(server.SawGet == expectGet, name + (expectGet ? ": GET happened" : ": exact-size file skipped, no GET"));
    Check(lastDone == data.Length && lastTotal == data.Length, name + ": progress ends at real byte total");
    if (name == "resume") Check(server.RangeFrom == preExisting, "resume sent the right Range header");
}
await RunCase("complete", true, data.Length, expectGet: false);
await RunCase("resume", true, 150_000, expectGet: true);
await RunCase("ignore-range", false, 150_000, expectGet: true);
await RunCase("fresh", true, 0, expectGet: true);

// Local file larger than the server copy must refuse, not truncate silently
{
    var dest = Path.Combine(dir, "toobig");
    File.WriteAllBytes(dest, data.Concat(new byte[10]).ToArray());
    bool threw = false;
    try
    {
        await new Downloader(_ => { }, (_, _, _) => { }, new FakeServer(data, true)).DownloadManyAsync(
            new List<DownloadItem>
            { new() { Url = "https://example.invalid/model.bin", Destination = dest, MinimumBytes = 1000 } },
            1, CancellationToken.None);
    }
    catch (IOException) { threw = true; }
    Check(threw && new FileInfo(dest).Length == data.Length + 10, "oversized local file refused, untouched");
}

// Hugging Face token (2.1.2): sent only to huggingface.co, only when
// one is saved; a gated 401/403 stops with plain-language steps
// instead of a retry loop or a bare "server said HTTP 401".
{
    var hfUrl = "https://huggingface.co/some/model.bin";
    var dest = Path.Combine(dir, "hf-token");
    var server = new FakeServer(data, true);
    await new Downloader(_ => { }, (_, _, _) => { }, server, hfToken: "hf_test123")
        .DownloadManyAsync(new List<DownloadItem>
            { new() { Url = hfUrl, Destination = dest, MinimumBytes = 1000 } },
            1, CancellationToken.None);
    Check(File.ReadAllBytes(dest).SequenceEqual(data)
          && server.Authorizations.Count > 0
          && server.Authorizations.All(a => a == "Bearer hf_test123"),
          "HF token: Bearer header on every huggingface.co request (HEAD and GET)");

    var dest2 = Path.Combine(dir, "hf-token-other-host");
    var server2 = new FakeServer(data, true);
    await new Downloader(_ => { }, (_, _, _) => { }, server2, hfToken: "hf_test123")
        .DownloadManyAsync(new List<DownloadItem>
            { new() { Url = "https://example.invalid/model.bin", Destination = dest2, MinimumBytes = 1000 } },
            1, CancellationToken.None);
    Check(server2.Authorizations.All(a => a == null),
          "HF token: never sent to other hosts");

    var dest3 = Path.Combine(dir, "hf-no-token");
    var server3 = new FakeServer(data, true);
    await new Downloader(_ => { }, (_, _, _) => { }, server3)
        .DownloadManyAsync(new List<DownloadItem>
            { new() { Url = hfUrl, Destination = dest3, MinimumBytes = 1000 } },
            1, CancellationToken.None);
    Check(server3.Authorizations.All(a => a == null),
          "HF token: no header when no token is saved (ungated behaviour unchanged)");

    var dest4 = Path.Combine(dir, "hf-gated");
    var server4 = new FakeServer(data, true)
    {
        InterceptGet = (_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized),
    };
    string gatedError = "";
    try
    {
        await new Downloader(_ => { }, (_, _, _) => { }, server4)
            .DownloadManyAsync(new List<DownloadItem>
                { new() { Url = hfUrl, Destination = dest4, MinimumBytes = 1000 } },
                1, CancellationToken.None);
    }
    catch (IOException e) { gatedError = e.Message; }
    Check(gatedError.Contains("licence-gated")
          && gatedError.Contains("Hugging Face token")
          && gatedError.Contains("Settings")
          && gatedError.Contains(dest4)
          && server4.GetCount == 1,
          "gated 401: plain-language stop naming the file and the fix, no retry loop");
}

// HfTokenStore: app-data roundtrip; blank and corrupt both mean none.
{
    var root = Directory.CreateDirectory(Path.Combine(
        Path.GetTempPath(), "lg-hftoken-" + Guid.NewGuid().ToString("N"))).FullName;
    Check(HfTokenStore.Load(root) == null, "HF token store: missing file means no token");
    Check(HfTokenStore.Save(root, "  hf_abc  ") && HfTokenStore.Load(root) == "hf_abc",
          "HF token store: save trims and load returns it");
    Check(HfTokenStore.Save(root, "") && HfTokenStore.Load(root) == null,
          "HF token store: blank clears the token");
    File.WriteAllText(HfTokenStore.PathFor(root), "{not json");
    Check(HfTokenStore.Load(root) == null, "HF token store: corrupt file means no token");
}

// Segmented downloads (shared on-disk format with the Python app): small
// injected segments and zero backoff, so every case runs in milliseconds
// against the same fake server, now with ranges, ETags and failure
// injection.
var segData = new byte[1_000_003];
new Random(11).NextBytes(segData);
const string SegUrl = "https://example.invalid/big.bin";
const long Seg = 100_000;
Downloader SegDownloader(FakeServer server, Action<long, long, string>? progress = null,
                         int connections = 4, Func<int, TimeSpan, TimeSpan>? retryDelay = null,
                         string? hfToken = null) =>
    new(_ => { }, progress ?? ((_, _, _) => { }), server, segmentBytes: Seg,
        maxConnections: connections, retryDelay: retryDelay ?? ((_, _) => TimeSpan.Zero),
        hfToken: hfToken);
DownloadItem SegItem(string dest, string url = SegUrl) =>
    new() { Url = url, Destination = dest, MinimumBytes = 1000 };
byte[] Slice(long from, long to) => segData[(int)from..(int)to];
bool NoState(string dest) => !File.Exists(dest + ".lgdownload.json") && !Directory.Exists(dest + ".lgparts");
(long? From, long? To) RangeOf(HttpRequestMessage r)
{
    var x = r.Headers.Range?.Ranges.FirstOrDefault();
    return (x?.From, x?.To);
}
void WriteSegState(string dest, long prefix, int assembled, string? etag = null,
                   long? remote = null, string url = SegUrl)
{
    Directory.CreateDirectory(dest + ".lgparts");
    File.WriteAllText(dest + ".lgdownload.json", JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["version"] = 1, ["url"] = url, ["remote_bytes"] = remote ?? segData.Length,
        ["etag"] = etag, ["prefix_bytes"] = prefix, ["segment_bytes"] = Seg,
        ["assembled_segments"] = assembled,
    }));
}
void WritePart(string dest, int seg, byte[] bytes) =>
    File.WriteAllBytes(Path.Combine(dest + ".lgparts", $"{seg:D6}.part"), bytes);
HttpResponseMessage WrongRange(HttpRequestMessage req)
{
    var (f, t) = RangeOf(req);
    var r = new HttpResponseMessage(HttpStatusCode.PartialContent)
        { Content = new ByteArrayContent(new byte[t!.Value - f!.Value + 1]) };
    r.Content.Headers.ContentRange = new ContentRangeHeaderValue(f.Value + 1, t.Value + 1, segData.Length);
    return r;
}
async Task SegRun(FakeServer server, string dest, int connections = 4) =>
    await SegDownloader(server, connections: connections)
        .DownloadManyAsync(new List<DownloadItem> { SegItem(dest) }, 1, CancellationToken.None);

// Fresh segmented assembly, byte for byte, progress exact and monotonic
{
    var dest = Path.Combine(dir, "seg-fresh");
    var server = new FakeServer(segData, true) { ETag = "\"v1\"" };
    long lastDone = 0, lastTotal = 0;
    var seen = new List<long>();
    await SegDownloader(server, (d, t, _) => { lastDone = d; lastTotal = t; seen.Add(d); })
        .DownloadManyAsync(new List<DownloadItem> { SegItem(dest) }, 1, CancellationToken.None);
    Check(File.ReadAllBytes(dest).SequenceEqual(segData), "segmented assembly byte-for-byte");
    Check(server.GetCount == 11 && server.GetRanges.All(r => r.From is long f && f % Seg == 0),
          "11 segment requests on segment boundaries");
    Check(NoState(dest), "state and parts removed after assembly");
    Check(lastDone == segData.Length && lastTotal == segData.Length
          && seen.Zip(seen.Skip(1), (a, b) => b >= a).All(v => v),
          "segmented progress monotonic, ends at the real total");
}
// panhead2016's case: an existing contiguous partial is the prefix and its bytes
// are never fetched again (and a '*' Content-Range total is accepted)
{
    var dest = Path.Combine(dir, "seg-prefix");
    File.WriteAllBytes(dest, Slice(0, 250_000));
    var server = new FakeServer(segData, true) { OmitRangeTotal = true };
    await SegRun(server, dest);
    Check(File.ReadAllBytes(dest).SequenceEqual(segData), "existing prefix + segmented remainder exact");
    Check(server.GetRanges.All(r => r.From >= 250_000) && server.GetRanges.Any(r => r.From == 250_000),
          "no request for prefix bytes, first segment starts at the prefix");
}
// Cancel mid-download: state (exact shared keys) and parts kept, resume
// refetches only what is missing and finishes exact
{
    var dest = Path.Combine(dir, "seg-cancel");
    using var cts = new CancellationTokenSource();
    var server = new FakeServer(segData, true)
    {
        ETag = "\"v1\"",
        InterceptGet = (_, n) => { if (n == 3) cts.Cancel(); return null; },
    };
    bool cancelled = false;
    try
    {
        await SegDownloader(server, connections: 1)
            .DownloadManyAsync(new List<DownloadItem> { SegItem(dest) }, 1, cts.Token);
    }
    catch (OperationCanceledException) { cancelled = true; }
    var doneStarts = Directory.GetFiles(dest + ".lgparts")
        .Where(p => new FileInfo(p).Length == Seg)
        .Select(p => long.Parse(Path.GetFileName(p)[..6]) * Seg).ToList();
    Check(cancelled && File.Exists(dest + ".lgdownload.json") && doneStarts.Count >= 2,
          "cancel keeps state and finished segments");
    using (var doc = JsonDocument.Parse(File.ReadAllText(dest + ".lgdownload.json")))
    {
        var root = doc.RootElement;
        Check(root.EnumerateObject().Select(p => p.Name).ToHashSet().SetEquals(new[]
              { "version", "url", "remote_bytes", "etag", "prefix_bytes", "segment_bytes", "assembled_segments" })
              && root.GetProperty("version").GetInt64() == 1
              && root.GetProperty("url").GetString() == SegUrl
              && root.GetProperty("remote_bytes").GetInt64() == segData.Length
              && root.GetProperty("etag").GetString() == "\"v1\""
              && root.GetProperty("prefix_bytes").GetInt64() == 0
              && root.GetProperty("segment_bytes").GetInt64() == Seg
              && root.GetProperty("assembled_segments").GetInt64() == 0,
              "state JSON is exactly the shared format, raw ETag included");
    }
    var resumed = new FakeServer(segData, true) { ETag = "\"v1\"" };
    await SegRun(resumed, dest);
    Check(File.ReadAllBytes(dest).SequenceEqual(segData) && NoState(dest), "resume after cancel exact");
    Check(resumed.GetRanges.All(r => !doneStarts.Contains(r.From ?? -1)),
          "finished segments are not fetched again");
}
// Hand-crafted crash state: exact parts, a partial part, a missing part and
// an overlong part (discarded and refetched)
{
    var dest = Path.Combine(dir, "seg-crash");
    File.WriteAllBytes(dest, Slice(0, 120_000));
    WriteSegState(dest, 120_000, 0, etag: "\"v1\"");
    WritePart(dest, 0, Slice(120_000, 220_000));
    WritePart(dest, 1, Slice(220_000, 250_000));       // partial
    WritePart(dest, 3, Slice(420_000, 520_000));
    WritePart(dest, 4, new byte[100_010]);             // overlong garbage
    var server = new FakeServer(segData, true) { ETag = "\"v1\"" };
    await SegRun(server, dest);
    Check(File.ReadAllBytes(dest).SequenceEqual(segData), "crash-state resume exact");
    Check(server.GetRanges.All(r => r.From != 120_000 && r.From != 420_000)
          && server.GetRanges.Any(r => r.From == 250_000)
          && server.GetRanges.Any(r => r.From == 520_000),
          "exact parts kept, partial part resumed mid-segment, overlong part refetched");
}
// Crash mid-assembly: state says 1 assembled, destination has an extra
// unfinished append — trimmed to the boundary, then completed exact
{
    var dest = Path.Combine(dir, "seg-mid-assembly");
    File.WriteAllBytes(dest, Slice(0, 100_000).Concat(new byte[40_000]).ToArray());
    WriteSegState(dest, 0, 1);
    WritePart(dest, 1, Slice(100_000, 200_000));
    var server = new FakeServer(segData, true);
    await SegRun(server, dest);
    Check(File.ReadAllBytes(dest).SequenceEqual(segData)
          && server.GetRanges.All(r => r.From != 0 && r.From != 100_000),
          "mid-assembly crash trimmed and completed exact");
}
// Destination shorter than the state claims: assembled recomputed down to
// the last whole segment really present, the rest fetched again
{
    var dest = Path.Combine(dir, "seg-shorter");
    File.WriteAllBytes(dest, Slice(0, 150_000));
    WriteSegState(dest, 0, 2);
    var server = new FakeServer(segData, true);
    await SegRun(server, dest);
    Check(File.ReadAllBytes(dest).SequenceEqual(segData)
          && server.GetRanges.Any(r => r.From == 100_000) && server.GetRanges.All(r => r.From != 0),
          "shorter-than-state destination resumes from the last whole segment");
}
// A state file means never skipped: an exact-size-looking destination with
// no assembled segments is not complete
{
    var dest = Path.Combine(dir, "seg-holes");
    File.WriteAllBytes(dest, new byte[segData.Length]);
    WriteSegState(dest, 0, 0);
    var server = new FakeServer(segData, true);
    await SegRun(server, dest);
    Check(server.GetCount == 11 && File.ReadAllBytes(dest).SequenceEqual(segData),
          "exact-size-looking file with a state is not skipped");
}
// Fully assembled state completes with no GET and cleans up
{
    var dest = Path.Combine(dir, "seg-assembled");
    File.WriteAllBytes(dest, segData);
    WriteSegState(dest, 0, 11);
    var server = new FakeServer(segData, true);
    await SegRun(server, dest);
    Check(!server.SawGet && NoState(dest) && File.ReadAllBytes(dest).SequenceEqual(segData),
          "fully assembled state verified, cleaned up, no GET");
}
// A valid state continues segmented even below the size threshold
{
    var dest = Path.Combine(dir, "seg-below-threshold");
    File.WriteAllBytes(dest, Slice(0, 950_000));
    WriteSegState(dest, 950_000, 0);
    var server = new FakeServer(segData, true);
    await SegRun(server, dest);
    Check(File.ReadAllBytes(dest).SequenceEqual(segData)
          && server.GetRanges.Count == 1 && server.GetRanges[0] == (950_000L, (long)segData.Length - 1),
          "valid state below threshold still segmented (bounded range)");
}
// Server ignores Range (200 on a segment): siblings stopped, state/parts
// dropped, single-stream fallback finishes exact with the prefix kept safe
{
    var dest = Path.Combine(dir, "seg-range-ignored");
    File.WriteAllBytes(dest, Slice(0, 150_000));
    var server = new FakeServer(segData, honourRange: false);
    await SegRun(server, dest);
    Check(File.ReadAllBytes(dest).SequenceEqual(segData) && NoState(dest),
          "200 on a segment falls back to one stream, exact, no state left");
}
// Wrong Content-Range: retried when transient, never written when persistent
{
    var dest = Path.Combine(dir, "seg-wrong-once");
    int wronged = 0;
    var server = new FakeServer(segData, true)
    {
        InterceptGet = (req, _) => RangeOf(req).From == 200_000 && Interlocked.Increment(ref wronged) == 1
            ? WrongRange(req) : null,
    };
    await SegRun(server, dest);
    Check(File.ReadAllBytes(dest).SequenceEqual(segData), "transient wrong Content-Range retried to exact");

    var dest2 = Path.Combine(dir, "seg-wrong-always");
    int attempts = 0;
    var bad = new FakeServer(segData, true)
    {
        InterceptGet = (req, _) =>
        {
            if (RangeOf(req).From != 200_000) return null;
            Interlocked.Increment(ref attempts);
            return WrongRange(req);
        },
    };
    bool threw = false;
    try { await SegRun(bad, dest2); } catch (IOException) { threw = true; }
    Check(threw && attempts == 4 && new FileInfo(dest2).Length == 0
          && File.Exists(dest2 + ".lgdownload.json")
          && !File.Exists(Path.Combine(dest2 + ".lgparts", "000002.part")),
          "persistent wrong Content-Range fails after 4 attempts, nothing written or assembled");
    await SegRun(new FakeServer(segData, true), dest2);
    Check(File.ReadAllBytes(dest2).SequenceEqual(segData), "and the next run completes it exact");
}
// Transient failures: 429 with a huge Retry-After (capped at 120 s), 503,
// and a connection that ends early mid-segment
{
    var dest = Path.Combine(dir, "seg-transient");
    int tries = 0, shorted = 0;
    var delays = new List<TimeSpan>();
    var server = new FakeServer(segData, true)
    {
        InterceptGet = (req, _) =>
        {
            var (from, _) = RangeOf(req);
            if (from == 300_000)
            {
                int n = Interlocked.Increment(ref tries);
                if (n == 1)
                {
                    var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(999));
                    return r;
                }
                if (n == 2) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            if (from == 500_000 && Interlocked.Increment(ref shorted) == 1)
            {
                var r = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    { Content = new ByteArrayContent(Slice(500_000, 540_000)) };
                r.Content.Headers.ContentRange = new ContentRangeHeaderValue(500_000, 599_999, segData.Length);
                r.Content.Headers.ContentLength = Seg; // promises the segment, sends 40%
                return r;
            }
            return null;
        },
    };
    await SegDownloader(server, retryDelay: (_, suggested) =>
        { lock (delays) delays.Add(suggested); return TimeSpan.Zero; })
        .DownloadManyAsync(new List<DownloadItem> { SegItem(dest) }, 1, CancellationToken.None);
    Check(File.ReadAllBytes(dest).SequenceEqual(segData), "429/503/early-end segments retry to exact");
    Check(delays.Contains(TimeSpan.FromSeconds(120)) && delays.Contains(TimeSpan.FromSeconds(5))
          && delays.Contains(TimeSpan.FromSeconds(2)),
          "Retry-After respected and capped at 120s, plain backoff otherwise");
    Check(server.GetRanges.Any(r => r.From == 540_000), "early-ended segment resumes from its part length");
}
// Gated 403 on segments (2.1.2): every segment is refused once, the
// download stops with the plain-language gated message, and the
// token rides on the segment requests when one is saved
{
    var dest = Path.Combine(dir, "seg-gated");
    var server = new FakeServer(segData, true)
    {
        InterceptGet = (_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden),
    };
    string gatedError = "";
    try
    {
        await SegDownloader(server, hfToken: "hf_test123")
            .DownloadManyAsync(new List<DownloadItem>
                { SegItem(dest, "https://huggingface.co/big.bin") }, 1, CancellationToken.None);
    }
    catch (IOException e) { gatedError = e.Message; }
    Check(gatedError.Contains("licence-gated") && gatedError.Contains("Hugging Face token"),
          "gated 403 on segments: plain-language stop, not a bare HTTP error");
    Check(server.GetCount == 11, "gated 403 on segments: one attempt per segment, no retries");
    Check(server.Authorizations.Where(a => a != null).All(a => a == "Bearer hf_test123"),
          "HF token: Bearer header on segment requests too");
}
// Exact complete file with no state: skipped, no GET, even at segmented size
{
    var dest = Path.Combine(dir, "seg-complete");
    File.WriteAllBytes(dest, segData);
    var server = new FakeServer(segData, true);
    await SegRun(server, dest);
    Check(!server.SawGet && NoState(dest), "exact-size big file skipped, no GET");
}
// Small file and unknown size stay single-stream, no state or parts
{
    var small = Slice(0, 50_000);
    var dest = Path.Combine(dir, "seg-small");
    var server = new FakeServer(small, true);
    await SegRun(server, dest);
    Check(File.ReadAllBytes(dest).SequenceEqual(small) && server.GetCount == 1
          && server.GetRanges[0].From == null && NoState(dest), "small file single-stream, no state/parts");

    var dest2 = Path.Combine(dir, "seg-unknown-size");
    var hidden = new FakeServer(segData, true) { HideHeadLength = true };
    await SegRun(hidden, dest2);
    Check(File.ReadAllBytes(dest2).SequenceEqual(segData) && hidden.GetCount == 1 && NoState(dest2),
          "unknown size single-stream, no state/parts");
}
// One connection budget across the whole batch, progress ends exact
{
    var a = Path.Combine(dir, "seg-batch-a");
    var b = Path.Combine(dir, "seg-batch-b");
    var server = new FakeServer(segData, true) { GetDelayMs = 25 };
    long lastDone = 0, lastTotal = 0;
    await SegDownloader(server, (d, t, _) => { lastDone = d; lastTotal = t; }, connections: 3)
        .DownloadManyAsync(new List<DownloadItem>
            { SegItem(a), SegItem(b, "https://example.invalid/big2.bin") }, 2, CancellationToken.None);
    Check(File.ReadAllBytes(a).SequenceEqual(segData) && File.ReadAllBytes(b).SequenceEqual(segData),
          "two segmented files in one batch exact");
    Check(server.MaxActiveGets <= 3 && server.MaxActiveGets >= 2,
          "connections shared across the batch, never over the cap");
    Check(lastDone == 2L * segData.Length && lastTotal == 2L * segData.Length,
          "batch progress ends at the combined total");
}
// Server copy changed (ETag, size, URL): that file starts fresh, safely.
// Corrupt state: segments discarded, contiguous destination kept.
{
    var dest = Path.Combine(dir, "seg-etag-changed");
    File.WriteAllBytes(dest, new byte[200_000]);
    WriteSegState(dest, 200_000, 0, etag: "\"old\"");
    WritePart(dest, 0, new byte[Seg]);
    var server = new FakeServer(segData, true) { ETag = "\"new\"" };
    await SegRun(server, dest);
    Check(File.ReadAllBytes(dest).SequenceEqual(segData) && server.GetRanges.Any(r => r.From == 0),
          "ETag change restarts the file fresh");

    var dest2 = Path.Combine(dir, "seg-size-changed");
    File.WriteAllBytes(dest2, new byte[1_100_000]); // bigger than the new server copy
    WriteSegState(dest2, 1_100_000, 0, remote: 1_200_000);
    var server2 = new FakeServer(segData, true);
    await SegRun(server2, dest2);
    Check(File.ReadAllBytes(dest2).SequenceEqual(segData) && server2.GetRanges.Any(r => r.From == 0),
          "size change restarts fresh instead of refusing as oversized");

    var dest3 = Path.Combine(dir, "seg-url-changed");
    File.WriteAllBytes(dest3, new byte[200_000]);
    WriteSegState(dest3, 200_000, 0, url: "https://example.invalid/other.bin");
    var server3 = new FakeServer(segData, true);
    await SegRun(server3, dest3);
    Check(File.ReadAllBytes(dest3).SequenceEqual(segData) && server3.GetRanges.Any(r => r.From == 0),
          "URL change restarts the file fresh");

    var dest4 = Path.Combine(dir, "seg-corrupt");
    File.WriteAllBytes(dest4, Slice(0, 200_000));
    Directory.CreateDirectory(dest4 + ".lgparts");
    WritePart(dest4, 0, new byte[Seg]);
    File.WriteAllText(dest4 + ".lgdownload.json", "not json {");
    var server4 = new FakeServer(segData, true);
    await SegRun(server4, dest4);
    Check(File.ReadAllBytes(dest4).SequenceEqual(segData) && server4.GetRanges.All(r => r.From >= 200_000),
          "corrupt state discards segments, keeps the contiguous prefix");
}

// DPI layout arithmetic + the 2026-12-14 clipped-Setup regression guards.
// Linux cannot render WinForms, so these pin the maths and forbid the
// exact patterns that caused it; actual rendering needs panhead2016's PC.
Check(LayoutLogic.Px(96, 100) == 100 && LayoutLogic.Px(120, 100) == 125
      && LayoutLogic.Px(144, 100) == 150 && LayoutLogic.Px(168, 100) == 175
      && LayoutLogic.Px(192, 100) == 200 && LayoutLogic.Px(0, 100) == 100,
      "logical units scale at 100/125/150/175/200%");
Check(LayoutLogic.ContentWidth(1050, 40, 1150) == 970
      && LayoutLogic.ContentWidth(7680, 64, 1840) == 1840
      && LayoutLogic.ContentLeft(7680, 64, 1840) == 2920,
      "column uses the window, caps and centres on ultrawide");
Check(LayoutLogic.ClampToWorkingArea(2720, 1800, 1840, 1200, 1920, 1040) == (1920, 1040)
      && LayoutLogic.ClampToWorkingArea(800, 600, 920, 600, 1920, 1040) == (920, 600),
      "scaled window/minimum never exceed the working area");
// The blank-Setup regression (2026-12-14): unbounded measurement into a
// manually-bounded column.  Heights are sane and the stack total always
// covers the last visible child, at every DPI, with hidden rows mixed in.
Check(LayoutLogic.SaneTextHeight(int.MaxValue, 30, 0, 6) == 8198
      && LayoutLogic.SaneTextHeight(0, 30, 0, 6) == 36
      && LayoutLogic.SaneTextHeight(-5, 30, 10, 6) == 46
      && LayoutLogic.SaneTextHeight(12, 30, 0, 6) == 36,
      "measured text height can never be negative, tiny or enormous");
foreach (var dpi in new[] { 96, 120, 144, 168, 192 })
{
    int S(int v) => LayoutLogic.Px(dpi, v);
    // Realistic Setup rows: title, intro, headings, fields, 7 packs,
    // hidden FLUX licence, licences, shortcuts, note.
    var rows = new List<(int, int, bool)>
    {
        (S(44), S(6), true), (S(40), S(6), true), (S(24), S(6), true),
        (S(36), S(6), true), (S(22), S(6), true), (S(24), S(6), true),
        (S(22), S(6), true), (S(36), S(6), true), (S(24), S(6), true),
        (S(22), S(6), true),
    };
    for (int i = 0; i < 7; i++) rows.Add((S(48), S(4), true));
    rows.AddRange(new (int, int, bool)[]
    {
        (S(26), S(6), true), (S(24), S(6), true), (0, S(6), false),
        (0, S(6), false), (S(44), S(6), true), (S(66), S(6), true),
        (S(24), S(6), true), (S(26), S(6), true), (S(26), S(6), true),
        (S(80), S(4), true),
    });
    var (tops, total) = LayoutLogic.Stack(rows, S(18), S(18));
    int last = rows.FindLastIndex(r => r.Item3);
    Check(total >= tops[last] + rows[last].Item1 + S(18)
          && tops[0] == S(18) && tops.Zip(tops.Skip(1), (a, b) => b >= a).All(v => v)
          && total > S(800) && total < S(1600),
          $"Setup stack at {dpi} DPI covers every row, scrolls, never blanks");
}
Check(LayoutLogic.Stack(new List<(int, int, bool)> { (int.MaxValue, 6, true), (30, 6, true) }, 18, 18).Total < 100_000,
      "stack arithmetic cannot overflow on a bad measurement");

// Row wrapping (2026-12-14 main-window regression): Dock=Top + AutoSize
// flow rows that were also hand-placed had their bounds overridden by
// the parent's dock layout, so header buttons sat on the title and the
// composer rows piled up hidden at the top.  Rows are arithmetic now.
{
    var row = new List<(int, int, bool)> { (100, 30, true), (80, 40, true), (60, 20, true) };
    var (one, oneH) = LayoutLogic.WrapRows(row, 300, 8, 6);
    Check(oneH == 40 && one[0] == (0, 5, 100, 30) && one[1] == (108, 0, 80, 40)
          && one[2] == (196, 10, 60, 20),
          "one line: in order, gapped, centred vertically, height is the tallest");
    var (wrapped, wrappedH) = LayoutLogic.WrapRows(row, 200, 8, 6);
    Check(wrappedH == 66 && wrapped[2] == (0, 46, 60, 20)
          && wrapped[0].Y + wrapped[0].H <= 40 && wrapped[1].Y + wrapped[1].H <= 40,
          "wrapping: the third button takes its own line below, height covers it");
    var (right, _) = LayoutLogic.WrapRows(row, 300, 8, 6, alignRight: true);
    Check(right[0].X == 44 && right[2].X + right[2].W == 300,
          "right-aligned row ends exactly at the right edge");
    var (hidden, hiddenH) = LayoutLogic.WrapRows(
        new List<(int, int, bool)> { (100, 30, true), (80, 40, false), (0, 0, true), (60, 20, true) },
        300, 8, 6);
    Check(hiddenH == 30 && hidden[1] == (0, 0, 0, 0) && hidden[2] == (0, 0, 0, 0)
          && hidden[3].X == 108,
          "hidden and empty items take no room (Cancel, an empty status)");
    var (over, overH) = LayoutLogic.WrapRows(
        new List<(int, int, bool)> { (500, 30, true), (60, 20, true) }, 200, 8, 6);
    Check(over[0].W == 200 && over[1].Y == 36 && overH == 56,
          "an oversized item is clamped to the row, never off the edge");
    Check(LayoutLogic.WrapRows(new List<(int, int, bool)>(), 200, 8, 6).Height == 0
          && LayoutLogic.WrapRows(new List<(int, int, bool)> { (10, 10, false) }, 200, 8, 6).Height == 0
          && LayoutLogic.NaturalWidth(row, 8) == 256
          && LayoutLogic.NaturalWidth(new List<(int, int, bool)> { (10, 10, false) }, 8) == 0,
          "empty rows are zero height; natural width is items plus gaps");
    // The invariants, at every DPI and from a phone-narrow row to an
    // ultrawide one, for a queue-footer's worth of buttons plus a status.
    foreach (var dpi in new[] { 96, 144, 192 })
    {
        int S(int v) => LayoutLogic.Px(dpi, v);
        var items = new[] { 110, 96, 44, 44, 86, 118, 112, 140, 150, 108 }
            .Select((w, i) => (S(w), S(i == 9 ? 54 : 36), true)).ToList();
        foreach (var width in new[] { S(180), S(320), S(520), S(900), S(2400) })
        {
            var (places, height) = LayoutLogic.WrapRows(items, width, S(8), S(6));
            bool inside = places.All(p => p.X >= 0 && p.Y >= 0 && p.X + p.W <= width
                                           && p.Y + p.H <= height);
            bool overlap = false;
            for (int i = 0; i < places.Length; i++)
                for (int j = i + 1; j < places.Length; j++)
                    overlap |= places[i].X < places[j].X + places[j].W
                        && places[j].X < places[i].X + places[i].W
                        && places[i].Y < places[j].Y + places[j].H
                        && places[j].Y < places[i].Y + places[i].H;
            Check(inside && !overlap && height == places.Max(p => p.Y + p.H),
                  $"row at {dpi} DPI, {width}px wide: inside, no overlap, height covers the last line");
        }
    }
    // Header: beside the title when it fits, below it when it does not.
    Check(LayoutLogic.HeaderButtons(1360, 20, 24, 300, 420) == (false, 920, 420),
          "header buttons right-aligned beside the title on a wide window");
    Check(LayoutLogic.HeaderButtons(700, 20, 24, 300, 420) == (true, 20, 660)
          && LayoutLogic.HeaderButtons(420, 20, 24, 300, 500) == (true, 20, 380),
          "narrow header: buttons below the title block at full width, never over it");
    // Boxes on screen (real Windows, 2026-12-17): the field grid,
    // the tile menu and combo dropdowns, at every DPI-ish width and
    // at every screen edge, negative-coordinate monitors included.
    foreach (int width in new[] { 201, 420, 782, 783, 804, 1601 })
        foreach (int gap in new[] { 0, 10, 20, 41 })
        {
            var (l, r) = LayoutLogic.TwoColumns(width, gap);
            Check(l.X == 0 && l.W > 0 && r.X >= l.X + l.W && r.W > 0
                  && r.X + r.W <= width,
                  $"two columns inside {width}px (gap {gap}): no combo past the panel");
        }
    foreach (var (aRight, aBottom) in new[] { (3823, 2128), (3823, 120), (100, 2128),
                                             (100, 100), (9999, 9999), (-500, -500) })
    {
        var (x, y) = LayoutLogic.PopupPlace(aRight, aBottom, 420, 560, 0, 0, 3823, 2128, 8);
        Check(x >= 0 && y >= 0 && x + 420 <= 3823 && y + 560 <= 2128,
              $"tile menu clamped on screen from anchor {aRight},{aBottom}");
    }
    Check(LayoutLogic.PopupPlace(3800, 2000, 420, 560, 0, 0, 3823, 2128, 8) == (3380, 1440)
          && LayoutLogic.PopupPlace(3800, 300, 420, 560, 0, 0, 3823, 2128, 8) == (3380, 308)
          && LayoutLogic.PopupPlace(-100, 1000, 420, 560, -1920, 0, 0, 1080, 8) == (-520, 440),
          "menu opens up from the button, flips below near the top, negative monitors work");
    Check(LayoutLogic.DropDownWidth(3000, 382, 452, 0, 3823) == 3000
          && LayoutLogic.DropDownWidth(9000, 382, 452, 0, 3823) == 3371
          && LayoutLogic.DropDownWidth(900, 382, 3600, 0, 3823) == 223
          && LayoutLogic.DropDownWidth(100, 382, 452, 0, 3823) == 382,
          "dropdown shows its longest item only while it fits right of the box");
}

// Setup terminal state (panhead2016, 2026-12-14): Phase/Bytes queue their UI
// update, "Finishing up" is synchronous, so the queued callback used to
// run AFTER "Setup finished" and restart the marquee.  Simulate the
// queue exactly: stale callbacks must lose, every time.
{
    foreach (var terminal in new[] { "Setup finished.", "Setup hit a problem.", "Cancelled — nothing was deleted." })
    {
        var gate = new ProgressGate();
        var queued = new List<Action>();
        string status = "";
        bool marquee = false;
        gate.Begin();
        void Phase(string s) { int run = gate.Current; queued.Add(() => { if (gate.Live(run)) { status = s; marquee = true; } }); }
        void Bytes() { int run = gate.Current; queued.Add(() => { if (gate.Live(run)) status = "downloading"; }); }
        Phase("Downloading models — segmented, resumable");
        queued.ForEach(a => a()); queued.Clear();      // the pump ran these
        Bytes();
        Phase("Finishing up");                          // queued, not yet run
        gate.Finish();                                  // terminal wins first
        status = terminal; marquee = false;
        queued.ForEach(a => a());                       // the stale callbacks run now
        Check(status == terminal && !marquee,
              $"stale Phase/Bytes cannot overwrite \"{terminal}\" or restart the bar");
    }
    var again = new ProgressGate();
    int first = again.Begin();
    again.Finish();
    int second = again.Begin();
    Check(!again.Live(first) && again.Live(second) && again.Current == second,
          "a callback from an earlier Setup run cannot touch a later run");
}

// PanGen rename and migration decisions.
Check(Logic.AppName == "PanGen" && Logic.OldAppName == "Local Generator"
      && Logic.ModeFor(@"C:\x\PanGen.exe", Array.Empty<string>()) == RunMode.Launcher
      && Logic.ModeFor(@"C:\x\PanGen-Setup.exe", Array.Empty<string>()) == RunMode.Installer,
      "PanGen launches, PanGen-Setup installs, old name kept for migration only");
Check(Logic.ChooseInstallDir("exe", true, "old", true, "new", true) == "exe"
      && Logic.ChooseInstallDir("exe", false, "old", true, "new", true) == "new"
      && Logic.ChooseInstallDir("exe", false, "old", true, "new", false) == "old"
      && Logic.ChooseInstallDir("exe", false, "old", false, "new", false) == "new",
      "Setup defaults: install beside it, then the old AppData install in place, then PanGen");
{
    var probe = new DirectoryInfo(AppContext.BaseDirectory);
    while (probe != null && !File.Exists(Path.Combine(probe.FullName, "windows", "UiLayout.cs"))
           && !File.Exists(Path.Combine(probe.FullName, "UiLayout.cs"))) probe = probe.Parent;
    var win = probe == null ? null
        : File.Exists(Path.Combine(probe.FullName, "UiLayout.cs")) ? probe.FullName
        : Path.Combine(probe.FullName, "windows");
    Check(win != null, "windows source found for layout regression scan");
    var src = string.Join("\n", Directory.GetFiles(win!, "*.cs").Select(File.ReadAllText));
    var csproj = File.ReadAllText(Path.Combine(win!, "LocalGenerator.csproj"));
    Check(csproj.Contains("PerMonitorV2") && src.Contains("AutoScaleMode.None")
          && !src.Contains("AutoScaleDimensions"), "PerMonitorV2 + manual scaling only, no WinForms autoscale");
    Check(!src.Contains(", int.MaxValue)") && src.Contains("AutoScrollMinSize")
          && src.Contains("Shown +="), "finite text measurement, scroll min size, relayout on Shown");
    Check(!src.Contains("const int W = 728") && !src.Contains("Height = 42")
          && !System.Text.RegularExpressions.Regex.IsMatch(src, @"note\.Height = \d+|text\.Height = \d+|title\.Height = \d+|meta\.Height = \d+"),
          "no fixed text heights or fixed Setup column");
    Check(src.Contains("class ResponsiveLabel") && src.Contains("class ResponsiveCheckBox")
          && src.Contains("TextFormatFlags.WordBreak"), "measured wrapping text controls");
    // The exact pattern behind panhead2016's overlapping main window, banned:
    // no flow/table panel anywhere, hand-placed rows are Dock=None +
    // AutoSize=false, and every row goes through WrapRows.
    Check(!src.Contains("new FlowLayoutPanel") && !src.Contains("NativeUi.Flow")
          && !src.Contains("FlowHeight") && !src.Contains("new TableLayoutPanel")
          && src.Contains("class RowPanel") && src.Contains("LayoutLogic.WrapRows")
          && src.Contains("Dock = DockStyle.None;") && src.Contains("AutoSize = false;"),
          "no docked AutoSize flow rows anywhere; RowPanel arithmetic only");
    Check(src.Contains("\"Drop an image or a whole folder here\"")
          && !src.Contains("50 photos"),
          "drop headline is exactly what panhead2016 asked for, no 50 photos in the UI");
    Check(src.Contains("_gate.Finish()") && src.Contains("if (!_gate.Live(run)) return;")
          && src.Contains("AcceptButton = _primary"),
          "Setup terminal state closes the progress gate and defaults to Launch");
    // Rename: the old name survives in C# only as the migration constant,
    // the mutex is deliberately the old one (old and new can never run
    // at once), and the deliverables are PanGen-named.
    var root = Directory.GetParent(win!)!.FullName;
    var readme = File.ReadAllText(Path.Combine(root, "README.md"));
    var backend = File.ReadAllText(Path.Combine(root, "app", "wallpaper_app.py"));
    var build = File.ReadAllText(Path.Combine(win!, "build.sh"));
    Check(src.Split("Local Generator").Length == 2
          && src.Contains("OldAppName = \"Local Generator\"")
          && src.Contains(@"Local\LocalGeneratorLauncher")
          && csproj.Contains("<AssemblyName>PanGen</AssemblyName>")
          && csproj.Contains("<Product>PanGen</Product>"),
          "old name only as the migration constant; shared mutex; PanGen assembly");
    Check(build.Contains("PanGen-Setup-$VERSION.exe") && build.Contains("PanGen-$VERSION.zip")
          && build.Contains("VERSION=\"" + Logic.Version + "\"")
          && !build.Contains("Local-Generator-Setup") && !build.Contains("Local Generator.exe")
          && File.Exists(Path.Combine(root, "Start PanGen.bat"))
          && File.Exists(Path.Combine(root, "Stop PanGen.bat")),
          "build.sh makes the versioned Setup and ZIP; Start/Stop PanGen helpers");
    Check(readme.StartsWith("# PanGen") && readme.Contains("PanGen-Setup")
          && !readme.Contains("50 photos") && !readme.Contains("Local-Generator-Setup")
          && backend.Contains("\"app\": \"PanGen\"") && !backend.Contains("Local Generator"),
          "README and backend are PanGen; backend identifies itself to the launcher");
    // panhead2016's real-Windows ghosting AND flashing video (2026-12-14).
    // Hosts are opaque/buffered and a manual pass repaints host
    // backgrounds only -- recursive Invalidate(true) erased the result
    // picture once per progress poll, so it is banned outright.  The
    // poll path itself is sliced out and checked: Status,
    // RenderProgress and the batch line may only ask the geometry
    // gate, never LayoutRight directly, and cards restack only on a
    // width/DPI/count change.
    string SourceSlice(string from, string to)
    {
        int a = src.IndexOf(from, StringComparison.Ordinal);
        int b = a < 0 ? -1 : src.IndexOf(to, a, StringComparison.Ordinal);
        return a < 0 || b < 0 ? "" : src[a..b];
    }
    var status = SourceSlice("private void Status(string text)", "private void ShowBanner");
    var progress = SourceSlice("private void RenderProgress", "/// Start one /unified job");
    var batch = SourceSlice("void BatchProgress(double fraction = 0)", "int done = 0, failed = 0");
    var poll = SourceSlice("ProgressUpdate(() =>", "foreach (var result in");
    Check(src.Contains("class BufferedPanel") && !src.Contains("Invalidate(true)")
          && src.Contains("ControlStyles.ResizeRedraw")
          && src.Contains("Ui.RepaintHosts(_leftScroll, _composer")
          && src.Contains("Ui.RepaintHosts(_right, _progressPanel, _queuePanel, _resultsScroll, _results)")
          && !src.Contains("_results = new Panel { BackColor = Color.Transparent }"),
          "opaque buffered hosts, background-only repaint, recursive invalidation banned");
    Check(status.Contains("RelayoutRightIfGeometryChanged();") && !status.Contains("LayoutRight();")
          && progress.Contains("RelayoutRightIfGeometryChanged();") && !progress.Contains("LayoutRight();")
          && batch.Contains("RelayoutRightIfGeometryChanged();") && !batch.Contains("LayoutRight();")
          && poll.Contains("Status(") && poll.Contains("RenderProgress(job);") && poll.Contains("onJob?.Invoke(job);"),
          "one poll transaction; status/progress/batch never relayout unconditionally");
    Check(src.Contains("if (RightGeometry() != _rightGeometry) LayoutRight();")
          && src.Contains("resultsKey != _resultsLayoutKey")
          && src.Contains("if (label.Text != text) label.Text = text;")
          && src.Contains("LayoutProgressIfGeometryChanged();")
          && src.Contains("if (_progress.Text != progressText)"),
          "geometry gates for generation and Setup ticks; changed text only; cards cached by width/DPI/count");
    Check(src.Contains("_optionsLabel")
          && src.Contains("fields.Add((_modelLabel, _model))")
          && src.Contains("fields.Add((_editModelLabel, _editModel))")
          && src.Contains("fields.Add((_modelLabel, _modelFixed))")
          && !src.Contains("_bestQuality") && !src.Contains("ApplyBestQuality")
          && !src.Contains("fixed for Create"),
          "no quality toggle; the Model dropdown in Options is the only model choice");
    Check(src.Contains("\"7680 wide\"") && src.Contains("7680 × 2160 exact")
          && src.Contains("Full native pass")
          && src.Contains("Custom width") && src.Contains("ApplyUpscaleDefault();")
          && src.Contains("_upscaleChoice.MarkExplicit(UpscaleContext())")
          && src.Contains("_upscaleScaleButtons")
          && !src.Contains("ComboBox _upscaleScale"),
          "exact 7680 default as a pill beside 2x, the full 4x and Custom; manual picks settle the input");
    Check(!src.Contains("_bestCard") && !src.Contains("BestQualityApplies")
          && !src.Contains("On = Qwen best") && !src.Contains("Off = Klein fast")
          && !src.Contains("Off = FLUX Fill")
          && src.Contains("Big amber Generate directly under Options")
          && src.Contains("no leftover gap")
          && src.Contains("D(900)") && src.Contains("D(132)") && src.Contains("D(797)")
          && src.Contains("_toolbarButtons") && src.Contains("_outputFolderButton") && !src.Contains("_sidebarButtons"),
          "E1 2.0: mockup measurements, left panel, Generate directly under Options with no card or gap");
    Check(src.Contains("RemoveOldLaunchers") && src.Contains("RemoveOldShortcuts")
          && src.Contains("OldUninstallKey") && src.Contains("Uninstall\\PanGen"),
          "Setup cleans its own old launcher, shortcuts and Apps entry");
    // panhead2016, 2026-12-14, on his dad's PC, three bugs in one night.
    // Typing: the composer pass hid every task control first, so
    // hiding the focused prompt cascaded focus to Details & advanced
    // on every route refresh.  Nothing is hidden up front now, the
    // route refresh relayouts only on a geometry change, and the pass
    // gives focus, caret and scroll back exactly.
    var composer = SourceSlice("private void LayoutComposerCore()", "private readonly List<(Label Label");
    var sizeDetail = SourceSlice("private void UpdateSizeDetail()", "// ---- input");
    Check(composer.Contains("var placed = new HashSet<Control>();")
          && composer.Contains("if (!placed.Contains(c) && !(_fieldHosts.TryGetValue(c, out var h) && placed.Contains(h)))")
          && !composer.Contains("{ b.Visible = false;")
          && composer.IndexOf("if (!placed.Contains(c)", StringComparison.Ordinal)
             > composer.IndexOf("int extra = LayoutAdvanced(width);", StringComparison.Ordinal)
          && composer.Contains("focused.Focus();")
          && composer.Contains("_leftScroll.ScrollTo(scrollY);")
          && composer.Contains("text.Select("),
          "composer hides only what it did not place, at the end; focus, caret and scroll restored");
    // E1 QA, 2026-12-16: the hint under Generate already said "Add an
    // image to generate", and a route bar under it said it again,
    // with a middot tech chain and a half-clipped sentence at the
    // panel bottom.  One immediate status now (a real problem whole
    // and wrapped, never buried), then labelled ADVANCED controls
    // and TECHNICAL DETAIL that never start in a bottom sliver.
    var advanced = SourceSlice("private int LayoutAdvanced(int width)", "private bool _layingOutRight;");
    Check(!src.Contains("Wrapped(_routeNote")
          && src.Contains("private string GenerateHint()")
          && src.Contains("_routeKind == NativeNoteKind.Error && _routeText != \"\"")
          && composer.Contains("viewport - y < D(420)")
          && composer.Contains("y = viewport + D(48);")
          && src.Contains("Section(\"ADVANCED\")") && src.Contains("Section(\"TECHNICAL DETAIL\")")
          && advanced.Contains("Header(_advancedLabel);") && advanced.Contains("Header(_technicalLabel);")
          && advanced.Contains("Block(_routeCaption, (_routeNote, showRoute));")
          && advanced.Contains("Block(_sizeCaption, (_sizeDetail, showSize));")
          && advanced.Contains("Block(_backendCaption, (_routeDetail, showBackend));")
          && advanced.IndexOf("Header(_advancedLabel);", StringComparison.Ordinal)
             < advanced.IndexOf("Header(_technicalLabel);", StringComparison.Ordinal)
          && src.Contains("private static string DetailLines(string text)")
          && src.Contains("Klein model: {NativeJson.Str")
          && !src.Contains("profile  ·  ComfyUI"),
          "E1 below Generate: no duplicate route bar, labelled ADVANCED/TECHNICAL DETAIL, no clipped sliver, one fact per line");
    Check(sizeDetail.Contains("LayoutComposerIfGeometryChanged();")
          && !sizeDetail.Contains("\n        LayoutComposer();")
          && src.Contains("task == \"wallpaper\" && _prompt.Text != NativeTasks.BackgroundPrompt")
          && src.Contains("_prompt.TextChanged += (_, _) => Changed();")
          && src.Contains("_routeTimer.Stop(); _routeTimer.Start();"),
          "typing is debounced and a route refresh relayouts only when geometry really changed");
    // Scrolling: ResumeLayout(false) left the results range stale (no
    // scrollbar at all in Wine) and a wheel over a card went to the
    // card.  One explicit sync per pass, and wheel routing by pointer.
    var right = SourceSlice("private void LayoutRight()", "private void LayoutRightCore()");
    Check(right.Contains("_resultsScroll.SyncScrollbars(_resultsScrollY);")
          && src.Contains("class PanScrollPanel")
          && src.Contains("PerformLayout();")
          && src.Contains("0x020A")
          && src.Contains("ListBox or DataGridView")
          && src.Contains("TextBox { Multiline: true }")
          && src.Contains("WheelRouting.Attach(this);")
          && src.Contains("WheelRouting.Attach(form);"),
          "results scrollbar synced after every suspended pass; wheel scrolls the side it is over");
    // Delete: one shared path for the card and History, the backend
    // contract, and no stale promise that PNGs are never deleted.
    Check(src.Contains("\"/delete-result\"")
          && src.Contains("NativeDelete.Body(file, historyId)")
          && src.Contains("deletedNames.Sum(n => NativeDelete.ScrubBatch(_batch, n))")
          && src.Contains("\"transparent_files\"")
          && src.Contains("PersistBatch();")
          && src.Contains("if (isInput) ClearInput();")
          && src.Contains("\"Remove record only\"")
          && src.Contains("Delete removes the history entry and the actual output PNG")
          && !src.Contains("output PNGs are never deleted")
          && src.Contains("Make(\"Delete\", async () => await DeleteResultAsync(")
          && src.Contains("var delete = NativeUi.Button(\"Delete\", danger: true);"),
          "Delete on card and History through one path; record-only and clear-list stay honest");
    // Settings has its own Check for updates (2.0.1): the same
    // coordinator the launch check and About use, disabled while it
    // asks, the usual popup for a real update, plain words otherwise.
    Check(src.Contains("NativeUi.Button(\"Check for updates\")")
          && src.Contains("checkUpdates.Enabled = false;")
          && src.Contains("await _updates.CheckManuallyAsync()")
          && src.Contains("_updates.Prompt(release);")
          && src.Contains("You're up to date — PanGen {Logic.Version} is the latest release.")
          && src.Contains("GitHub could not be reached. Try again later."),
          "Settings Check for updates: same coordinator, plain answers, popup for a real update");
    // Saved prompts apply their words only (2.0.1): the record
    // still stores settings, but applying one never moves the
    // model, the size or anything else.  Rerun keeps full restore.
    Check(src.Contains("(_, prompt) => { _pendingRerun = null; ApplyPresetPrompt(prompt);")
          && src.Contains("private void ApplyPresetPrompt(string prompt)")
          && !src.Contains("ApplySettings(settings, prompt, legacy: true)")
          && src.Contains("ApplySettings(rerun.Settings.ToJson(), rerun.Prompt);"),
          "saved prompts change only the prompt text; History Rerun still restores settings");
    // Cancel stays clickable while a job runs (2.0.2): the
    // settings lock is per control and never covers the action
    // row.  Until this fix SetRunning disabled _leftScroll, and a
    // disabled container disables every child in WinForms -- the
    // Cancel button sat visible but muted and unclickable for the
    // whole run, the opposite of the lock's intent.  These pins
    // fail if anything ever disables an ancestor of the action
    // buttons again.
    Check(!src.Contains("_leftScroll.Enabled")
          && src.Contains("private void ApplyRunningLock()")
          && src.Contains("child == _cancel || child == _pauseButton")
          && src.Contains("|| child == _cancelAllButton) continue;")
          && src.Contains("_lockSnapshot[child] = child.Enabled;"),
          "running lock is per control: Cancel, Pause and Cancel all are never disabled by it");
    // Rerun (panhead2016, 2026-12-15: "Rerun just doesnt work"): decided
    // whole before History closes, applied after it, the prompt and
    // seed into the real controls, Generate named in the banner, and
    // the job's own result reported instead of silence.
    Check(src.Contains("NativeRerun.Normalize(entry)")
          && src.Contains("if (_rerunToApply is { } accepted)")
          && src.Contains("ApplySettings(rerun.Settings.ToJson(), rerun.Prompt);")
          && src.Contains("if (prompt != null) _prompt.Text = prompt;")
          && src.Contains("_seed.Text = s.Seed?.ToString(CultureInfo.InvariantCulture) ?? \"\";")
          && src.Contains("_go.Text = GenerateText();")
          && src.Contains("Generate {remaining} of {_batch.Count} photos")
          && src.Contains("_go.Enabled = _routeError == null && !_running && !_generateStarting;")
          && src.Contains("PickPhotos(append: false, single: true)")
          && src.Contains("NativeRerun.BatchWarning(_batch.Count,")
          && src.Contains("NativeRerun.BannerText(\"Rerun running…\",")
          && src.Contains("NativeRerun.FinishedText(finished.Rerun, finished.Summary,")
          && src.Contains("There is no history yet, so there is nothing to "),
          "rerun controls: prompt and seed filled, Generate sticky and named, picker, batch warning, running and finished messages");
    // PanGen 1.5: one version, everywhere, and no development-build
    // name in user-facing copy.  Metadata and deliverables pinned.
    Check(Logic.Version == "2.2.15" && Logic.DisplayName == "PanGen 2.2.15"
          && Logic.SetupFileName == "PanGen-Setup-2.2.15.exe"
          && csproj.Contains("<AssemblyVersion>2.2.15</AssemblyVersion>")
          && csproj.Contains("<FileVersion>2.2.15</FileVersion>")
          && csproj.Contains("<InformationalVersion>2.2.15</InformationalVersion>")
          && src.Contains("Text = Logic.AppName;")
          && src.Contains("Logic.AppName + \" Setup\"")
          && src.Contains("Version \" + Logic.Version")
          && src.Contains("\"Uninstall \" + Logic.DisplayName")
          && src.Contains("DisplayVersion\", Logic.Version")
          && !src.Contains("PanGen v8") && !src.Contains("v8 "),
          "PanGen 2.2.15 in window, Setup, uninstaller, Apps entry and exe metadata");
    Check(src.Contains("Panhead Industries. All rights reserved, and several lefts too.")
          && src.Contains("No pans were harmed.")
          && src.Contains("third-party models and software stay their owners'")
          && src.Contains("Qwen Research License, non-commercial use only")
          && src.Contains("FLUX.2 Klein 4B: Apache 2.0")
          && src.Contains("BiRefNet-general-lite: MIT")
          && src.Contains("new NativeChip(\"about\", \"About\")")
          && src.Contains("panhead2016 production")
          && src.Contains("panhead2016 does not own them")
          && !src.Contains("Made late at night for " + "Dal" + "ton")
          && !src.Contains("Dal" + "ton does not own them")
          && csproj.Contains("<Company>Panhead Industries</Company>"),
          "About tab: panhead2016 humour, no actual name, accurate licences");
    {
        string changelog = File.ReadAllText(Path.Combine(win!, "..", "CHANGELOG.md"));
        string notes = Logic.FormatPatchNotes(changelog);
        Check(csproj.Contains("EmbeddedResource Include=\"../CHANGELOG.md\" LogicalName=\"CHANGELOG.md\"")
              && src.Contains("new NativeChip(\"patch-notes\", \"Patch notes\")")
              && src.Contains("GetManifestResourceStream(\"CHANGELOG.md\")")
              && notes.Contains("0.1 — THE FIRST LOCAL WALLPAPER GENERATOR")
              && notes.Contains("0.24 — STAGED EXTREME OUTPAINTING")
              && notes.Contains("1.0 — THE FIRST NUMBERED RELEASE")
              && notes.Contains("1.1 — TRAINING PROMPT TAKES THE WHEEL")
              && notes.Contains("1.2 — CHOOSE YOUR OUTPUT FOLDER")
              && notes.Contains("1.3 — JUST THE LOGO")
              && notes.Contains("1.4 — THE BAR STOPS WHEN THE JOB DOES")
              && notes.Contains("1.5 — PANGEN CHECKS GITHUB ITSELF")
              && notes.Contains("1.5.1 — SETUP REMEMBERS WHERE IT LIVES")
              && changelog.Contains("1.4 will not pop up for 1.5") && !notes.Contains("**")
              && !changelog.Contains("Dal"+"ton") && !changelog.Contains("Gro"+"ves"),
              "Patch notes tab embeds the one changelog, 0.1 through 1.6, clean text, no actual name");
    }
    Check(src.Contains("_jobGate.Begin()") && src.Contains("_jobGate.Finish()")
          && src.Contains("RenderTerminal(\"error\", e.Message, last)")
          && src.Contains("RenderTerminal(\"stopped\", stopped, last)")
          && src.Contains("downloadStatus == \"running\"")
          && src.Contains("bool spin = indeterminate && !done && !failed;"),
          "1.4: generation gate, terminal endings, downloads stripe only while running");
    // 1.5 updater, the WinForms half the Linux tests cannot run:
    // after the window is usable and never awaited, a native popup
    // with the three choices, the same busy judge as closing, the
    // exact handoff arguments, and no server backdoor anywhere.
    Check(src.Contains("_ = _updates.CheckOnStartupAsync();")
          && src.Contains("class UpdateDialog : Form")
          && src.Contains("\"Update now\"") && src.Contains("\"Later\"")
          && src.Contains("\"Skip this version\"") && src.Contains("\"Full release notes\"")
          && src.Contains("\"Check for updates\"")
          && src.Contains("Check for updates when PanGen opens")
          && src.Contains("You're up to date")
          && src.Contains("RunningWorkAsync(closing: false)")
          && src.Contains("RunningWorkAsync(closing: true)")
          && src.Contains("class UpdateSetupForm : Form")
          && src.Contains("\"--wait-pid\"") && src.Contains("\"--update\"")
          && src.Contains("RefreshUninstallRegistration")
          && src.Contains("api.github.com/repos/")
          && !src.Contains("PANGEN_UPDATE") && !src.Contains("GetEnvironmentVariable(\"PAN")
          && !src.Contains("Dal" + "ton " + "Gro" + "ves"),
          "1.5 updater: background check, native popup, busy judge, Setup handoff, no token or backdoor");
    // The updater itself still carries no credential anywhere; since
    // 2.1.2 the one legitimate Authorization in the app is the Hugging
    // Face token, and it lives only in the model downloader.
    {
        string updaterSrc = File.ReadAllText(Path.Combine(win!, "UpdateLogic.cs"))
            + File.ReadAllText(Path.Combine(win!, "UpdateDialog.cs"));
        var authFiles = Directory.GetFiles(win!, "*.cs")
            .Where(f => File.ReadAllText(f).Contains("Authorization"))
            .Select(f => Path.GetFileName(f)).OrderBy(n => n).ToList();
        Check(!updaterSrc.Contains("Authorization")
              && authFiles.SequenceEqual(new[] { "Downloads.cs" }),
              "updater carries no token; the only Authorization in the app is the HF token in Downloads.cs");
    }
    Check(src.Contains("if (_running || _generateStarting) return;")
          && src.Contains("MutationBlock")
          && src.Contains("Local\\PanGenSetup")
          && src.Contains("NativeJobLookup.Transient")
          && src.Contains("Pause after this photo")
          && src.Contains("7680 × 2160 (exact ultrawide)")
          && src.Contains("Image(); Sizes(); PlacementSection(); Prompt(); Options();")
          && src.Contains("RefreshPendingRerunBanner")
          && src.Contains("ui-state.json")
          && src.Contains("Clipboard.ContainsText()"),
          "release guards: double Generate, running mutations, one Setup, transient resume, pause, E1 panel order");
    Check(src.Contains("_outputFolderButton")
          && src.Contains("ShowOutputFolderDialog")
          && src.Contains("FolderBrowserDialog")
          && src.Contains("\"/output-folder\"")
          && src.Contains("Reset to default")
          && src.Contains("NativeJson.Str(result, \"output_dir\")")
          && src.Contains("NativeJson.Str(entry, \"output_dir\")")
          && src.Contains("A custom output folder you chose in PanGen is never deleted")
          && NativeOutputFolder.Shorten(@"D:\\a very long folder name\\another long folder\\PanGen images here please", 40).Length <= 41
          && NativeOutputFolder.Note(false, null).Contains("never moves or deletes old images")
          && NativeOutputFolder.Note(false, "Missing.").Contains("will not quietly write somewhere else")
          && NativeOutputFolder.ResultFolder(@"E:\\recorded", @"D:\\current", @"C:\\PanGen") == @"E:\\recorded"
          && NativeOutputFolder.ResultFolder(null, @"D:\\current", @"C:\\PanGen") == @"D:\\current",
          "1.2 output folder: visible control, picker, recorded folders, uninstaller safety, display logic");
    // Cut out a logo, the WinForms half the Linux tests cannot run:
    // a 2x2 Edit grid with the mode second, an optional box, the
    // trim tick and caveat in the main flow, Advanced knobs that
    // apply and none that do not, and a card that keeps the opaque
    // intermediate beside the transparent final.
    Check(src.Contains("(\"logo\", \"Cut out a logo\", \"Transparent PNG, one go\")")
          && src.Contains("modes as 2x2 cards")
          && !src.Contains("Grid(_editModeButtons, 3,")
          && src.Contains("Extra instructions (optional)")
          && src.Contains("Leave blank, or add anything specific…")
          && src.Contains("NativeUi.Check(\"Trim empty transparent margins\")")
          && src.Contains("{stage1} isolates the logo, then PanGen removes the background. {stage1} redraws the whole frame, so proofread spelling and colours.")
          && src.Contains("else if (editMode == \"logo\") { Prompt(); Logo(); }")
          && src.Contains("((ResponsiveCheckBox)_trimLogo).FitHeight();"),
          "Cut out a logo: edit-mode row, optional instructions, trim tick and caveat measured in the main flow");
    Check(src.Contains("kind is \"edit\" or \"create\" or \"extend\" or \"mask_edit\" or \"logo\"")
          && src.Contains("if (kind is \"edit\" or \"create\") checks.Add(_transparent);")
          && src.Contains("EditModelContext() != null")
          && src.Contains("Cut out a logo  ·  transparent PNG  ·  ")
          && src.Contains("NativeTasks.RequiresPrompt(routeKind)")
          && src.Contains("RememberPrompt();")
          && src.Contains("RestorePrompt(\"edit\", button.Key);"),
          "logo Advanced: candidates/seed/resolution in, companion out; displayed route is the executed one; blank box generates");
    Check(src.Contains("Make(NativeEditModel.IntermediateLabel(result) + \"…\", () => SaveCopyAsync(intermediate));")
          && src.Contains("Make(\"Upscale\", () => UpscaleChoiceAsync(file,")
          && src.Contains("NativeDelete.DeletedNames(answer, file)")
          && src.Contains("g.DrawImage(_before, Contained(_before))")
          && src.Contains("\"All results\", \"Wallpaper\", \"Edited\", \"Cut out a logo\", \"Created\"")
          && src.Contains("3 => \"logo\"")
          && src.Contains("Cut out a logo: Edit, then Cut out a logo.")
          && src.Contains("proofread the result letter by letter at zoom"),
          "logo card, compare, History filter and Help: intermediate kept, no stretched before, drift caveat");
    Check(src.Contains("class PanPromptHost") && src.Contains("Put(_promptHost,")
          && src.Contains("_box.BorderStyle = BorderStyle.None;"),
          "the prompt is a real TextBox in a rounded padded host, not a square frame");
    Check(src.Contains("class PanCompleteBanner") && src.Contains("class PanTileMenu")
          && src.Contains("ShowTileMenu") && src.Contains("ShowFullSize")
          && src.Contains("ShowComplete") && src.Contains("PanTaskbar.Sizzle()")
          && !src.Contains("_detailPanel") && !src.Contains("ContextMenuStrip")
          && !src.Contains("(139, 92, 246)")
          && src.Contains("(217, 142, 50)") && src.Contains("\"Show logs\"")
          && src.Contains("if (!cancelled) { _logsShown = true;"),
          "2.0 F1b+G1: tile buttons/menu/banner/sizzle, no inspector or right-click, cast iron + amber, Setup logs hidden");
}

// The native window's WinForms-free logic (NativeLogicTests.cs).
NativeLogicTests.Run(Check);

// The 1.5 updater against an in-process fake GitHub (UpdateTests.cs).
await UpdateTests.RunAsync(Check);

// 1.5.1: Setup finds the existing install (InstallDetectionTests.cs).
InstallDetectionTests.Run(Check);
AutoDescribe270Tests.Run(Check);
EmptyPrompt225Tests.Run(Check);
PaintOverlap226Tests.Run(Check);
Panel227Tests.Run(Check);
LogoBlank228Tests.Run(Check);
LogoLocate229Tests.Run(Check);
LogoLockup2210Tests.Run(Check);
LogoComplete2211Tests.Run(Check);
LogoHardfail2212Tests.Run(Check);
LogoDefringe2213Tests.Run(Check);
LogoSolidify2214Tests.Run(Check);
SinglePass2215Tests.Run(Check);
QwenEditTests.Run(Check);
Upscale161Tests.Run(Check);
Restore162Tests.Run(Check);

Console.WriteLine($"\n{passed} checks passed.");
return 0;

sealed class FakeServer : HttpMessageHandler
{
    private readonly byte[] _data;
    private readonly bool _honourRange;
    private readonly object _lock = new();
    private int _activeGets;
    public bool SawGet;
    public long? RangeFrom;
    public string? ETag;
    public bool HideHeadLength;
    public bool OmitRangeTotal;   // Content-Range: bytes a-b/*
    public int GetDelayMs;        // makes concurrent connections overlap
    public Func<HttpRequestMessage, int, HttpResponseMessage?>? InterceptGet; // request, 1-based GET number
    public List<(long? From, long? To)> GetRanges = new();
    public List<string?> Authorizations = new();
    public int GetCount;
    public int MaxActiveGets;
    public FakeServer(byte[] data, bool honourRange) { _data = data; _honourRange = honourRange; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        lock (_lock) Authorizations.Add(req.Headers.Authorization?.ToString());
        if (req.Method == HttpMethod.Head)
        {
            var h = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
            if (HideHeadLength) h.Content.Headers.ContentLength = null;
            else h.Content.Headers.ContentLength = _data.Length;
            if (ETag != null) h.Headers.TryAddWithoutValidation("ETag", ETag);
            return h;
        }
        var range = req.Headers.Range?.Ranges.FirstOrDefault();
        int number;
        lock (_lock)
        {
            SawGet = true;
            RangeFrom = range?.From;
            GetRanges.Add((range?.From, range?.To));
            number = ++GetCount;
            MaxActiveGets = Math.Max(MaxActiveGets, ++_activeGets);
        }
        try
        {
            if (GetDelayMs > 0) await Task.Delay(GetDelayMs, ct);
            if (InterceptGet?.Invoke(req, number) is HttpResponseMessage intercepted) return intercepted;
            if (_honourRange && range?.From is long from)
            {
                long to = range.To ?? _data.Length - 1;
                var r = new HttpResponseMessage(HttpStatusCode.PartialContent)
                    { Content = new ByteArrayContent(_data[(int)from..(int)(to + 1)]) };
                r.Content.Headers.ContentRange = OmitRangeTotal
                    ? new ContentRangeHeaderValue(from, to)
                    : new ContentRangeHeaderValue(from, to, _data.Length);
                return r;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_data) };
        }
        finally { lock (_lock) _activeGets--; }
    }
}
