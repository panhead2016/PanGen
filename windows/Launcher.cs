using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalGenerator;

/// "PanGen.exe": a native Windows program. It starts ComfyUI and
/// the local Python backend behind the scenes, verifies the backend
/// is the file on disk (BackendLifecycle.cs), then opens the native
/// main window.  The backend only ever answers this program on
/// 127.0.0.1; nothing is shown in a browser.  Closing the app window
/// stops PanGen's own backend and ComfyUI and frees the VRAM --
/// panhead2016 asked for Stop PanGen to just happen on close
/// (2026-12-14) -- so the next launch pays ComfyUI's cold start
/// again, and Stop PanGen.bat is only a rescue.
public static class Launcher
{
    public static int Run()
    {
        var root = Paths.ExeDir;
        var log = new FileLog(root, "launcher.log");

        // Single instance, held for the whole life of the program — not
        // just startup — so a second launch can never start a second
        // ComfyUI, backend, or main window.  The mutex name is the
        // old-name one on purpose: an old copy still running and PanGen
        // share it, so the two can never run at once -- PanGen just
        // focuses the open window instead.
        using var mutex = new Mutex(initiallyOwned: false, @"Local\LocalGeneratorLauncher");
        // A visible window is focused and this launch leaves.  No
        // visible window can mean the other launch is between splash
        // and main window -- or that panhead2016 just closed PanGen and
        // the old exe is still stopping its backend and ComfyUI, in
        // which case the mutex is about to be free and this launch
        // must wait for it rather than exit or collide with dying
        // processes and ports.  Bounded, so a stuck instance can
        // never hang every later launch.
        bool owned = false;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!owned)
        {
            try { owned = mutex.WaitOne(200); }
            catch (AbandonedMutexException) { owned = true; } // previous run died; we own it now
            if (owned) break;
            if (FocusExistingWindow(log)) return 0;
            if (DateTime.UtcNow >= deadline)
            {
                log.Write("Another PanGen held the single-instance mutex with no window "
                          + "for 30 seconds; exiting quietly.");
                return 0;
            }
        }
        var processes = new PanGenProcesses(root, log.Write);
        bool started = false, mainOpened = false;

        try
        {
            if (!File.Exists(Path.Combine(root, "install.json")))
            {
                MessageBox.Show(
                    "PanGen is not installed in this folder yet.\n\n" +
                    "Run " + Logic.SetupFileName + " first — it downloads ComfyUI and " +
                    "the models you pick, then puts a PanGen shortcut on your desktop.",
                    Logic.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                log.Write("install.json missing; told the user to run Setup.");
                return 1;
            }
            // Splash as a modal dialog, then the real program window as the
            // one Application.Run. (Switching ApplicationContext.MainForm
            // from a closing splash is a known way to exit the message loop
            // just as the main window appears.)
            int exitCode;
            started = true;
            using (var splash = new SplashForm(root, log, processes))
            {
                splash.ShowDialog();
                if (!splash.Succeeded) return splash.ExitCode;
                exitCode = splash.ExitCode;
            }
            log.Write("Backend is up; opening the native main window.");
            mainOpened = true;
            Application.Run(new NativeMainForm(root, log));
            return exitCode;
        }
        finally
        {
            // The window is already gone; this is the brief invisible
            // half of closing.  Bounded and best-effort inside, and
            // the mutex is released only afterwards, so an immediate
            // relaunch waits here instead of meeting half-dead ports.
            // A splash that failed or was cancelled is different: it
            // cleans up only what it started, never a running job it
            // was waiting for.
            if (started)
            {
                try
                {
                    (mainOpened ? processes.StopAllAsync() : processes.StopStartedAsync())
                        .GetAwaiter().GetResult();
                }
                catch (Exception e) { log.Write("Stopping PanGen's processes hit a problem: " + e.Message); }
            }
            try { mutex.ReleaseMutex(); } catch { }
        }
    }

    public static bool PortOpen(int port)
    {
        try
        {
            using var c = new TcpClient();
            return c.ConnectAsync("127.0.0.1", port).Wait(600) && c.Connected;
        }
        catch { return false; }
    }

