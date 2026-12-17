using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using PanGenMac.Core;

namespace PanGenMac;

public sealed record MacInfo(string Chip, long RamBytes, string MacOsVersion, string Arch, bool IsMac)
{
    public Version? ParsedVersion => Version.TryParse(MacOsVersion, out var v) ? v : null;
    public bool AppleSilicon => Arch is "arm64" or "Arm64";
    public bool MacOsNewEnough => ParsedVersion is { } v && (v.Major > 26 || (v.Major == 26 && v.Minor >= 2));

    public string Summary => IsMac
        ? $"{Chip} · {(RamBytes > 0 ? $"{RamBytes / 1073741824.0:0} GB unified memory" : "memory unknown")} · macOS {MacOsVersion} · {Arch}"
        : $"Not a Mac ({RuntimeInformation.OSDescription}, {Arch}) — this is a development/QA run.";

    public string? Blocker
    {
        get
        {
            if (!IsMac) return "PanGen for Mac only generates on a Mac. The engine (mlx-serve) needs Apple Silicon and macOS 26.2 or later.";
            if (!AppleSilicon) return "This Mac is not Apple Silicon. mlx-serve has no Intel build, so generation cannot run here.";
            if (!MacOsNewEnough) return $"macOS {MacOsVersion} is too old: the pinned mlx-serve engine requires macOS 26.2 or later. Update macOS first; PanGen will not download gigabytes it cannot run.";
            return null;
        }
    }

    public static MacInfo Detect()
    {
        var arch = RuntimeInformation.ProcessArchitecture.ToString();
        if (!OperatingSystem.IsMacOS())
            return new MacInfo("unknown", 0, Environment.OSVersion.Version.ToString(), arch, false);
        var chip = Run("/usr/sbin/sysctl", "-n machdep.cpu.brand_string") ?? "Apple Silicon";
        var ram = long.TryParse(Run("/usr/sbin/sysctl", "-n hw.memsize"), out var r) ? r : 0;
        var version = Run("/usr/bin/sw_vers", "-productVersion") ?? Environment.OSVersion.Version.ToString();
        return new MacInfo(chip.Trim(), ram, version.Trim(), arch == "Arm64" ? "arm64" : arch, true);
    }

    public static string? Run(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args)
                { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
            if (p is null) return null;
            var outText = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return p.ExitCode == 0 ? outText.Trim() : null;
        }
        catch { return null; }
    }
}

public sealed class EngineException(string message, bool memory = false, bool gpuLost = false,
    bool loadRefusal = false) : Exception(message)
{
    /// Canvas/activation out-of-memory: a smaller (Safe) canvas may fit.
    public bool Memory { get; } = memory;
    public bool GpuLost { get; } = gpuLost;
    /// The engine refused to LOAD the model (resident-memory cap below
    /// the model's own size). Not a canvas problem: retrying smaller
    /// burns minutes on the same refusal, so callers must not.
    public bool LoadRefusal { get; } = loadRefusal;
}

/// Private loopback mlx-serve v26.12.4. One process, one resident model,
/// one image job at a time. JSON POST /v1/images/generations with SSE
/// progress for everything; cancellation is disconnect (there is no cancel
/// endpoint). No sampler/scheduler/denoise/cfg/mask fields exist in this API
/// and PanGen never sends them pretending otherwise.
public sealed class Engine : IDisposable
{
    private readonly MacInfo _mac = MacInfo.Detect();
    private Process? _process;
    private HttpClient? _http;
    private int _port;
    private string? _loadedModelId;
    private string? _loadedPath;

    public string EngineLogPath => Path.Combine(AppPaths.LogDir, "mlx-serve.log");
    public bool Running => _process is { HasExited: false };

    public static bool EngineInstalled => File.Exists(AppPaths.EngineBinary);
    public static bool QwenInstalled =>
        Catalog.Qwen.Files.All(f => Downloader.Installed(Path.Combine(AppPaths.QwenDir, f.Path), f)) &&
        Downloader.Installed(AppPaths.LoraPath, Catalog.Ausboss);
    public static bool KleinInstalled =>
        Catalog.Klein.Files.All(f => Downloader.Installed(Path.Combine(AppPaths.KleinDir, f.Path), f));

