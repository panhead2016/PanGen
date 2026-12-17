using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LocalGenerator;

/// PanGen's one visual language (G1, chosen 2026-12-16): cast iron
/// and amber, panels lifted a step at a time, one quiet 1px line, and
/// amber spent only where it means something (the primary action, the
/// thing you picked, focus, progress).  No other accent colour anywhere
/// in the window, Setup, splash or dialogs.  Flat and calm on purpose.
/// Exact G1 values: BG #171412, PANEL #1E1A17, CARD #26211D, CARD2
/// #2E2822, BORDER #453B31, TEXT #F5F0E8, MUTED #BCAE9E, ACCENT #D98E32.
public static class Theme
{
    /// The window itself.
    public static readonly Color Bg = Color.FromArgb(23, 20, 18);
    /// Cards and large panels, one step off the window.
    public static readonly Color Panel = Color.FromArgb(30, 26, 23);
    /// Controls sitting on the window or on a panel: buttons, task cards.
    public static readonly Color Surface = Color.FromArgb(38, 33, 29);
    /// Hover, icon tiles, the progress track: one step above Surface.
    public static readonly Color Surface2 = Color.FromArgb(46, 40, 34);
    /// Text/combo fields and picture wells, inset rather than lifted.
    public static readonly Color Field = Color.FromArgb(34, 29, 25);
    /// The one border colour.  Subtle, but a real edge on every surface.
    public static readonly Color Line = Color.FromArgb(69, 59, 49);
    public static readonly Color Text = Color.FromArgb(245, 240, 232);
    public static readonly Color Muted = Color.FromArgb(188, 174, 158);
    /// Amber for borders, icons, focus and progress.  The solid
    /// primary-button amber is a shade deeper (NativeApi.cs), because
    /// this one is tuned to be read ON dark, not to carry dark text.
    public static readonly Color Accent = Color.FromArgb(217, 142, 50);
    /// Selected cards, chips and notes: an amber tint, not an amber block.
    public static readonly Color AccentSoft = Color.FromArgb(61, 42, 23);
    /// Text and icons on AccentSoft, and amber text anywhere dark.
    public static readonly Color AccentText = Color.FromArgb(240, 181, 107);

    // Segoe UI Variable where Windows really has it, Segoe UI otherwise.
    // Probed once against the installed families, per style: GDI+ sees
    // the Windows 11 variable font as "Segoe UI Variable Text" and does
    // not always expose a Bold face for it, and asking Font for a style
    // a family lacks throws.  So a machine whose Variable Text is
    // regular-only gets Variable text with Segoe UI bold headings --
    // close cousins -- instead of a crash or a silent substitute font.
    private static readonly string RegularFamily = PickFamily(FontStyle.Regular);
    private static readonly string BoldFamily = PickFamily(FontStyle.Bold);

    private static string PickFamily(FontStyle style)
    {
        try
        {
            using var installed = new InstalledFontCollection();
            foreach (var wanted in new[] { "Segoe UI Variable Text", "Segoe UI Variable", "Segoe UI" })
                foreach (var family in installed.Families)
                    if (family.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                        && family.IsStyleAvailable(style))
                        return family.Name;
        }
        catch { /* no font list (Wine, odd machine): Segoe UI below */ }
        return "Segoe UI";
    }

