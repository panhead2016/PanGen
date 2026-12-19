using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Text.Json;
using System.Threading.Tasks;

namespace LocalGenerator;

public sealed class DownloadItem
{
    public required string Url;
    public required string Destination;
    public long MinimumBytes = 1_000_000;
    public long RemoteBytes;          // 0 when the server will not say
    public string? ETag;              // raw HEAD ETag header, when the server sends one
    public long DoneBytes;            // local bytes present right now
    public string Name => Path.GetFileName(Destination);
    public long Expected => RemoteBytes > 0 ? RemoteBytes : Math.Max(MinimumBytes, DoneBytes);
}

public static class Catalog
{
    public const string ComfyUrl =
        "https://github.com/Comfy-Org/ComfyUI/releases/latest/download/ComfyUI_windows_portable_nvidia.7z";
    public const string GgufNodeUrl =
        "https://github.com/city96/ComfyUI-GGUF/archive/refs/heads/main.zip";
    public const string FluxLicenceUrl = "https://huggingface.co/black-forest-labs/FLUX.1-Fill-dev";
    public const string Klein9BLicenceUrl = "https://huggingface.co/black-forest-labs/FLUX.2-klein-9B";
    public const string Krea2LicenceUrl = "https://huggingface.co/krea/Krea-2-Turbo";
    public const string IdeogramLicenceUrl = "https://huggingface.co/ideogram-ai/Ideogram-4.6-dev-Comfy";