    // ---- find / focus the already-running native window ----------------
    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);

    /// Bring the other instance's window (splash, main window, or a dialog
    /// it is showing) to the front. Matched by process, not by an exact
    /// title, so the main window is still found if its title changes while
    /// it works; the installer and uninstaller windows of this same binary
    /// are excluded by their titles. Only ever called when the
    /// single-instance mutex says another launch really is running.
    public static bool FocusExistingWindow(FileLog log)
    {
        int ownPid = Environment.ProcessId;
        string ownName = Process.GetCurrentProcess().ProcessName;
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            GetWindowThreadProcessId(h, out var pid);
            if (pid == 0 || (int)pid == ownPid) return true;
            var sb = new StringBuilder(256);
            GetWindowText(h, sb, sb.Capacity);
            var title = sb.ToString();
            if (title.Length == 0
                || title.StartsWith(Logic.DisplayName + " Setup", StringComparison.Ordinal)
                || title.StartsWith(Logic.AppName + " Setup", StringComparison.Ordinal)
                || title.StartsWith("Uninstall " + Logic.AppName, StringComparison.Ordinal)
                || title.StartsWith(Logic.OldAppName + " Setup", StringComparison.Ordinal)
                || title.StartsWith("Uninstall " + Logic.OldAppName, StringComparison.Ordinal))
                return true;
            try
            {
                using var other = Process.GetProcessById((int)pid);
                // The old-name exe too: it holds the same mutex, so its
                // window is the one to focus.
                if (!other.ProcessName.Equals(ownName, StringComparison.OrdinalIgnoreCase)
                    && !other.ProcessName.Equals(Logic.AppName, StringComparison.OrdinalIgnoreCase)
                    && !other.ProcessName.Equals(Logic.OldAppName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { return true; } // that process exited while we looked
            found = h; return false;
        }, IntPtr.Zero);
        if (found == IntPtr.Zero) return false;
        if (IsIconic(found)) ShowWindow(found, 9); // SW_RESTORE
        SetForegroundWindow(found);
        log.Write("Focused the already-open PanGen window.");
        return true;
    }
}

public sealed class SplashForm : Form
{
    public int ExitCode;
    /// True only once ComfyUI and the local backend are up and /health has
    /// answered — the launcher opens the native main window only then.
    /// Closing the splash early cancels the start, leaves this
    /// false, and the program exits after stopping what it started.
    public bool Succeeded;
    private readonly string _root;
    private readonly FileLog _log;
    private readonly PanGenProcesses _processes;
    private readonly CancellationTokenSource _cts = new();
    private bool _finished;
    private readonly Label _status;
    private readonly Label _title;
    private readonly Label _sub;
    private readonly NativeProgressBar _bar;
    private readonly PanMark _mark = new();
    private int S(int logical) => Ui.Px(this, logical);

    public SplashForm(string root, FileLog log, PanGenProcesses processes)
    {
        _root = root; _log = log; _processes = processes;
        Theme.Style(this);
        Text = Logic.AppName;
        Ui.Window(this, 460, 210);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false; MinimizeBox = false;
        _title = Theme.Label(Logic.AppName, 19f, bold: true);
        _sub = Theme.Label(Logic.Version + "  ·  Everything runs on this PC. Nothing is uploaded.", 9.5f, muted: true);
        _status = Theme.Label("Starting…", 10.5f);
        _bar = new NativeProgressBar();
        _bar.Set(null, indeterminate: true);
        Controls.AddRange(new Control[] { _mark, _title, _sub, _status, _bar });
        Resize += (_, _) => LayoutSplash();
        DpiChanged += (_, _) => BeginInvoke(LayoutSplash);
        LayoutSplash();
        FormClosing += (_, e) =>
        {
            if (_finished) return;
            // Unwind the start first, so no child process is started
            // behind the launcher's shutdown.
            e.Cancel = true;
            Status("Stopping…");
            _cts.Cancel();
        };
        Shown += async (_, _) => { LayoutSplash(); await StartAsync(); };
    }

    private void LayoutSplash()
    {
        if (ClientSize.Width <= 0) return;
        int x = S(28), width = ClientSize.Width - 2 * x, y = S(22);
        _mark.SetBounds(x, y, S(46), S(46));
        x += S(62); width -= S(62);
        foreach (var label in new[] { _title, _sub, _status })
        {
            label.Width = width; ((ResponsiveLabel)label).FitHeight();
            label.SetBounds(x, y, width, label.Height);
            y += label.Height + (label == _sub ? S(16) : S(6));
        }
        _bar.SetBounds(S(28), Math.Max(y, ClientSize.Height - S(34)), ClientSize.Width - S(56), S(14));
        Ui.Repaint(this);
    }

    private void Status(string s)
    {
        _log.Write(s);
        if (!IsDisposed) BeginInvoke(() => { _status.Text = s; LayoutSplash(); });
    }