    public static Font Font(float size = 10f, bool bold = false)
    {
        try { return new Font(bold ? BoldFamily : RegularFamily, size, bold ? FontStyle.Bold : FontStyle.Regular); }
        catch { return new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular); }
    }

    private static readonly string? SemiboldFamily = PickNamed("Segoe UI Semibold", "Segoe UI Variable Text Semibold");
    private static string? PickNamed(params string[] wanted)
    {
        try
        {
            using var installed = new InstalledFontCollection();
            foreach (var name in wanted)
                foreach (var family in installed.Families)
                    if (family.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                        && family.IsStyleAvailable(FontStyle.Regular))
                        return family.Name;
        }
        catch { }
        return null;
    }

    /// Exact pixel size (E1 main window, NativeE1.cs).  Semibold where
    /// Windows has it, bold otherwise -- the mockup's 600-weight labels.
    public static Font FontPx(float px, bool bold = false, bool semibold = false)
    {
        try
        {
            if (semibold && SemiboldFamily != null)
                return new Font(SemiboldFamily, px, FontStyle.Regular, GraphicsUnit.Pixel);
            return new Font(bold || semibold ? BoldFamily : RegularFamily, px,
                bold || semibold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }
        catch { return new Font("Segoe UI", px, bold || semibold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel); }
    }

    // The two pieces of window chrome WinForms will not theme for us:
    // a white title bar over a dark window, and white scrollbars in
    // dark panels and text boxes.  Both are one documented-ish call
    // each (DWM immersive dark mode; the Explorer dark theme Windows
    // itself uses), both best-effort: on a Windows too old for them,
    // or under Wine, the call simply does nothing and the window is
    // exactly what it was before.
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);

    private static void WhenHandled(Control c, Action apply)
    {
        if (c.IsHandleCreated) apply();
        else c.HandleCreated += (_, _) => apply();
    }

    private static void DarkTitleBar(Form f) => WhenHandled(f, () =>
    {
        try
        {
            int dark = 1;
            // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE; 19 on the 1809 builds.
            if (DwmSetWindowAttribute(f.Handle, 20, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(f.Handle, 19, ref dark, sizeof(int));
        }
        catch { /* light title bar, same window */ }
    });

    /// Dark scrollbars for a scroll panel, text box or list.
    internal static void DarkScrollbars(Control c) => WhenHandled(c, () =>
    {
        try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); }
        catch { /* system scrollbars, same control */ }
    });

    public static void Style(Form f)
    {
        f.BackColor = Bg; f.ForeColor = Text; f.Font = Font();
        DarkTitleBar(f);
        // Manual scaling only (UiLayout.cs): WinForms autoscale plus
        // hand layout is what blanked Setup on a scaled monitor.
        f.AutoScaleMode = AutoScaleMode.None;
        f.StartPosition = FormStartPosition.CenterScreen;
        f.Load += (_, _) => Ui.ClampToWorkingArea(f);
        f.DpiChanged += (_, _) => f.BeginInvoke(() => Ui.ClampToWorkingArea(f));
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.ico");
            if (s != null) f.Icon = new Icon(s);
        }
        catch { /* the exe icon still shows in Explorer */ }
    }

    public static Label Label(string text, float size = 10f, bool bold = false, bool muted = false) =>
        new ResponsiveLabel
        {
            Text = text, AutoSize = false, Font = Font(size, bold),
            ForeColor = muted ? Muted : Text, BackColor = Color.Transparent,
            TextAlign = ContentAlignment.TopLeft,
        };

    /// The same rounded, hand-painted button as NativeUi.Button
    /// (NativeApi.cs), a little roomier: Setup and the launcher are
    /// mostly one decision per screen.
    public static Button Button(string text, bool primary = false) =>
        new PanButton(text, primary) { Padding = new Padding(18, 9, 18, 9) };

    public static CheckBox Check(string text) => new ResponsiveCheckBox
    {
        Text = text, AutoSize = false, Font = Font(), ForeColor = Text,
        BackColor = Color.Transparent, TextAlign = ContentAlignment.TopLeft,
    };
}

public static class Paths
{
    public static string ExePath => Environment.ProcessPath ?? Application.ExecutablePath;
    public static string ExeDir => Path.GetDirectoryName(ExePath)!;
    public static string DefaultInstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Logic.AppName);
    public static string DesktopShortcut => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Logic.AppName + ".lnk");
    public static string StartMenuDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), Logic.AppName);
    // Old-name locations, migration only (see Logic.OldAppName).
    public static string OldDefaultInstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Logic.OldAppName);
    public static string OldDesktopShortcut => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Logic.OldAppName + ".lnk");
    public static string OldStartMenuDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), Logic.OldAppName);
}