    public static void UnpackEngine(string tarball)
    {
        var dest = Path.Combine(AppPaths.DataDir, "Engine");
        Directory.CreateDirectory(dest);
        using var fs = File.OpenRead(tarball);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        TarFile.ExtractToDirectory(gz, dest, overwriteFiles: true);
        if (!File.Exists(AppPaths.EngineBinary))
            throw new InvalidOperationException(
                $"The engine archive unpacked but {Catalog.EngineDirName}/mlx-serve is not in it. See the log; nothing was run.");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(AppPaths.EngineBinary,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        // LICENSE, LICENSE-APACHE-2.0, NOTICE and lib/ stay exactly as shipped.
        Log.Write($"Engine unpacked to {AppPaths.EngineDir}; notices present: " +
                  string.Join(", ", new[] { "LICENSE", "LICENSE-APACHE-2.0", "NOTICE" }
                      .Select(n => $"{n}={File.Exists(Path.Combine(AppPaths.EngineDir, n))}")));
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public async Task EnsureStarted(Action<string> status, CancellationToken ct)
    {
        if (Running) return;
        if (!EngineInstalled)
            throw new EngineException("The mlx-serve engine is not downloaded yet. Open Setup and download it first.");
        AppPaths.Ensure();
        _port = FreePort();
        var psi = new ProcessStartInfo(AppPaths.EngineBinary)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppPaths.EngineDir,
        };
        foreach (var a in new[]
        {
            "--serve",
            "--model-dir", AppPaths.EngineModelDir,
            "--host", "127.0.0.1",
            "--port", _port.ToString(),
            "--strict-model-ids",
            "--max-resident-models", "1",
            // Explicit cap, always: the automatic low-memory cap on a
            // 16 GB Mac (11.84 GB) is below Qwen's own estimated size
            // (12.43 GB) and refused every load on a real Mac. See
            // EngineMemory for the per-RAM tiers and the arithmetic.
            "--max-resident-mem", EngineMemory.CapArgument(_mac.RamBytes),
            "--no-w8a8",
            "--no-plugins",
            "--log-level", "info",
            "--log-file", EngineLogPath,
        }) psi.ArgumentList.Add(a);
        var lowMem = EngineMemory.LowMemory(_mac.RamBytes);
        psi.Environment["MLXSERVE_LOWMEM"] = lowMem ? "1" : "0";
        Log.Write($"Starting mlx-serve {PanGenVersion.EngineVersion} on 127.0.0.1:{_port} " +
                  $"(MLXSERVE_LOWMEM={(lowMem ? "1" : "0")}, one resident model, " +
                  $"--max-resident-mem {EngineMemory.CapArgument(_mac.RamBytes)} " +
                  $"for {_mac.RamBytes / 1073741824.0:0.#} GiB RAM, strict IDs, no w8a8, no plugins)");
        status("Starting the mlx-serve engine…");
        _process = Process.Start(psi) ?? throw new EngineException("The engine process would not start.");
        _process.OutputDataReceived += (_, e) => { if (e.Data is not null) Log.Write("[engine] " + e.Data); };
        _process.ErrorDataReceived += (_, e) => { if (e.Data is not null) Log.Write("[engine stderr] " + e.Data); };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        _http?.Dispose();
        // Loopback must never go through a system/environment proxy.
        _http = new HttpClient(new HttpClientHandler { UseProxy = false })
            { Timeout = Timeout.InfiniteTimeSpan, BaseAddress = new Uri($"http://127.0.0.1:{_port}") };
        _loadedModelId = null; _loadedPath = null;

        var deadline = DateTimeOffset.Now.AddMinutes(3);
        string? lastHealthError = null;
        while (DateTimeOffset.Now < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (_process.HasExited)
                throw new EngineException(
                    $"The engine exited during startup (code {_process.ExitCode}). Last engine log lines:\n{Log.Tail(EngineLogPath, 12)}");
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var resp = await _http.GetAsync("/health", timeout.Token);
                var body = await resp.Content.ReadAsStringAsync(ct);
                if (resp.IsSuccessStatusCode) { Log.Write("Engine healthy."); return; }
                if (body.Contains("gpu context lost"))
                    throw new EngineException("The engine reports its GPU context is lost. PanGen stopped it; try again for a clean restart.", gpuLost: true);
                // Any other 503 (warming/loading) means not ready yet.
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (lastHealthError != ex.Message) { lastHealthError = ex.Message; Log.Write($"Engine health not ready: {ex.GetType().Name}: {ex.Message}"); }
                ct.ThrowIfCancellationRequested();
            }
            await Task.Delay(500, ct);
        }
        throw new EngineException(
            $"The engine did not become healthy in 3 minutes ({lastHealthError}). Last engine log lines:\n{Log.Tail(EngineLogPath, 12)}");
    }