    // The generative packs' URLs and destinations are exactly those in
    // install.ps1, so a folder set up by either installer is recognised by
    // the other and partial downloads resume instead of starting over. The
    // upscale / background-removal add-ons exist only here for now.
    public static List<DownloadItem> ModelsFor(IEnumerable<Pack> packs, string comfyDir)
    {
        var set = packs.ToHashSet();
        string M(params string[] p) => Path.Combine(new[] { comfyDir, "models" }.Concat(p).ToArray());
        var items = new List<DownloadItem>();
        // One destination once, however many packs share it (the
        // Qwen trio above all).
        void Add(string url, string dest, long min)
        {
            if (items.All(i => !string.Equals(i.Destination, dest,
                    StringComparison.OrdinalIgnoreCase)))
                items.Add(new DownloadItem { Url = url, Destination = dest, MinimumBytes = min });
        }

        foreach (var (pack, file, min) in new[]
        {
            (Pack.FillQ6, "flux1-fill-dev-Q6_K.gguf", 9_000_000_000L),
            (Pack.FillQ8, "flux1-fill-dev-Q8_0.gguf", 11_500_000_000L),
            (Pack.FillQ3, "flux1-fill-dev-Q3_K_S.gguf", 4_800_000_000L),
        })
            if (set.Contains(pack))
                Add($"https://huggingface.co/YarvixPA/FLUX.1-Fill-dev-GGUF/resolve/main/{file}",
                    M("unet", file), min);

        if (set.Any(Logic.IsFill))
        {
            Add("https://huggingface.co/comfyanonymous/flux_text_encoders/resolve/main/t5xxl_fp8_e4m3fn_scaled.safetensors",
                M("text_encoders", "t5xxl_fp8_e4m3fn_scaled.safetensors"), 4_500_000_000L);
            Add("https://huggingface.co/comfyanonymous/flux_text_encoders/resolve/main/clip_l.safetensors",
                M("text_encoders", "clip_l.safetensors"), 200_000_000L);
            Add("https://huggingface.co/Comfy-Org/Lumina_Image_2.0_Repackaged/resolve/main/split_files/vae/ae.safetensors",
                M("vae", "ae.safetensors"), 300_000_000L);
        }
        if (set.Contains(Pack.Klein))
        {
            Add("https://huggingface.co/black-forest-labs/FLUX.2-klein-4b-fp8/resolve/main/flux-2-klein-4b-fp8.safetensors",
                M("diffusion_models", "flux-2-klein-4b-fp8.safetensors"), 3_800_000_000L);
            Add("https://huggingface.co/Comfy-Org/vae-text-encorder-for-flux-klein-4b/resolve/main/split_files/text_encoders/qwen_3_4b.safetensors",
                M("text_encoders", "qwen_3_4b.safetensors"), 7_500_000_000L);
            Add("https://huggingface.co/Comfy-Org/vae-text-encorder-for-flux-klein-4b/resolve/main/split_files/vae/flux2-vae.safetensors",
                M("vae", "flux2-vae.safetensors"), 300_000_000L);
        }
        if (set.Contains(Pack.Klein9B))
        {
            // The Wallpaper engine pack (2.2.0): BFL's gated fp8
            // model (the licence box in Setup covers the terms),
            // Comfy-Org's encoder repackaging, and the same FLUX.2
            // VAE destination the Klein 4B pack fills -- Add keeps
            // one destination once, so the VAE downloads once.
            Add("https://huggingface.co/black-forest-labs/FLUX.2-klein-9b-fp8/resolve/main/flux-2-klein-9b-fp8.safetensors",
                M("diffusion_models", "flux-2-klein-9b-fp8.safetensors"), 9_000_000_000L);
            Add("https://huggingface.co/Comfy-Org/Flux-2-Klein-9B/resolve/main/split_files/text_encoders/qwen_3_8b_fp8mixed.safetensors",
                M("text_encoders", "qwen_3_8b_fp8mixed.safetensors"), 8_200_000_000L);
            Add("https://huggingface.co/Comfy-Org/Flux-2-Klein-9B/resolve/main/split_files/vae/flux2-vae.safetensors",
                M("vae", "flux2-vae.safetensors"), 300_000_000L);
        }
        if (set.Contains(Pack.Krea2))
        {
            // The Wallpaper engine pack (2.3.0): Krea 2 Turbo int8
            // + Qwen3-VL encoder + the pack's own Qwen Image VAE
            // (not byte-identical to the Qwen pack's VAE) + the
            // community outpaint LoRA, all from Comfy-Org's
            // repackaging and the LoRA author's repo.
            Add("https://huggingface.co/Comfy-Org/Krea-2/resolve/main/diffusion_models/krea2_turbo_int8_convrot.safetensors",
                M("diffusion_models", "krea2_turbo_int8_convrot.safetensors"), 13_000_000_000L);
            Add("https://huggingface.co/Comfy-Org/Krea-2/resolve/main/text_encoders/qwen3vl_4b_fp8_scaled.safetensors",
                M("text_encoders", "qwen3vl_4b_fp8_scaled.safetensors"), 5_000_000_000L);
            Add("https://huggingface.co/Comfy-Org/Krea-2/resolve/main/vae/qwen_image_vae.safetensors",
                M("vae", "qwen_image_vae.safetensors"), 240_000_000L);
            Add("https://huggingface.co/yijunwang2/krea2-outpaint/resolve/main/krea2_outpaint_rank32.safetensors",
                M("loras", "krea2_outpaint_rank32.safetensors"), 200_000_000L);
        }
        if (set.Contains(Pack.Ideogram))
        {
            // The Wallpaper engine pack (2.5.0): Ideogram's gated
            // int8 backbone + Magic Prompt LoRA, Comfy-Org's
            // Qwen3-VL encoder (same destination the Qwen packs
            // fill) and the shared FLUX.2 VAE.
            Add("https://huggingface.co/ideogram-ai/Ideogram-4.6-dev-Comfy/resolve/main/diffusion_models/ideogram_4.6_int8_convrot.safetensors",
                M("diffusion_models", "ideogram_4.6_int8_convrot.safetensors"), 9_100_000_000L);
            Add("https://huggingface.co/Comfy-Org/Qwen3-VL/resolve/main/text_encoders/qwen3vl_8b_int8_convrot.safetensors",
                M("text_encoders", "qwen3vl_8b_int8_convrot.safetensors"), 8_800_000_000L);
            Add("https://huggingface.co/ideogram-ai/Ideogram-4.6-dev-Comfy/resolve/main/loras/qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16.safetensors",
                M("loras", "qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16.safetensors"), 800_000_000L);
            Add("https://huggingface.co/Comfy-Org/flux2-dev/resolve/main/split_files/vae/flux2-vae.safetensors",
                M("vae", "flux2-vae.safetensors"), 300_000_000L);
        }
        if (set.Contains(Pack.IdeogramGgufQ6) || set.Contains(Pack.IdeogramGgufQ4))
        {
            // The Ideogram GGUF packs (2.7.2) share the INT8 pack's
            // encoder, Magic Prompt LoRA and VAE destinations, so
            // Add keeps one copy of each however the packs combine.
            // Only the backbone differs: molbal's ungated GGUF in
            // the unet folder, where the ComfyUI-GGUF fork's
            // Dynamic VRAM loader looks for it.
            Add("https://huggingface.co/Comfy-Org/Qwen3-VL/resolve/main/text_encoders/qwen3vl_8b_int8_convrot.safetensors",
                M("text_encoders", "qwen3vl_8b_int8_convrot.safetensors"), 8_800_000_000L);
            Add("https://huggingface.co/ideogram-ai/Ideogram-4.6-dev-Comfy/resolve/main/loras/qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16.safetensors",
                M("loras", "qwen3vl_8b_ideogram_4.6_magic_prompt_lora_bf16.safetensors"), 800_000_000L);
            Add("https://huggingface.co/Comfy-Org/flux2-dev/resolve/main/split_files/vae/flux2-vae.safetensors",
                M("vae", "flux2-vae.safetensors"), 300_000_000L);
        }
        if (set.Contains(Pack.IdeogramGgufQ6))
            Add("https://huggingface.co/molbal/Ideogram-4.6-gguf/resolve/main/ideogram_4.6_dev-Q6_K.gguf",
                M("unet", "ideogram_4.6_dev-Q6_K.gguf"), 8_000_000_000L);
        if (set.Contains(Pack.IdeogramGgufQ4))
            Add("https://huggingface.co/molbal/Ideogram-4.6-gguf/resolve/main/ideogram_4.6_dev-Q4_K_M.gguf",
                M("unet", "ideogram_4.6_dev-Q4_K_M.gguf"), 6_600_000_000L);
        if (set.Contains(Pack.Moss))
        {
            // The Wallpaper engine pack (2.6.0): MOSS-Image-Base
            // int8 + encoder + small VAE (Comfy-Org repack), the
            // AnyPaint adapter and the 8-step DMD2 LoRA.  Apache
            // 2.0 throughout, no gate.
            Add("https://huggingface.co/Comfy-Org/MOSS-Image/resolve/main/diffusion_models/moss_image_base_int8_convrot.safetensors",
                M("diffusion_models", "moss_image_base_int8_convrot.safetensors"), 5_100_000_000L);
            Add("https://huggingface.co/Comfy-Org/MOSS-Image/resolve/main/text_encoders/qwen3.5_9b_int8_convrot.safetensors",
                M("text_encoders", "qwen3.5_9b_int8_convrot.safetensors"), 9_200_000_000L);
            Add("https://huggingface.co/Comfy-Org/MOSS-Image/resolve/main/vae/flux2-vae_small.safetensors",
                M("vae", "flux2-vae_small.safetensors"), 230_000_000L);
            Add("https://huggingface.co/yijunwang2/moss-anypaint/resolve/main/moss_anypaint_rank32.safetensors",
                M("loras", "moss_anypaint_rank32.safetensors"), 140_000_000L);
            Add("https://huggingface.co/lodestones/MOSS-Image-Base-8-steps-dmd/resolve/main/lora_dmd2.safetensors",
                M("loras", "lora_dmd2.safetensors"), 1_100_000_000L);
        }
        if (set.Any(Logic.IsQwen))
        {
            // The base trio both Qwen packs share; only the 16 GB
            // Outpaint pack adds the LoRAs below.
            Add("https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/text_encoders/qwen3vl_8b_int8_convrot.safetensors",
                M("text_encoders", "qwen3vl_8b_int8_convrot.safetensors"), 8_800_000_000L);
            Add("https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/diffusion_models/qwen_image_2.1_int8_convrot.safetensors",
                M("diffusion_models", "qwen_image_2.1_int8_convrot.safetensors"), 6_800_000_000L);
            Add("https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/vae/qwen_image_2.1_vae_bf16.safetensors",
                M("vae", "qwen_image_2.1_vae_bf16.safetensors"), 600_000_000L);
        }
        if (set.Contains(Pack.Qwen))
        {
            Add("https://huggingface.co/ausboss/Qwen-Image-2.1-Outpaint-LoRA/resolve/main/qwen-image-2.1-outpaint-v2.safetensors",
                M("loras", "qwen-image-2.1-outpaint-v2.safetensors"), 140_000_000L);
            // The v1 big zoom-out test LoRA, same ausboss repo and
            // same Qwen Research License as v2 above, so it rides in
            // this one 16 GB pack behind the one licence tick.  URL
            // is the v2 pattern with the v1 file name (~159 MB).
            Add("https://huggingface.co/ausboss/Qwen-Image-2.1-Outpaint-LoRA/resolve/main/qwen-image-2.1-outpaint.safetensors",
                M("loras", "qwen-image-2.1-outpaint.safetensors"), 140_000_000L);
        }
        if (set.Contains(Pack.Upscale))
        {
            // ComfyUI's built-in upscale_models folder. RealESRGAN_x4plus
            // is BSD-3-Clause (67,040,989 bytes); 4x_foolhardy_Remacri is
            // CC BY-NC-SA 4.0, personal/non-commercial (67,025,055 bytes),
            // which is why this pack carries a licence tick.
            Add("https://github.com/xinntao/Real-ESRGAN/releases/download/v0.1.0/RealESRGAN_x4plus.pth",
                M("upscale_models", "RealESRGAN_x4plus.pth"), 60_000_000L);
            Add("https://huggingface.co/FacehugmanIII/4x_foolhardy_Remacri/resolve/main/4x_foolhardy_Remacri.pth?download=true",
                M("upscale_models", "4x_foolhardy_Remacri.pth"), 60_000_000L);
        }
        if (set.Contains(Pack.BackgroundRemoval))
        {
            // BiRefNet (MIT), run by the app itself through CPU onnxruntime
            // — not a ComfyUI node, so it gets its own folder under models.
            // The Python app looks in exactly this folder; keep them in sync.
            Add("https://github.com/danielgatis/rembg/releases/download/v0.0.0/BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx",
                M("background_removal", "BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx"), 180_000_000L);
        }
        return items.OrderByDescending(i => i.MinimumBytes).ToList(); // largest first
    }
}