public sealed class FileLog
{
    private readonly string _path;
    public FileLog(string root, string name)
    {
        try { Directory.CreateDirectory(Path.Combine(root, "logs")); } catch { }
        _path = Path.Combine(root, "logs", name);
    }
    public void Write(string line)
    {
        try { File.AppendAllText(_path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}{Environment.NewLine}"); }
        catch { /* logging must never break the program */ }
    }
}

public static class Install
{
    public static JsonObject? ReadJson(string root)
    {
        try
        {
            var p = Path.Combine(root, "install.json");
            if (!File.Exists(p)) return null;
            // install.ps1 writes UTF-8, older PowerShell may add a BOM.
            return JsonNode.Parse(File.ReadAllText(p).TrimStart('\uFEFF')) as JsonObject;
        }
        catch { return null; }
    }

    public static string? Str(JsonObject? o, string k) =>
        o != null && o[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    public static bool Bool(JsonObject? o, string k) =>
        o != null && o[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// Find an existing ComfyUI under a folder without crawling gigabytes
    /// of models: known layouts first, then a shallow walk.
    public static string? FindComfyDir(string root)
    {
        var cfg = ReadJson(root);
        var fromCfg = Str(cfg, "comfy_dir");
        if (fromCfg != null && File.Exists(Path.Combine(fromCfg, "main.py"))) return fromCfg;
        foreach (var rel in new[] { "ComfyUI", @"ComfyUI_windows_portable\ComfyUI",
                    @"ComfyUI_windows_portable_amd\ComfyUI", "" })
        {
            var d = rel == "" ? root : Path.Combine(root, rel);
            if (Path.GetFileName(d).Equals("ComfyUI", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(d, "main.py"))) return d;
        }
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "models", "output", "downloads", "app-data", "python_embeded", "custom_nodes", "logs", "app" };
        var queue = new Queue<(string Dir, int Depth)>();
        if (Directory.Exists(root)) queue.Enqueue((root, 0));
        while (queue.Count > 0)
        {
            var (dir, depth) = queue.Dequeue();
            string[] subs;
            try { subs = Directory.GetDirectories(dir); } catch { continue; }
            foreach (var s in subs)
            {
                var name = Path.GetFileName(s);
                if (name.Equals("ComfyUI", StringComparison.OrdinalIgnoreCase)
                    && File.Exists(Path.Combine(s, "main.py"))) return s;
                if (depth < 3 && !skip.Contains(name)) queue.Enqueue((s, depth + 1));
            }
        }
        return null;
    }

    /// After extracting a portable, the directory that proves the
    /// shape PanGen launches: ComfyUI/main.py with python_embeded
    /// beside it, whatever the archive called its root folder.
    public static string? FindPortableComfyDir(string root)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        if (Directory.Exists(root)) queue.Enqueue((root, 0));
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "models", "output", "downloads", "app-data", "custom_nodes", "logs", "app" };
        while (queue.Count > 0)
        {
            var (dir, depth) = queue.Dequeue();
            string comfy = Path.Combine(dir, "ComfyUI");
            if (File.Exists(Path.Combine(comfy, "main.py"))
                && File.Exists(Path.Combine(dir, "python_embeded", "python.exe")))
                return comfy;
            if (depth >= 3) continue;
            string[] subs;
            try { subs = Directory.GetDirectories(dir); } catch { continue; }
            foreach (var sub in subs)
                if (!skip.Contains(Path.GetFileName(sub)))
                    queue.Enqueue((sub, depth + 1));
        }
        return null;
    }

    public static string? FindPython(string comfyDir)
    {
        var parent = Path.GetDirectoryName(comfyDir);
        foreach (var c in new[]
        {
            parent == null ? null : Path.Combine(parent, "python_embeded", "python.exe"),
            Path.Combine(comfyDir, "python_embeded", "python.exe"),
        })
            if (c != null && File.Exists(c)) return c;
        return null;
    }

    public static bool HasInstall(string root) =>
        File.Exists(Path.Combine(root, "install.json")) || FindComfyDir(root) != null;