    private async Task<JsonDocument> PostJson(string path, object body, CancellationToken ct)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await _http!.PostAsync(path, content, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw ErrorFrom(text, (int)resp.StatusCode, path);
        return JsonDocument.Parse(text);
    }

    internal static EngineException ErrorFrom(string body, int status, string what)
    {
        var message = body.Trim();
        var memory = false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.TryGetProperty("message", out var m)) message = m.GetString() ?? message;
                memory = (err.TryGetProperty("type", out var t) && t.GetString() == "out_of_memory") ||
                         (err.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String && c.GetString() == "out_of_memory");
            }
        }
        catch { /* keep the raw body */ }
        if (message.Length > 600) message = message[..600] + "…";
        var gpu = message.Contains("gpu context lost", StringComparison.OrdinalIgnoreCase);
        if (IsLoadRefusal(message))
            return new EngineException(LoadRefusalMessage(message), loadRefusal: true);
        return new EngineException($"The engine refused {what} (HTTP {status}): {message}", memory, gpu);
    }

    /// A load refusal is the resident-memory cap sitting below the
    /// model's own size — a configuration problem, never a canvas one.
    internal static bool IsLoadRefusal(string message) =>
        message.Contains("Refusing to load", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("--max-resident-mem", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("max_resident_mem", StringComparison.OrdinalIgnoreCase);

    internal static string LoadRefusalMessage(string engineMessage) =>
        "The engine refused to load the model: " + engineMessage.Trim() +
        " This is a memory-cap configuration problem, not your photo or the canvas size, " +
        "so PanGen did not retry at a smaller size — that would hit the same refusal. " +
        "Qwen needs a 16 GB Mac; on a smaller Mac use Klein (Best quality off) for Edit/Create. " +
        "If this Mac has 16 GB or more, this is a PanGen bug: send Models → Copy diagnostics.";

    public async Task<string> EnsureModel(string modelDir, string label, Action<string> status, CancellationToken ct)
    {
        if (_loadedPath == modelDir && _loadedModelId is not null) return _loadedModelId;
        if (_loadedModelId is not null)
        {
            status("Unloading the previous model (one resident model on 16 GB)…");
            try { using var _ = await PostJson("/v1/unload-model", new { model = _loadedModelId, if_idle = true }, ct); }
            catch (EngineException ex) { Log.Write($"Unload said: {ex.Message}"); }
            _loadedModelId = null; _loadedPath = null;
        }
        status($"Loading {label}… first load can take a while; no precise percentage exists for media loads.");
        Log.Write($"Loading model by absolute path: {modelDir}");
        using var doc = await PostJson("/v1/load-model", new { model = modelDir }, ct);
        _loadedModelId = doc.RootElement.GetProperty("model").GetProperty("id").GetString()
            ?? throw new EngineException("The engine loaded the model but returned no model id.");
        _loadedPath = modelDir;
        Log.Write($"Model ready, returned id: {_loadedModelId}");
        return _loadedModelId;
    }

    /// One image job, SSE progress. Cancelling the token disconnects the
    /// socket, which is the engine's only cancellation route.
    public async Task<RgbImage> Generate(Dictionary<string, object?> request, Size2 expected,
        Action<string, int, int> onStep, CancellationToken ct)
    {
        request["stream"] = true;
        Log.Write("Image request: " + JsonSerializer.Serialize(request
            .Where(kv => kv.Key != "image")
            .ToDictionary(kv => kv.Key, kv => kv.Value)) +
            (request.ContainsKey("image") ? " (+ base64 PNG reference)" : ""));
        using var content = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
        using var req = new HttpRequestMessage(HttpMethod.Post, "/v1/images/generations") { Content = content };
        HttpResponseMessage resp;
        try
        {
            resp = await _http!.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new EngineException($"The engine stopped answering: {ex.Message} Last engine log lines:\n{Log.Tail(EngineLogPath, 10)}");
        }
        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
                throw ErrorFrom(await resp.Content.ReadAsStringAsync(ct), (int)resp.StatusCode, "the image request");
            var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (!mediaType.Contains("event-stream"))
            {
                // Defensive: a plain JSON answer still has data[0].b64_json.
                var text = await resp.Content.ReadAsStringAsync(ct);
                return DecodeResult(ExtractB64(text), expected);
            }
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!line.StartsWith("data:")) continue;
                var json = line[5..].Trim();
                if (json.Length == 0 || json == "[DONE]") continue;
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
                switch (type)
                {
                    case "progress":
                        onStep(root.TryGetProperty("stage", out var s) ? s.GetString() ?? "Generating" : "Generating",
                               root.TryGetProperty("step", out var st) ? st.GetInt32() : 0,
                               root.TryGetProperty("total", out var tt) ? tt.GetInt32() : 0);
                        break;
                    case "complete":
                        LogLoRaLines();
                        return DecodeResult(root.GetProperty("data")[0].GetProperty("b64_json").GetString()!, expected);
                    case "error":
                        var message = root.TryGetProperty("message", out var m) ? m.GetString() : "unknown engine error";
                        if (message is not null && IsLoadRefusal(message))
                            throw new EngineException(LoadRefusalMessage(message), loadRefusal: true);
                        var memory = root.TryGetProperty("code", out var c) && c.GetString() == "out_of_memory";
                        throw new EngineException($"The engine failed the image job: {message}", memory,
                            (message ?? "").Contains("gpu context lost", StringComparison.OrdinalIgnoreCase));
                }
            }
            throw new EngineException(
                $"The engine closed the progress stream without a result. Last engine log lines:\n{Log.Tail(EngineLogPath, 10)}");
        }
    }

    private void LogLoRaLines()
    {
        // A successful response alone is not proof every ausboss module matched.
        try
        {
            if (!File.Exists(EngineLogPath)) return;
            foreach (var line in File.ReadAllLines(EngineLogPath).TakeLast(200)
                         .Where(l => l.Contains("lora", StringComparison.OrdinalIgnoreCase)).TakeLast(4))
                Log.Write("[engine lora] " + line.Trim());
        }
        catch { }
    }

    private static string ExtractB64(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("data")[0].GetProperty("b64_json").GetString()!;
    }

    private static RgbImage DecodeResult(string b64, Size2 expected)
    {
        var bytes = Convert.FromBase64String(b64);
        if (bytes.Length < 8 || bytes[0] != 0x89 || bytes[1] != (byte)'P')
            throw new EngineException("The engine returned something that is not a PNG.");
        var (img, _) = Codec.DecodeBytes(bytes, "engine result");
        if (img.Size != expected)
        {
            Log.Write($"WARNING: engine returned {img.Size}, canvas was {expected}; Lanczos-resizing to the canvas. " +
                      "On a real Mac this means the engine resized something it should not have — please report it with the logs.");
            img = img.ResizeLanczos(expected);
        }
        return img;
    }

    public void Stop()
    {
        try
        {
            if (_process is { HasExited: false })
            {
                Log.Write("Stopping the engine process PanGen started.");
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(5000);
            }
        }
        catch { }
        _process?.Dispose();
        _process = null;
        _loadedModelId = null; _loadedPath = null;
    }

    public void Dispose() { Stop(); _http?.Dispose(); }
}