/// Resumable downloads with real byte progress. A file only counts as
/// already downloaded when it is exactly the server's size — a partial
/// 9 GB file would pass any minimum-size check.
///
/// Big files download in 64 MiB segments over several connections at
/// once, because a single stream from a CDN can crawl at ~20 Mbps on a
/// gigabit line while parallel segments saturate it. The on-disk format
/// is shared exactly with the Python app, so either program can resume
/// the other's download:
///
///   destination + ".lgdownload.json"  state (version, url,
///       remote_bytes, etag, prefix_bytes, segment_bytes,
///       assembled_segments)
///   destination + ".lgparts/000000.part" …  one file per segment
///
/// The destination itself only ever holds a contiguous prefix plus whole
/// assembled segments — never preallocated, never holes — so even if the
/// state file is lost, what is on disk is still a valid prefix to resume
/// from. A part file's length is the truth for its segment: the state
/// never claims bytes that were not written and fsynced first.
/// The Settings auto-describe toggle's app-data copy (2.7.0).
/// The window owns the choice (it also lives in ui-state); the
/// Python backend owns the captioning, so it reads this file at
/// job time: {"auto_describe": false}.  Absent means the default,
/// on -- the backend reads it the same way.
public static class AutoDescribeStore
{
    public static string PathFor(string root) =>
        Path.Combine(root, "app-data", "auto-describe.json");

    public static bool Load(string root)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(PathFor(root)));
            if (doc.RootElement.TryGetProperty("auto_describe", out var v)
                && (v.ValueKind == JsonValueKind.True
                    || v.ValueKind == JsonValueKind.False))
                return v.GetBoolean();
            return true;
        }
        catch { return true; }
    }

    public static void Save(string root, bool enabled)
    {
        string path = PathFor(root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp,
            "{\"auto_describe\": " + (enabled ? "true" : "false") + "}");
        File.Move(tmp, path, true);
    }
}

public sealed class Downloader
{
    private readonly HttpClient Http;
    private readonly Action<string> _log;
    private readonly Action<long, long, string> _progress; // done, total, detail
    private readonly long _segmentBytes;
    private readonly long _segmentedThresholdBytes;
    private readonly int _maxConnections;
    private readonly Func<int, TimeSpan, TimeSpan>? _retryDelay;
    private readonly string? _hfToken;
    private List<DownloadItem> _batch = new();
    private readonly Dictionary<DownloadItem, SegmentState> _segmented = new();
    private readonly object _reportLock = new();
    private long _lastReport;

