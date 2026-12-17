using System.Security.Cryptography;
using System.Text.Json;

namespace PanGenMac.Core;

public static class AppPaths
{
    public static string DataDir
    {
        get
        {
            var over = Environment.GetEnvironmentVariable("PANGEN_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(over)) return over;
            if (OperatingSystem.IsMacOS())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "Application Support", "PanGen");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PanGen");
        }
    }

    public static string LogDir
    {
        get
        {
            var over = Environment.GetEnvironmentVariable("PANGEN_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(over)) return Path.Combine(over, "logs");
            if (OperatingSystem.IsMacOS())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "Logs", "PanGen");
            return Path.Combine(DataDir, "logs");
        }
    }

    public static string DefaultOutput => Path.Combine(DataDir, "Output");
    public static string ModelsDir => Path.Combine(DataDir, "Models");
    public static string QwenDir => Path.Combine(ModelsDir, "ddalcu", "Qwen-Image-2.1-MLX-Serve-4bit");
    public static string KleinDir => Path.Combine(ModelsDir, "Runpod", "FLUX.2-klein-4B-mflux-4bit");
    public static string LoraPath => Path.Combine(DataDir, "LoRAs", Catalog.Ausboss.Path);
    public static string EngineDir => Path.Combine(DataDir, "Engine", Catalog.EngineDirName);
    public static string EngineBinary => Path.Combine(EngineDir, "mlx-serve");
    public static string EngineModelDir => Path.Combine(DataDir, "engine-model-dir");
    public static string HistoryPath => Path.Combine(DataDir, "history.json");
    public static string QueuePath => Path.Combine(DataDir, "queue.json");

    public static void Ensure()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(LogDir);
        Directory.CreateDirectory(EngineModelDir);
    }
}

public static class AtomicFile
{
    /// Temp file in the same folder, fsync, rename over: a crash never leaves
    /// a truncated file with the final name.
    public static void WriteBytes(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + $".tmp-{Guid.NewGuid():N}";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public static void WriteJson(string path, object value) =>
        WriteBytes(path, JsonSerializer.SerializeToUtf8Bytes(value,
            new JsonSerializerOptions { WriteIndented = true }));
}

/// Output folder persistence. A saved custom folder that has gone missing is
/// never recreated behind the user's back and nothing is written elsewhere
/// until the user changes it or resets.
public sealed class OutputFolderSetting
{
    private readonly string _settingPath;
    private readonly string _dataDir;
    public OutputFolderSetting(string? dataDir = null)
    {
        _dataDir = dataDir ?? AppPaths.DataDir;
        _settingPath = Path.Combine(_dataDir, "output-folder.json");
    }

    public string DefaultFolder => Path.Combine(_dataDir, "Output");
    public string? Problem { get; private set; }