    /// Extract the embedded program payload (app, .bat/.ps1 helpers,
    /// README). Models, output and install.json are never in the payload,
    /// so this cannot touch them.
    public static List<string> ExtractPayload(string root)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
            ?? throw new InvalidOperationException("This Setup was built without its program payload.");
        using var zip = new ZipArchive(s, ZipArchiveMode.Read);
        var written = new List<string>();
        var rootFull = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        foreach (var e in zip.Entries)
        {
            if (e.Name == "") continue;
            var dest = Path.GetFullPath(Path.Combine(root, e.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!dest.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue; // zip-slip guard
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            e.ExtractToFile(dest, overwrite: true);
            written.Add(e.FullName);
        }
        return written;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    public static void TryHardLink(string link, string target, Action<string> log)
    {
        try
        {
            if (File.Exists(link) || !File.Exists(target)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            if (!CreateHardLink(link, target, IntPtr.Zero))
                log("Hard link not created; the model is still in models\\unet as documented.");
        }
        catch { log("Hard link not created; the model is still in models\\unet as documented."); }
    }

    public static async Task<int> RunAsync(string exe, IEnumerable<string> args, string? cwd,
        Action<string> log, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = cwd ?? "",
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException($"Could not start {exe}");
        var pump = Task.WhenAll(
            Pump(p.StandardOutput, log), Pump(p.StandardError, log));
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(entireProcessTree: true); } catch { } throw; }
        await pump;
        return p.ExitCode;

        static async Task Pump(StreamReader r, Action<string> log)
        {
            while (await r.ReadLineAsync() is { } line) if (line.Trim() != "") log(line.Trim());
        }
    }

    // Shortcuts through WScript.Shell COM, by reflection so no dynamic /
    // interop assembly is needed. Failures are reported, never fatal.
    public static bool MakeShortcut(string lnk, string target, string args, string workDir, string description)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnk)!);
            var type = Type.GetTypeFromProgID("WScript.Shell")!;
            var shell = Activator.CreateInstance(type)!;
            var sc = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk })!;
            var st = sc.GetType();
            void Set(string k, string v) => st.InvokeMember(k, BindingFlags.SetProperty, null, sc, new object[] { v });
            Set("TargetPath", target); Set("Arguments", args);
            Set("WorkingDirectory", workDir); Set("Description", description);
            Set("IconLocation", target + ",0");
            st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            Marshal.ReleaseComObject(sc); Marshal.ReleaseComObject(shell);
            return File.Exists(lnk);
        }
        catch { return false; }
    }

    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PanGen";
    private const string OldUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LocalGenerator";

    /// Remove this program's own old-name launchers from an install
    /// folder, by exact name only, after PanGen.exe is in place.  The
    /// install itself is reused in the same folder: install.json,
    /// ComfyUI, models, downloads, output and app-data are never
    /// touched here.  A locked old exe means the old window is still
    /// open, and that is said plainly instead of failing obscurely
    /// part-way through a download.
    public static void RemoveOldLaunchers(string root, Action<string> log)
    {
        var oldExe = Path.Combine(root, Logic.OldAppName + ".exe");
        if (File.Exists(oldExe)
            && !string.Equals(Path.GetFullPath(oldExe), Path.GetFullPath(Paths.ExePath),
                StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(oldExe); log($"Removed the old {Logic.OldAppName}.exe launcher; the install is {Logic.AppName} now, in the same folder."); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new IOException(
                    $"The old {Logic.OldAppName}.exe in that folder is in use, so it cannot be replaced by {Logic.AppName} yet. " +
                    $"Close the {Logic.OldAppName} window (Stop {Logic.AppName}.bat in that folder is the rescue if something is still running), " +
                    "then run Setup again pointing at the same folder. Your models, output and app-data are untouched and finished downloads are skipped.");
            }
        }
        foreach (var name in Logic.OldHelperFiles)
        {
            var path = Path.Combine(root, name);
            try { if (File.Exists(path)) { File.Delete(path); log("Removed old helper " + name + "."); } }
            catch { log("Old helper " + name + " could not be removed (not fatal; it only starts the same scripts)."); }
        }
    }

    /// Remove this program's own old-name shortcuts, exact files only,
    /// so no duplicate or broken launcher is left on the desktop or in
    /// the Start Menu.  The old Start Menu folder goes only if empty.
    public static void RemoveOldShortcuts(Action<string> log)
    {
        foreach (var path in new[]
        {
            Paths.OldDesktopShortcut,
            Path.Combine(Paths.OldStartMenuDir, Logic.OldAppName + ".lnk"),
            Path.Combine(Paths.OldStartMenuDir, "Uninstall " + Logic.OldAppName + ".lnk"),
        })
        {
            try { if (File.Exists(path)) { File.Delete(path); log("Removed old shortcut " + path + "."); } }
            catch { log("Old shortcut could not be removed (not fatal): " + path); }
        }
        try { if (Directory.Exists(Paths.OldStartMenuDir)) Directory.Delete(Paths.OldStartMenuDir); }
        catch { /* not empty, or already gone: leave it */ }
    }

    public static void RegisterUninstall(string root)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
            var exe = Path.Combine(root, Logic.AppName + ".exe");
            k.SetValue("DisplayName", Logic.AppName);
            k.SetValue("DisplayIcon", exe);
            k.SetValue("DisplayVersion", Logic.Version);
            k.SetValue("Publisher", "Panhead Industries");
            k.SetValue("InstallLocation", root);
            k.SetValue("UninstallString", $"\"{exe}\" --uninstall");
            k.SetValue("NoModify", 1); k.SetValue("NoRepair", 1);
            // One entry in Apps, under the new name.
            Registry.CurrentUser.DeleteSubKeyTree(OldUninstallKey, throwOnMissingSubKey: false);
        }
        catch { /* Start Menu uninstall shortcut still works */ }
    }

    /// Update mode's half of RegisterUninstall: an Apps entry that
    /// already points at this folder learns the new version, and
    /// nothing else happens.  A ZIP install that never registered
    /// stays unregistered, and an entry pointing at a different
    /// install is never stolen by updating this one.
    public static void RefreshUninstallRegistration(string root)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(UninstallKey);
            if (k == null) return;
            string? location = k.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(location)
                && !string.Equals(Path.GetFullPath(location).TrimEnd('\\'),
                    Path.GetFullPath(root).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase))
                return;
        }
        catch { return; }
        RegisterUninstall(root);
    }

    /// The install Setup itself registered (1.5.1), read back at last:
    /// the current Apps key first, then the old-name one, validated
    /// against the disk by InstallDetection.  Read-only -- detection
    /// creates no registry entries, so a ZIP install stays
    /// unregistered -- and every failure (no key, a value that is not
    /// text, a folder long gone) is simply "no registered install".
    public static RegisteredInstall? Registered()
    {
        return InstallDetection.FindRegistered((key, value) =>
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(
                    key == InstallDetection.OldKey ? OldUninstallKey : UninstallKey);
                return k?.GetValue(value) as string;
            }
            catch { return null; }
        }, folder =>
        {
            try { return Directory.Exists(folder) && HasInstall(folder); }
            catch { return false; }
        });
    }

    public static void UnregisterUninstall()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(OldUninstallKey, throwOnMissingSubKey: false); } catch { }
    }

    /// nvidia-smi first, exactly as 1.5 -- a working Nvidia result
    /// always wins, so known Nvidia PCs and dual-GPU systems where
    /// Nvidia is the intended card cannot change.  Only on failure
    /// does Setup enumerate DXGI adapters for AMD (dedicated video
    /// memory, never WMI AdapterRAM), with the display-driver
    /// registry's 64-bit qwMemorySize as a fallback.
    public static DetectedGpu DetectGpu()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"),
            @"C:\Program Files\NVIDIA Corporation\NVSMI\nvidia-smi.exe",
            "nvidia-smi.exe",
        };
        foreach (var exe in candidates)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, "--query-gpu=name,memory.total --format=csv,noheader,nounits")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using var p = Process.Start(psi);
                if (p == null) continue;
                // Read asynchronously and judge the clock first:
                // ReadToEnd before WaitForExit hung Setup forever on
                // a wedged nvidia-smi, timeout notwithstanding.
                var reading = p.StandardOutput.ReadToEndAsync();
                _ = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(10_000))
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                    continue;
                }
                string outText = reading.Wait(1000) ? reading.Result : "";
                var gpu = Logic.ParseNvidiaSmi(outText.Split('\n').FirstOrDefault()?.Trim());
                if (gpu.VramMib > 0)
                    return new DetectedGpu(gpu.Name, gpu.VramMib, "nvidia",
                        Logic.ProfileForVram(gpu.VramMib), "nvidia-smi");
            }
            catch { /* try the next location */ }
        }
        try
        {
            if (Logic.SelectAmdGpu(DxgiAdapters()) is { } amd) return amd;
        }
        catch { /* DXGI is detection, never a Setup failure */ }
        try
        {
            if (Logic.SelectAmdGpu(RegistryAdapters()) is { } amd)
                return amd with { Source = "display driver registry" };
        }
        catch { /* same */ }
        return new DetectedGpu("Unknown GPU", 0, "unknown", "8gb", "none");
    }

    // ---- DXGI adapter enumeration (AMD detection only) ----------------
    // Minimal COM declarations: only EnumAdapters1/GetDesc1 are
    // called, the rest exist so the vtable order is the real one.
    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDxgiFactory1
    {
        [PreserveSig] int SetPrivateData();
        [PreserveSig] int SetPrivateDataInterface();
        [PreserveSig] int GetPrivateData();
        [PreserveSig] int GetParent();
        [PreserveSig] int EnumAdapters();
        [PreserveSig] int MakeWindowAssociation();
        [PreserveSig] int GetWindowAssociation();
        [PreserveSig] int CreateSwapChain();
        [PreserveSig] int CreateSoftwareAdapter();
        [PreserveSig] int EnumAdapters1(uint adapter, out IDxgiAdapter1 result);
        [PreserveSig] int IsCurrent();
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDxgiAdapter1
    {
        [PreserveSig] int SetPrivateData();
        [PreserveSig] int SetPrivateDataInterface();
        [PreserveSig] int GetPrivateData();
        [PreserveSig] int GetParent();
        [PreserveSig] int EnumOutputs();
        [PreserveSig] int GetDesc();
        [PreserveSig] int CheckInterfaceSupport();
        [PreserveSig] int GetDesc1(out DxgiAdapterDesc1 desc);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiAdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public Luid AdapterLuid;
        public uint Flags;
    }

    [DllImport("dxgi.dll", PreserveSig = true)]
    private static extern int CreateDXGIFactory1(ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IDxgiFactory1 factory);

    private static List<GpuAdapter> DxgiAdapters()
    {
        var result = new List<GpuAdapter>();
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if (CreateDXGIFactory1(ref iid, out var factory) != 0 || factory == null)
            return result;
        try
        {
            for (uint i = 0; i < 32; i++)
            {
                if (factory.EnumAdapters1(i, out var adapter) != 0 || adapter == null)
                    break;
                try
                {
                    if (adapter.GetDesc1(out var d) == 0)
                        result.Add(new GpuAdapter((d.Description ?? "").Trim(),
                            d.VendorId, (ulong)d.DedicatedVideoMemory,
                            Software: (d.Flags & 2) != 0)); // DXGI_ADAPTER_FLAG_SOFTWARE
                }
                finally { Marshal.ReleaseComObject(adapter); }
            }
        }
        finally { Marshal.ReleaseComObject(factory); }
        return result;
    }

    /// Fallback only: the display class registry, whose
    /// HardwareInformation.qwMemorySize is a real 64-bit byte count
    /// (unlike WMI's truncated AdapterRAM).
    private static List<GpuAdapter> RegistryAdapters()
    {
        var result = new List<GpuAdapter>();
        using var display = Registry.LocalMachine.OpenSubKey(
            @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        if (display == null) return result;
        foreach (string name in display.GetSubKeyNames())
        {
            if (name.Length != 4 || !name.All(char.IsDigit)) continue;
            using var key = display.OpenSubKey(name);
            if (key == null) continue;
            string desc = key.GetValue("DriverDesc") as string ?? "";
            string id = key.GetValue("MatchingDeviceId") as string ?? "";
            object? memory = key.GetValue("HardwareInformation.qwMemorySize");
            ulong bytes = memory is long l && l > 0 ? (ulong)l
                : memory is int n && n > 0 ? (ulong)n : 0;
            uint vendor = id.IndexOf("VEN_1002", StringComparison.OrdinalIgnoreCase) >= 0
                ? 0x1002u : 0u;
            if (desc != "" && bytes > 0)
                result.Add(new GpuAdapter(desc.Trim(), vendor, bytes));
        }
        return result;
    }

    /// A non-fatal environment probe Setup runs in ComfyUI's own
    /// Python and keeps in logs\diagnostics.txt.  The AMD portable's
    /// exact Python/PyTorch/ROCm stack is the main unknown of the
    /// beta, so the tester's first log has to name it.  Every line is
    /// best-effort; a missing package is a fact, not a crash.
    public const string ComfyProbeScript =
        "import platform, sys\n" +
        "print('python:', sys.version.replace(chr(10), ' '))\n" +
        "print('platform:', platform.platform())\n" +
        "try:\n" +
        "    import importlib.metadata as m\n" +
        "    for n in ('torch','comfy-kitchen','Pillow','onnxruntime','numpy'):\n" +
        "        try: print(n + ':', m.version(n))\n" +
        "        except Exception: print(n + ': not installed')\n" +
        "except Exception as e: print('package versions unavailable:', e)\n" +
        "try:\n" +
        "    import torch\n" +
        "    print('torch.__version__:', torch.__version__)\n" +
        "    print('torch.version.hip:', getattr(torch.version, 'hip', None))\n" +
        "    print('torch.version.cuda:', getattr(torch.version, 'cuda', None))\n" +
        "    print('gpu available:', torch.cuda.is_available())\n" +
        "    if torch.cuda.is_available():\n" +
        "        p = torch.cuda.get_device_properties(0)\n" +
        "        print('gpu:', p.name)\n" +
        "        print('gpu total bytes:', p.total_memory)\n" +
        "        print('gcnArchName:', getattr(p, 'gcnArchName', 'n/a'))\n" +
        "except Exception as e: print('torch probe failed:', type(e).__name__, e)\n";

    /// The copyable diagnostics block: version, profile, detected
    /// card, ComfyUI build and flags, the Setup environment probe,
    /// and exactly which logs to send back.  No prompts, no photo
    /// paths, no tokens, no environment dump.
    public static string DiagnosticsText(string root, string? profile = null)
    {
        var cfg = ReadJson(root);
        string id = Logic.NormalizeProfile(profile ?? Str(cfg, "profile"));
        var lines = new List<string>
        {
            "PanGen diagnostics",
            "version: " + Logic.Version,
            "profile: " + Logic.ProfileDisplayName(id) + " (" + id + ")",
            "gpu_name: " + (Str(cfg, "gpu_name") ?? "not recorded"),
            "detected: " + (Str(cfg, "detected_gpu_name") ?? "not recorded")
                + " via " + (Str(cfg, "detected_source") ?? "not recorded"),
            "comfy_build: " + (Str(cfg, "comfy_build") ?? "not recorded (pre-beta install)"),
            "comfy_dir: " + (Str(cfg, "comfy_dir") ?? "not recorded"),
            "python: " + (Str(cfg, "python") ?? "not recorded"),
            "comfy_flags: --listen 127.0.0.1 --port 8188 "
                + string.Join(" ", Logic.ComfyArgs(id)),
            "windows: " + Environment.OSVersion.VersionString,
            "system RAM bytes: " + GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
        };
        if (Logic.ProfileVendor(id) == "amd")
            lines.Add("AMD beta — untested on real AMD hardware. Dynamic VRAM "
                + "(--enable-dynamic-vram) is not a default and PanGen does "
                + "not restart ComfyUI for it mid-job; if a job fails with "
                + "HIP out of memory, that flag is the named next test, so "
                + "send the logs below first.");
        try
        {
            string probe = Path.Combine(root, "logs", "diagnostics.txt");
            if (File.Exists(probe))
            {
                lines.Add("");
                lines.Add("--- Setup environment probe (logs\\diagnostics.txt) ---");
                lines.Add(File.ReadAllText(probe).Trim());
            }
        }
        catch { /* diagnostics never fail over their own file */ }
        lines.Add("");
        lines.Add("Please send back: this whole block, logs\\setup.log, "
            + "logs\\launcher.log, the last error from the minimised "
            + "ComfyUI window, your exact GPU model and Adrenalin/driver "
            + "version, and which test step failed (and whether the "
            + "picture was black, grey, noise, or never finished).");
        return string.Join("\r\n", lines);
    }
}