    // segmentBytes / threshold / connections / retryDelay are injectable
    // only so the tests can use small segments and no real backoff; the
    // program always gets the production defaults. 12 connections across
    // the whole batch (one file gets all 12, four model files share them)
    // saturates per-stream CDN throttling on gigabit without hammering
    // Hugging Face / GitHub or the PC.
    public Downloader(Action<string> log, Action<long, long, string> progress,
                      HttpMessageHandler? handler = null,
                      long segmentBytes = 64L * 1024 * 1024,
                      long? segmentedThresholdBytes = null,
                      int maxConnections = 12,
                      Func<int, TimeSpan, TimeSpan>? retryDelay = null,
                      string? hfToken = null)
    {
        _log = log; _progress = progress;
        _hfToken = string.IsNullOrWhiteSpace(hfToken) ? null : hfToken.Trim();
        _segmentBytes = segmentBytes > 0 ? segmentBytes
            : throw new ArgumentOutOfRangeException(nameof(segmentBytes));
        _segmentedThresholdBytes = segmentedThresholdBytes ?? _segmentBytes;
        if (_segmentedThresholdBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(segmentedThresholdBytes));
        _maxConnections = Math.Max(1, maxConnections);
        _retryDelay = retryDelay;
        // handler is only ever passed by the tests (an in-process fake
        // server); the program always gets a real redirect-following client.
        // Requests stay HTTP/1.1 (the default) so segments really are
        // separate connections, not one multiplexed HTTP/2 stream.
        Http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxConnectionsPerServer = _maxConnections,
        })
        { Timeout = Timeout.InfiniteTimeSpan }; // big files; per-read stalls surface as IO errors
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("PanGen-Setup/" + Logic.Version);
    }

    private void Report(string detail, bool force = false)
    {
        // Called from every segment thread at once: the throttle, the sums
        // and the callback stay under one lock so progress can never be
        // reported out of order or from a torn byte count.
        lock (_reportLock)
        {
            var now = Environment.TickCount64;
            if (!force && now - _lastReport < 250) return;
            _lastReport = now;
            long done = 0, total = 0;
            foreach (var i in _batch)
            {
                long d = Interlocked.Read(ref i.DoneBytes);
                long expected = i.RemoteBytes > 0 ? i.RemoteBytes : Math.Max(i.MinimumBytes, d);
                done += Math.Min(d, expected);
                total += expected;
            }
            _progress(done, Math.Max(1, total), detail);
        }
    }

    public async Task DownloadManyAsync(List<DownloadItem> items, int maxConcurrent, CancellationToken ct)
    {
        _batch = items;
        _segmented.Clear();
        foreach (var i in items)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(i.Destination)!);
            i.DoneBytes = Length(i.Destination);
        }
        await Task.WhenAll(items.Select(i => HeadAsync(i, ct)));
        var todo = new List<DownloadItem>();
        foreach (var i in items)
        {
            // Prepare validates any segmented state first: a changed server
            // copy restarts that file, a crash mid-assembly is truncated
            // back to a segment boundary, and an exact-size file is only
            // skipped when no state file exists.
            var state = Prepare(i);
            if (state != null) _segmented[i] = state;
            if (state == null && i.RemoteBytes > 0 && i.DoneBytes == i.RemoteBytes)
                _log($"Already downloaded (exact size): {i.Name}");
            else todo.Add(i);
        }
        Report(todo.Count == 0 ? "Everything already downloaded." : "Downloading…", force: true);
        using var gate = new SemaphoreSlim(maxConcurrent);
        // One connection budget for the whole batch: ComfyUI alone gets all
        // 12 segments at once, four model files share the same 12, and a
        // single-stream file takes one slot like any segment. HEAD requests
        // are tiny and already done, so they never take slots.
        using var connections = new SemaphoreSlim(_maxConnections);
        var failures = new List<string>();
        await Task.WhenAll(todo.Select(async i =>
        {
            await gate.WaitAsync(ct);
            try { await DownloadFileAsync(i, connections, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { lock (failures) failures.Add($"{i.Name}: {e.Message}"); _log($"FAILED: {i.Name} — {e.Message}"); }
            finally { gate.Release(); }
        }));
        Report("Downloads finished.", force: true);
        if (failures.Count > 0)
            throw new IOException("Some downloads failed:\n  " + string.Join("\n  ", failures) +
                "\n\nRun Setup again with the same choices — finished files are skipped and partials resume.");
    }

    private async Task HeadAsync(DownloadItem i, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, i.Url);
            Authorize(req, i.Url);
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.IsSuccessStatusCode)
            {
                i.RemoteBytes = resp.Content.Headers.ContentLength ?? 0;
                if (resp.Headers.TryGetValues("ETag", out var etags))
                    i.ETag = etags.FirstOrDefault(); // raw header value, quotes and all
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { i.RemoteBytes = 0; i.ETag = null; } // size unknown: never skip on a guess, GET will tell us
    }

    // ---- segmented state -------------------------------------------------

    private sealed class SegmentState
    {
        public required string Url;
        public long RemoteBytes;
        public string? ETag;
        public long PrefixBytes;
        public long SegmentBytes;
        public int AssembledSegments;
        public int SegmentCount => RemoteBytes <= PrefixBytes ? 0
            : (int)((RemoteBytes - PrefixBytes + SegmentBytes - 1) / SegmentBytes);
        public long SegmentStart(int s) => PrefixBytes + s * SegmentBytes;
        public long SegmentEnd(int s) => Math.Min(SegmentStart(s) + SegmentBytes, RemoteBytes);
        public long SegmentLength(int s) => SegmentEnd(s) - SegmentStart(s);
        // Destination length when exactly this many segments are assembled.
        public long Boundary(int assembled) => assembled == 0 ? PrefixBytes : SegmentEnd(assembled - 1);
    }

    // A network/server problem worth retrying (dropped connection, 429/5xx,
    // wrong byte range, early end). Local IO errors are never wrapped in
    // this, so a full disk surfaces plainly instead of retrying.
    private sealed class TransientDownloadException : Exception
    {
        public TimeSpan? RetryAfter { get; }
        public TransientDownloadException(string message, TimeSpan? retryAfter = null)
            : base(message) => RetryAfter = retryAfter;
    }

    private sealed class RangeUnsupportedException : Exception { }

    // Hugging Face refused a licence-gated file (401/403). Never
    // retried: retrying cannot change the answer, only accepting the
    // terms and adding a token (or placing the file by hand) can.
    private sealed class GatedDownloadException : Exception
    {
        public GatedDownloadException(string message) : base(message) { }
    }

    private static bool IsHfUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (string.Equals(uri.Host, "huggingface.co", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Host, "hf.co", StringComparison.OrdinalIgnoreCase));

    /// Attach the saved Hugging Face token, but only to huggingface.co
    /// requests: gated repos refuse anonymous downloads, and the token
    /// never goes anywhere else.
    private void Authorize(HttpRequestMessage req, string url)
    {
        if (_hfToken is { Length: > 0 } token && IsHfUrl(url))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private static GatedDownloadException GatedError(DownloadItem i, HttpStatusCode status) =>
        new($"{i.Name}: Hugging Face refused this file (HTTP {(int)status}) because it is " +
            "licence-gated, and PanGen is not signed in to Hugging Face. To download it here: " +
            "open the pack's official page, sign in to Hugging Face and accept the terms, then " +
            "paste a Hugging Face read token into Settings (Hugging Face token) in PanGen and " +
            $"run Setup again. Or download the file in your browser and put it at {i.Destination}.");

    private static string StatePath(DownloadItem i) => i.Destination + ".lgdownload.json";
    private static string PartsDir(DownloadItem i) => i.Destination + ".lgparts";
    private static string PartPath(DownloadItem i, int segment) =>
        Path.Combine(PartsDir(i), $"{segment:D6}.part");
    private static long Length(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    private static void DeleteStateAndParts(DownloadItem i)
    {
        File.Delete(StatePath(i));
        File.Delete(StatePath(i) + ".tmp"); // a crash mid-state-write can leave one
        if (Directory.Exists(PartsDir(i))) Directory.Delete(PartsDir(i), recursive: true);
    }

    private static void Truncate(string path, long length)
    {
        using var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        fs.SetLength(length);
        fs.Flush(flushToDisk: true);
    }

    private static void WriteState(DownloadItem i, SegmentState s)
    {
        // Temp file + replace, fsynced before the move: a crash leaves the
        // old state or the new state, never half of one. Keys and types are
        // the shared format with the Python app — do not rename them.
        var json = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
        {
            ["version"] = 1,
            ["url"] = s.Url,
            ["remote_bytes"] = s.RemoteBytes,
            ["etag"] = s.ETag,
            ["prefix_bytes"] = s.PrefixBytes,
            ["segment_bytes"] = s.SegmentBytes,
            ["assembled_segments"] = s.AssembledSegments,
        });
        string tmp = StatePath(i) + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(json);
            fs.WriteByte((byte)'\n');
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, StatePath(i), overwrite: true);
    }

    /// Decide how one file downloads, after HEAD. Returns the segmented
    /// state to continue/create, or null for the single-stream path (and
    /// for an exact-size file with no state, which the caller skips).
    private SegmentState? Prepare(DownloadItem i)
    {
        if (File.Exists(StatePath(i)) && LoadState(i) is SegmentState loaded)
            return loaded; // a valid state always continues segmented
        // No (usable) state. Parts without a state have no known prefix to
        // belong to, so they are never trusted.
        if (Directory.Exists(PartsDir(i))) Directory.Delete(PartsDir(i), recursive: true);
        long have = Length(i.Destination);
        i.DoneBytes = have;
        if (i.RemoteBytes > 0 && have > i.RemoteBytes)
            throw new IOException(
                $"{i.Name} on disk is larger than the server copy, so it cannot be resumed safely. " +
                $"Delete it and run Setup again:\n{i.Destination}");
        if (i.RemoteBytes <= 0 || have >= i.RemoteBytes
            || i.RemoteBytes - have < _segmentedThresholdBytes)
            return null; // small remainder or unknown size: single stream
        // The existing contiguous partial is the prefix; only the remainder
        // is segmented, so bytes already on disk are never fetched again.
        var state = new SegmentState
        {
            Url = i.Url, RemoteBytes = i.RemoteBytes, ETag = i.ETag,
            PrefixBytes = have, SegmentBytes = _segmentBytes, AssembledSegments = 0,
        };
        if (!File.Exists(i.Destination)) File.WriteAllBytes(i.Destination, Array.Empty<byte>());
        Directory.CreateDirectory(PartsDir(i));
        WriteState(i, state);
        return state;
    }

    /// Load and validate an existing state file. Null means the state was
    /// unusable and has been cleared away (corrupt: destination kept as a
    /// contiguous prefix; server copy changed: that file starts fresh).
    private SegmentState? LoadState(DownloadItem i)
    {
        SegmentState s;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(StatePath(i)));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new FormatException("not an object");
            long Num(string key) => root.TryGetProperty(key, out var v)
                && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)
                ? n : throw new FormatException(key);
            if (Num("version") != 1) throw new FormatException("version");
            if (!root.TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String)
                throw new FormatException("url");
            string? etag = null;
            if (root.TryGetProperty("etag", out var e))
            {
                if (e.ValueKind == JsonValueKind.String) etag = e.GetString();
                else if (e.ValueKind != JsonValueKind.Null) throw new FormatException("etag");
            }
            long assembled = Num("assembled_segments");
            if (assembled < 0 || assembled > int.MaxValue) throw new FormatException("assembled_segments");
            s = new SegmentState
            {
                Url = url.GetString()!, RemoteBytes = Num("remote_bytes"), ETag = etag,
                PrefixBytes = Num("prefix_bytes"), SegmentBytes = Num("segment_bytes"),
                AssembledSegments = (int)assembled,
            };
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            // The destination is still prefix + whole assembled segments (it
            // never has holes), so keeping it as a contiguous prefix is safe.
            _log($"{i.Name}: the download state file was unreadable, so the segments were discarded " +
                 "and the finished part of the file is kept.");
            DeleteStateAndParts(i);
            return null;
        }
        if (s.Url != i.Url
            || (i.RemoteBytes > 0 && i.RemoteBytes != s.RemoteBytes)
            || (s.ETag != null && i.ETag != null && s.ETag != i.ETag))
        {
            _log($"{i.Name}: the server copy changed since the partial download, so this file starts fresh.");
            DeleteStateAndParts(i);
            File.Delete(i.Destination);
            i.DoneBytes = 0;
            return null;
        }
        if (s.RemoteBytes <= 0 || s.PrefixBytes < 0 || s.PrefixBytes > s.RemoteBytes
            || s.SegmentBytes <= 0 || s.AssembledSegments > s.SegmentCount)
        {
            _log($"{i.Name}: the download state file made no sense, so the segments were discarded " +
                 "and the finished part of the file is kept.");
            DeleteStateAndParts(i);
            return null;
        }
        if (i.RemoteBytes <= 0) i.RemoteBytes = s.RemoteBytes; // HEAD would not say; the state knows

        // Crash safety. Assembly appends one segment, fsyncs, then rewrites
        // the state, so the destination can be longer than the state claims
        // (crash mid-append: truncate back to the boundary) but should never
        // be shorter. If it somehow is, assembled is recomputed down to the
        // last whole segment the file really contains and any partial tail
        // is truncated — segments past that are fetched again, never trusted.
        long dest = Length(i.Destination);
        long expected = s.Boundary(s.AssembledSegments);
        if (dest > expected)
        {
            Truncate(i.Destination, expected);
            _log($"{i.Name}: recovered from an interrupted download (trimmed an unfinished piece).");
        }
        else if (dest < expected)
        {
            if (dest < s.PrefixBytes)
            {
                // Even the prefix the segments were built on is gone; the
                // segments cannot be used, but what is left is a valid prefix.
                _log($"{i.Name}: part of the earlier download is missing, so the segments were discarded " +
                     "and what is on disk is kept.");
                DeleteStateAndParts(i);
                i.DoneBytes = dest;
                return null;
            }
            int k = s.AssembledSegments;
            while (k > 0 && s.Boundary(k) > dest) k--;
            if (dest != s.Boundary(k)) Truncate(i.Destination, s.Boundary(k));
            s.AssembledSegments = k;
            WriteState(i, s);
            _log($"{i.Name}: part of the earlier download is missing; resuming from the last whole segment.");
        }
        if (!File.Exists(i.Destination)) File.WriteAllBytes(i.Destination, Array.Empty<byte>());
        Directory.CreateDirectory(PartsDir(i));
        long done = s.Boundary(s.AssembledSegments);
        for (int seg = 0; seg < s.SegmentCount; seg++)
        {
            string part = PartPath(i, seg);
            if (seg < s.AssembledSegments) { File.Delete(part); continue; } // already in the file
            long len = Length(part);
            if (len > s.SegmentLength(seg)) File.Delete(part); // cannot be this segment; refetch
            else done += len;
        }
        i.DoneBytes = done;
        return s;
    }

    // ---- downloading ------------------------------------------------------

    private async Task DownloadFileAsync(DownloadItem i, SemaphoreSlim connections, CancellationToken ct)
    {
        if (!_segmented.TryGetValue(i, out var state)
            || !await DownloadSegmentedAsync(i, state, connections, ct))
            await DownloadSingleWithRetriesAsync(i, connections, ct);
        var local = Length(i.Destination);
        i.DoneBytes = local;
        if (i.RemoteBytes > 0 && local != i.RemoteBytes)
            throw new IOException($"size is {local} bytes, server says {i.RemoteBytes}");
        if (local < i.MinimumBytes)
            throw new IOException("file is suspiciously small, so it may be an error page");
        _log($"Finished: {i.Name} ({Logic.FormatSize(local)})");
        Report(i.Name, force: true);
    }

    private TimeSpan RetryDelay(int attempt, TimeSpan? retryAfter)
    {
        var suggested = TimeSpan.FromSeconds(attempt switch { 1 => 2, 2 => 5, _ => 10 });
        if (retryAfter is TimeSpan ra)
        {
            if (ra < TimeSpan.Zero) ra = TimeSpan.Zero;
            if (ra > TimeSpan.FromSeconds(120)) ra = TimeSpan.FromSeconds(120);
            if (ra > suggested) suggested = ra; // respect 429/503 Retry-After, capped
        }
        return _retryDelay?.Invoke(attempt, suggested) ?? suggested;
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage resp)
    {
        var ra = resp.Headers.RetryAfter;
        if (ra?.Delta is TimeSpan delta) return delta;
        if (ra?.Date is DateTimeOffset date) return date - DateTimeOffset.UtcNow;
        return null;
    }

    private static bool Retryable(HttpStatusCode status) =>
        status == HttpStatusCode.RequestTimeout || status == HttpStatusCode.TooManyRequests
        || (int)status >= 500;

    /// True when the file is complete; false when the server ignored Range
    /// (200 on a segment) and the caller should use the single-stream path.
    private async Task<bool> DownloadSegmentedAsync(
        DownloadItem i, SegmentState s, SemaphoreSlim connections, CancellationToken ct)
    {
        if (s.AssembledSegments < s.SegmentCount)
            _log($"{i.Name}: segmented download ({s.SegmentCount} segments, " +
                 $"{Logic.FormatSize(Interlocked.Read(ref i.DoneBytes))} already here).");
        using var file = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int rangeUnsupported = 0;
        var tasks = Enumerable.Range(s.AssembledSegments, s.SegmentCount - s.AssembledSegments)
            .Select(async seg =>
            {
                try { await DownloadSegmentWithRetriesAsync(i, s, seg, connections, file.Token); }
                catch (RangeUnsupportedException)
                {
                    // One 200 means Range is not honoured: stop the sibling
                    // segments before they write anything, then fall back.
                    if (Interlocked.Exchange(ref rangeUnsupported, 1) == 0) file.Cancel();
                }
            }).ToList();
        try { await Task.WhenAll(tasks); }
        catch (OperationCanceledException) when (rangeUnsupported != 0 && !ct.IsCancellationRequested)
        { /* siblings cancelled for the fallback, not by the user */ }
        if (rangeUnsupported != 0)
        {
            ct.ThrowIfCancellationRequested();
            _log($"{i.Name}: the server does not support segmented downloads, so this file " +
                 "downloads in one stream instead (what was already finished is kept).");
            DeleteStateAndParts(i);
            _segmented.Remove(i);
            i.DoneBytes = Length(i.Destination); // prefix + assembled; parts are gone
            return false;
        }
        await AssembleAsync(i, s, ct);
        return true;
    }

    private async Task DownloadSegmentWithRetriesAsync(
        DownloadItem i, SegmentState s, int seg, SemaphoreSlim connections, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            long have = Length(PartPath(i, seg));
            if (have == s.SegmentLength(seg)) return;
            if (have > s.SegmentLength(seg)) { File.Delete(PartPath(i, seg)); have = 0; }
            try
            {
                // The connection slot is held only for the request itself, so
                // a segment waiting out a backoff never blocks the others.
                await connections.WaitAsync(ct);
                try { await DownloadSegmentAttemptAsync(i, s, seg, have, ct); }
                finally { connections.Release(); }
                return;
            }
            catch (TransientDownloadException e)
            {
                if (attempt >= 4)
                    throw new IOException(
                        $"segment {seg + 1} of {s.SegmentCount} failed after 4 attempts: {e.Message}", e);
                var delay = RetryDelay(attempt, e.RetryAfter);
                _log($"{i.Name}: segment {seg + 1} of {s.SegmentCount}: {e.Message} — " +
                     $"retrying in {delay.TotalSeconds:0}s (attempt {attempt + 1} of 4).");
                await Task.Delay(delay, ct);
            }
        }
    }

    private async Task DownloadSegmentAttemptAsync(
        DownloadItem i, SegmentState s, int seg, long partBytes, CancellationToken ct)
    {
        long start = s.SegmentStart(seg) + partBytes;
        long end = s.SegmentEnd(seg) - 1;
        using var req = new HttpRequestMessage(HttpMethod.Get, i.Url);
        req.Headers.Range = new RangeHeaderValue(start, end);
        Authorize(req, i.Url);
        HttpResponseMessage resp;
        try { resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (Exception e) when (e is HttpRequestException or IOException)
        { throw new TransientDownloadException(e.Message); }
        using (resp)
        {
            if (resp.StatusCode == HttpStatusCode.OK) throw new RangeUnsupportedException();
            if ((resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                && IsHfUrl(i.Url))
                throw GatedError(i, resp.StatusCode);
            if (Retryable(resp.StatusCode))
                throw new TransientDownloadException(
                    $"server said {(int)resp.StatusCode} {resp.ReasonPhrase}", RetryAfter(resp));
            if (resp.StatusCode != HttpStatusCode.PartialContent)
                throw new IOException($"server said {(int)resp.StatusCode} {resp.ReasonPhrase}");
            // The bytes are only trusted when Content-Range is exactly what
            // was asked for (a "*" total is fine); anything else is not
            // written at all and the segment is retried.
            var range = resp.Content.Headers.ContentRange;
            if (range == null || !range.HasRange || range.Unit != "bytes"
                || range.From != start || range.To != end
                || (range.Length is long total && total != s.RemoteBytes)
                || (resp.Content.Headers.ContentLength is long len && len != end - start + 1))
                throw new TransientDownloadException("server sent the wrong byte range");

            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = new FileStream(PartPath(i, seg), FileMode.Append,
                FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
            long remaining = end - start + 1;
            var buf = new byte[1 << 20];
            while (remaining > 0)
            {
                int n;
                try { n = await src.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, remaining)), ct); }
                catch (Exception e) when (e is HttpRequestException or IOException)
                { throw new TransientDownloadException("connection dropped: " + e.Message); }
                if (n == 0) break;
                await dst.WriteAsync(buf.AsMemory(0, n), ct); // local IO (full disk) surfaces as-is
                remaining -= n;
                Interlocked.Add(ref i.DoneBytes, n);
                Report(i.Name);
            }
            await dst.FlushAsync(ct);
            dst.Flush(flushToDisk: true); // the part's length is the truth, so it must be durable
            if (remaining > 0)
                throw new TransientDownloadException("connection ended early");
        }
    }

    private async Task AssembleAsync(DownloadItem i, SegmentState s, CancellationToken ct)
    {
        for (int seg = s.AssembledSegments; seg < s.SegmentCount; seg++)
            if (Length(PartPath(i, seg)) != s.SegmentLength(seg))
                throw new IOException($"segment {seg + 1} of {s.SegmentCount} is incomplete, " +
                                      "so the file was not assembled");
        if (s.AssembledSegments < s.SegmentCount)
        {
            await using var dst = new FileStream(i.Destination, FileMode.Append,
                FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
            var buf = new byte[1 << 20];
            while (s.AssembledSegments < s.SegmentCount)
            {
                int seg = s.AssembledSegments;
                long copied = 0;
                await using (var part = new FileStream(PartPath(i, seg), FileMode.Open,
                                 FileAccess.Read, FileShare.None, 1 << 20, useAsync: true))
                {
                    int n;
                    while ((n = await part.ReadAsync(buf, ct)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        copied += n;
                    }
                }
                if (copied != s.SegmentLength(seg))
                    throw new IOException($"segment {seg + 1} of {s.SegmentCount} changed while assembling");
                // Order matters: bytes fsynced, then the state claims them,
                // then the part goes. A crash anywhere in between is trimmed
                // back to a segment boundary on the next run.
                await dst.FlushAsync(ct);
                dst.Flush(flushToDisk: true);
                s.AssembledSegments++;
                WriteState(i, s);
                File.Delete(PartPath(i, seg));
                Report(i.Name);
            }
        }
        long local = Length(i.Destination);
        if (local != s.RemoteBytes)
            throw new IOException($"size is {local} bytes, server says {s.RemoteBytes}");
        i.DoneBytes = s.RemoteBytes;
        DeleteStateAndParts(i);
        _segmented.Remove(i);
    }

    // ---- single stream (small files, unknown size, Range fallback) -------

    private async Task DownloadSingleWithRetriesAsync(
        DownloadItem i, SemaphoreSlim connections, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await connections.WaitAsync(ct);
                try { await DownloadOneAsync(i, ct); }
                finally { connections.Release(); }
                break;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) when (attempt < 4 && e is HttpRequestException or TransientDownloadException)
            {
                var delay = RetryDelay(attempt, (e as TransientDownloadException)?.RetryAfter);
                _log($"{i.Name}: {e.Message} — retrying in {delay.TotalSeconds:0}s (attempt {attempt + 1} of 4), resuming, not starting over.");
                await Task.Delay(delay, ct);
                i.DoneBytes = Length(i.Destination);
                if (i.RemoteBytes > 0 && i.DoneBytes == i.RemoteBytes) break;
            }
        }
    }

    private async Task DownloadOneAsync(DownloadItem i, CancellationToken ct)
    {
        long have = Length(i.Destination);
        using var req = new HttpRequestMessage(HttpMethod.Get, i.Url);
        if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
        Authorize(req, i.Url);
        HttpResponseMessage resp;
        try { resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (IOException e) { throw new TransientDownloadException(e.Message); }
        using var _resp = resp;

        if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && i.RemoteBytes > 0 && have == i.RemoteBytes)
            return; // already complete
        if ((resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            && IsHfUrl(i.Url))
            throw GatedError(i, resp.StatusCode);
        if (Retryable(resp.StatusCode))
            throw new TransientDownloadException(
                $"server said {(int)resp.StatusCode} {resp.ReasonPhrase}", RetryAfter(resp));
        resp.EnsureSuccessStatusCode();

        bool resumed = have > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
        if (have > 0 && !resumed)
            _log($"{i.Name}: server ignored the resume request, starting this file over.");
        else if (resumed)
            _log($"Resuming {i.Name} from {Logic.FormatSize(have)}");
        else
            _log($"Downloading {i.Name}");

        // The GET headers are the authority when HEAD would not say.
        if (resp.Content.Headers.ContentRange?.Length is long total) i.RemoteBytes = total;
        else if (!resumed && resp.Content.Headers.ContentLength is long len) i.RemoteBytes = len;

        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = new FileStream(i.Destination,
            resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
        i.DoneBytes = resumed ? have : 0;
        var buf = new byte[1 << 20];
        while (true)
        {
            int n;
            try { n = await src.ReadAsync(buf, ct); }
            catch (Exception e) when (e is HttpRequestException or IOException)
            { throw new TransientDownloadException("connection dropped: " + e.Message); }
            if (n == 0) break;
            await dst.WriteAsync(buf.AsMemory(0, n), ct); // local IO (full disk) surfaces as-is
            Interlocked.Add(ref i.DoneBytes, n);
            Report(i.Name);
        }
        await dst.FlushAsync(ct);
        dst.Flush(flushToDisk: true);
        if (i.RemoteBytes > 0 && Interlocked.Read(ref i.DoneBytes) != i.RemoteBytes)
            throw new TransientDownloadException("connection ended early");
    }
}

/// The Hugging Face read token, used only for the licence-gated
/// model packs (FLUX.2 Klein 9B, Ideogram 4.6): Hugging Face refuses
/// anonymous downloads from gated repos, so the in-app licence tick
/// alone could never fetch them before 2.6.1.  Stored only in
/// app-data beside update-settings.json -- never in git, logs,
/// presets or History -- and sent only as the Authorization header
/// on huggingface.co requests (see Downloader.Authorize).  The Python
/// backend reads the same file for the Models dialog's downloads, so
/// one paste in Settings covers both download paths.
public static class HfTokenStore
{
    public static string PathFor(string root) =>
        Path.Combine(root, "app-data", "hf-token.json");

    /// The saved token, or null when there is none: missing,
    /// unreadable, corrupt and blank all mean "no token", so a broken
    /// file just falls back to anonymous downloads instead of stopping
    /// PanGen opening.
    public static string? Load(string root)
    {
        try
        {
            string path = PathFor(root);
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (doc.RootElement.TryGetProperty("hf_token", out var token)
                && token.ValueKind == JsonValueKind.String
                && token.GetString() is string value
                && !string.IsNullOrWhiteSpace(value))
                return value.Trim();
            return null;
        }
        catch { return null; }
    }

    /// True when it landed.  Atomic (temp file, then move over), so a
    /// crash mid-save leaves the old token, never half a file.  A
    /// blank token clears the saved one.
    public static bool Save(string root, string? token)
    {
        try
        {
            string path = PathFor(root);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string json = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["hf_token"] = string.IsNullOrWhiteSpace(token) ? null : token.Trim(),
            }, new JsonSerializerOptions { WriteIndented = true });
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch { return false; }
    }
}