    public string? SavedPath()
    {
        Problem = null;
        if (!File.Exists(_settingPath)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(_settingPath));
            var path = doc.RootElement.GetProperty("path").GetString();
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                throw new InvalidOperationException("saved path is not absolute");
            return path;
        }
        catch (Exception ex)
        {
            var backup = _settingPath + ".corrupt-" +
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_settingPath)))[..12].ToLowerInvariant() + ".bak";
            if (!File.Exists(backup)) File.Copy(_settingPath, backup);
            Problem = $"The saved output-folder setting could not be read ({ex.Message}). It was backed up, not silently replaced; choose a folder or reset to default.";
            return null;
        }
    }

    public string Current => SavedPath() ?? DefaultFolder;
    public bool IsCustom => SavedPath() is not null;

    private void Probe(string folder)
    {
        var probe = Path.Combine(folder, $".pangen-probe-{Guid.NewGuid():N}");
        File.WriteAllText(probe, "ok");
        File.Delete(probe);
    }

    /// Choosing a folder may create it. Returns a plain error, or null.
    public string? Choose(string folder)
    {
        if (!Path.IsPathRooted(folder)) return "The output folder must be an absolute path.";
        var full = Path.GetFullPath(folder);
        if (string.Equals(full.TrimEnd('/'), Path.GetFullPath(_dataDir).TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            return "PanGen's own app-data folder cannot be the output folder.";
        if (File.Exists(full)) return $"{full} is a file, not a folder.";
        try
        {
            Directory.CreateDirectory(full);
            Probe(full);
        }
        catch (Exception ex) { return $"That folder is not writable: {ex.Message}"; }
        AtomicFile.WriteJson(_settingPath, new Dictionary<string, string> { ["path"] = full });
        return null;
    }

    public void Reset()
    {
        if (File.Exists(_settingPath)) File.Delete(_settingPath);
    }

    /// One folder snapshot per job. Throws a plain error instead of writing
    /// anywhere else when a custom folder is missing or unwritable.
    public string ResolveForJob()
    {
        var saved = SavedPath();
        if (Problem is not null) throw new InvalidOperationException(Problem);
        if (saved is null)
        {
            Directory.CreateDirectory(DefaultFolder);
            return DefaultFolder;
        }
        if (File.Exists(saved)) throw new InvalidOperationException($"The output folder {saved} is now a file. Change it or reset to default; nothing was written elsewhere.");
        if (!Directory.Exists(saved))
            throw new InvalidOperationException(
                $"The output folder {saved} is missing (a disconnected drive?). PanGen will not recreate it or write anywhere else. Reconnect it, change the folder, or reset to default.");
        try { Probe(saved); }
        catch (Exception ex) { throw new InvalidOperationException($"The output folder {saved} is not writable: {ex.Message}"); }
        return saved;
    }
}

public sealed class HistoryStore
{
    private readonly string _path;
    public const int Cap = 5000;
    public HistoryStore(string? path = null) => _path = path ?? AppPaths.HistoryPath;

    private static readonly string[] SettingWhitelist =
        { "task", "output", "mode", "prompt_route", "attempts", "size", "scale", "exact_7680", "best_quality", "model" };

    public static Dictionary<string, object?> WhitelistSettings(IDictionary<string, object?> settings)
    {
        var result = new Dictionary<string, object?>();
        foreach (var key in SettingWhitelist)
        {
            if (!settings.TryGetValue(key, out var v) || v is null) continue;
            result[key] = v is string s && s.Length > 200 ? s[..200] : v;
        }
        return result;
    }

    /// Newest first. Missing reads empty; corrupt is backed up once per
    /// content hash and reads empty — history must never lock the app out.
    public List<Dictionary<string, JsonElement>> Load()
    {
        if (!File.Exists(_path)) return new();
        try
        {
            return JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(File.ReadAllText(_path)) ?? new();
        }
        catch
        {
            var backup = _path + ".corrupt-" +
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_path)))[..12].ToLowerInvariant() + ".bak";
            if (!File.Exists(backup)) File.Copy(_path, backup);
            return new();
        }
    }

    public bool KnowsFile(string file) =>
        Load().Any(e => e.TryGetValue("file", out var f) && f.GetString() == file);

    /// Recording failure must never fail a finished generation: callers
    /// catch, and this stays simple and atomic.
    public void Add(Dictionary<string, object?> entry)
    {
        var entries = Load();
        var file = entry.GetValueOrDefault("file") as string;
        var folder = entry.GetValueOrDefault("output_dir") as string;
        entries.RemoveAll(e =>
            e.TryGetValue("file", out var f) && f.GetString() == file &&
            e.TryGetValue("output_dir", out var d) && d.GetString() == folder);
        var serialised = JsonSerializer.Serialize(entry);
        entries.Insert(0, JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(serialised)!);
        if (entries.Count > Cap) entries.RemoveRange(Cap, entries.Count - Cap);
        AtomicFile.WriteJson(_path, entries);
    }

    /// Remove one entry (History delete). The image file itself is the
    /// caller's choice; this only edits history.json, atomically.
    public bool Remove(string file, string outputDir)
    {
        var entries = Load();
        var removed = entries.RemoveAll(e =>
            e.TryGetValue("file", out var f) && f.GetString() == file &&
            e.TryGetValue("output_dir", out var d) && d.GetString() == outputDir);
        if (removed == 0) return false;
        AtomicFile.WriteJson(_path, entries);
        return true;
    }
}

/// The queued photo paths, persisted so quitting (or a crash) does not
/// lose the queue. Only paths are stored — originals are never copied —
/// and paths that no longer exist are dropped on restore, never invented.
public sealed class QueueStore
{
    private readonly string _path;
    public QueueStore(string? path = null) => _path = path ?? AppPaths.QueuePath;

    public List<string> Load()
    {
        try
        {
            if (!File.Exists(_path)) return new();
            var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_path)) ?? new();
            return list.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                       .Distinct().ToList();
        }
        catch { return new(); } // a corrupt queue file must never lock the app out
    }

    public void Save(IEnumerable<string> paths)
    {
        try { AtomicFile.WriteJson(_path, paths.Distinct().ToList()); }
        catch { /* queue persistence must never break queueing */ }
    }
}