    private async Task StartAsync()
    {
        try
        {
            var cfg = Install.ReadJson(_root)
                ?? throw new InvalidOperationException("install.json could not be read. Run " + Logic.SetupFileName + " again — your models and output are kept.");
            var comfy = Install.Str(cfg, "comfy_dir");
            var python = Install.Str(cfg, "python");
            string? savedProfile = Install.Str(cfg, "profile");
            var profile = Logic.NormalizeProfile(savedProfile);
            if (!Logic.IsKnownProfile(savedProfile))
                _log.Write($"install.json profile '{savedProfile ?? "missing"}' is not known; "
                    + "using the safe Nvidia 8 GB profile.");
            _log.Write($"PanGen {Logic.Version}: {Logic.ProfileDisplayName(profile)} ({profile}), "
                + $"gpu {Install.Str(cfg, "gpu_name") ?? "not recorded"}, "
                + $"ComfyUI build {Install.Str(cfg, "comfy_build") ?? "not recorded (pre-beta install)"}, "
                + $"flags {string.Join(" ", Logic.ComfyArgs(profile))}.");
            if (comfy == null || !File.Exists(Path.Combine(comfy, "main.py")))
                comfy = Install.FindComfyDir(_root);
            if (python == null || !File.Exists(python))
                python = comfy == null ? null : Install.FindPython(comfy);
            if (comfy == null || python == null)
                throw new InvalidOperationException(
                    "ComfyUI or its Python could not be found in this folder. " +
                    "Run " + Logic.SetupFileName + " and point it at this folder — finished downloads are skipped.");

            if (!Launcher.PortOpen(Logic.ComfyPort))
            {
                Status("Starting ComfyUI on your GPU… (first start can take a minute)");
                var psi = new ProcessStartInfo(python)
                {
                    WorkingDirectory = comfy, UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Minimized,
                };
                // The script by absolute path, so a later launch (or
                // this one's close, after a crash) can prove this
                // ComfyUI is this folder's before stopping it.
                var args = new List<string>
                    { "-s", Path.Combine(comfy, "main.py"), "--listen", "127.0.0.1", "--port", "8188" };
                args.AddRange(Logic.ComfyArgs(profile));
                _log.Write($"Starting ComfyUI: {python} -s {Path.Combine(comfy, "main.py")} "
                    + $"--listen 127.0.0.1 --port 8188 {string.Join(" ", Logic.ComfyArgs(profile))}");
                foreach (var a in args) psi.ArgumentList.Add(a);
                _cts.Token.ThrowIfCancellationRequested();
                _processes.TrackComfy(Process.Start(psi));
                await WaitForAsync(() => Launcher.PortOpen(Logic.ComfyPort), TimeSpan.FromMinutes(5),
                    "ComfyUI did not start within 5 minutes. Check its minimized window — "
                    + (Logic.ProfileVendor(profile) == "amd"
                        ? "on the AMD beta that window's last error is the important evidence: "
                          + "Windows 11 and the latest AMD Adrenalin driver (rebooted after install) "
                          + "are required, and Smart App Control can block new DLLs. "
                          + "Send logs\\setup.log, logs\\launcher.log and that error back."
                        : "an out-of-date Nvidia driver is the usual cause."),
                    _cts.Token);
            }
            else
            {
                Status("ComfyUI is already up.");
                if (!_processes.ComfyIsOwn())
                {
                    // A stray ComfyUI of another vendor/build on 8188
                    // would invalidate an AMD test and could fail in
                    // ways that look like PanGen's fault.  PanGen does
                    // not kill a process it cannot prove is its own,
                    // but it says so plainly in the log and splash.
                    _log.Write("WARNING: the ComfyUI already on port 8188 could not be proven "
                               + "to be this folder's " + Logic.ProfileDisplayName(profile)
                               + " build; it will be used and left running on close. If generation "
                               + "fails strangely, close that ComfyUI and start PanGen again.");
                    Status("ComfyUI was already up, but PanGen cannot prove it is this folder's build.");
                }
            }

            // Current, restarted, or a plain reason why not: a stale
            // backend is never silently talked to again.
            await _processes.EnsureBackendAsync(python, Status, _cts.Token);
            // Cancel pressed in the last moment of startup still
            // wins: the main window must not open behind it.
            _cts.Token.ThrowIfCancellationRequested();

            Succeeded = true;
            ExitCode = 0;
            _finished = true;
            Close();
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            _log.Write("Start cancelled from the splash.");
            ExitCode = 1;
            _finished = true;
            Close();
        }
        catch (Exception e)
        {
            _log.Write("ERROR: " + e);
            ExitCode = 1;
            _finished = true;
            _bar.Visible = false;
            MessageBox.Show(this, e.Message, Logic.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Close();
        }
    }

    private static async Task WaitForAsync(Func<bool> ready, TimeSpan limit, string timeoutMessage,
        CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (await Task.Run(ready)) return;
            await Task.Delay(700, ct);
        }
        throw new TimeoutException(timeoutMessage);
    }
}
