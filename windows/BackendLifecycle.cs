using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace LocalGenerator;

/// PanGen's own two behind-the-scenes processes, and only those.
///
/// Two bugs live here.  A backend left running across an update
/// silently predated the window talking to it -- panhead2016's exact
/// 7680x2160 upscale was an "unknown upscale size" until stopping
/// and starting fixed it (confirmed 2026-12-14) -- so the launcher
/// now hashes app\wallpaper_app.py on disk, compares it with the
/// backend_build the running backend reports in /health, and
/// restarts a missing or different build itself.  And panhead2016 asked
/// the same night for Stop PanGen to just happen on close, so
/// closing the window stops the backend and ComfyUI, freeing the
/// VRAM, with no console window and no toggle.  The handshake stays
/// for crashes and orphans; Stop PanGen.bat stays as a rescue.
///
/// Safety is the whole design: a process is stopped only when it is
/// proven to be this install folder's (NativeProcessOwnership --
/// the PID this launch started, start time checked, or a Python
/// command line naming this folder's own script).  A ComfyUI or
/// Python panhead2016 or the 12 GB user started elsewhere, and anything whose
/// identity cannot be read, is left running and logged plainly.
/// ComfyUI is never stopped for a backend update.
public sealed class PanGenProcesses
{
    private sealed record Tracked(int Pid, DateTime? StartUtc);
    private sealed record Proven(NativeProcessIdentity Identity, DateTime? StartUtc);

    private readonly string _root;
    private readonly Action<string> _log;
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private Tracked? _backend;
    private Tracked? _comfy;

    public PanGenProcesses(string root, Action<string> log)
    {
        _root = root;
        _log = log;
    }

    private string BackendScript => Path.Combine(_root, "app", "wallpaper_app.py");

    public void TrackComfy(Process? process) => _comfy = Track(process) ?? _comfy;

    private static Tracked? Track(Process? process)
    {
        if (process == null) return null;
        try { return new Tracked(process.Id, StartUtc(process)); }
        catch { return null; }
    }

    private static DateTime? StartUtc(Process process)
    {
        try { return process.StartTime.ToUniversalTime(); }
        catch { return null; }
    }

    // ---- talking to the backend -------------------------------------------

    public async Task<JsonObject?> ProbeAsync(string path = "health",
        int milliseconds = 2500, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(milliseconds);
        try
        {
            var text = await _http.GetStringAsync(Logic.AppUrl + path, limit.Token);
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    private async Task<bool> PostShutdownAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var body = new StringContent("{}", Encoding.UTF8, "application/json");
            using var answer = await _http.PostAsync(
                Logic.AppUrl + "shutdown-backend", body, limit.Token);
            return answer.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return false; }   // an older backend has no such endpoint
    }

    /// Known work is never blindly killed for an update: poll until
    /// the backend says it is idle or is gone.  Half an hour is the
    /// honest limit for a splash screen -- past it the job keeps
    /// running and the message says so, rather than a window that
    /// hangs all night or a kill nobody asked for.
    private async Task WaitForJobsAsync(Action<string> status, CancellationToken ct)
    {
        status("An update is waiting for the current PanGen job to finish…");
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(30);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(2000, ct);
            if (!Launcher.PortOpen(Logic.AppPort)) return;
            var health = await ProbeAsync(ct: ct);
            if (health != null && (NativeJson.Int(health, "active_jobs") ?? 0) <= 0) return;
        }
        throw new InvalidOperationException(
            "A PanGen job or model download was still running after 30 minutes, "
            + "so PanGen did not stop it for the update.\n\n"
            + "Let it finish, then start PanGen again. Your models, output and "
            + "saved queue are kept.");
    }

    // ---- the backend, current or restarted --------------------------------

    /// The backend this window will talk to is the file on disk, or
    /// there is a plain reason why not.  A matching backend is kept
    /// as it is; a proven stale one is stopped (waiting for known
    /// work first) and started fresh; an unproven process on the
    /// port is never touched.
    public async Task EnsureBackendAsync(string python, Action<string> status,
        CancellationToken ct = default)
    {
        if (!File.Exists(BackendScript))
            throw new InvalidOperationException(
                "app\\wallpaper_app.py is missing. Run " + Logic.SetupFileName + " again — your models and output are kept.");
        string disk = NativeBackendBuild.Sha256Hex(await File.ReadAllBytesAsync(BackendScript, ct));

        if (Launcher.PortOpen(Logic.AppPort))
        {
            // A backend that has only just bound the port may need a
            // moment to answer; a hung one gets the same few seconds
            // before it is judged.
            JsonObject? health = null;
            for (int i = 0; i < 12 && Launcher.PortOpen(Logic.AppPort); i++)
            {
                health = await ProbeAsync(milliseconds: 1000, ct: ct);
                if (health != null) break;
                await Task.Delay(250, ct);
            }
            var action = NativeBackendBuild.Decide(
                disk, NativeJson.Str(health, "backend_build"),
                NativeJson.Int(health, "active_jobs"));
            bool configChanged = NativeJson.Bool(health, "config_changed") == true;
            if (configChanged && action == NativeBackendAction.Current)
                action = (NativeJson.Int(health, "active_jobs") ?? 0) > 0
                    ? NativeBackendAction.WaitForJobs : NativeBackendAction.Restart;
            if (action == NativeBackendAction.Current
                && Install.Str(health, "app") == Logic.AppName)
            {
                // A matching build is not a matching folder: another
                // PanGen install can run the identical file with a
                // different install.json, models and output.  Accept
                // it only when the health answer names this folder
                // (when the backend reports one) or the listening
                // process is proven to be this folder's own script.
                string? reported = Install.Str(health, "install_root")
                    ?? Install.Str(health, "app_root") ?? Install.Str(health, "root");
                bool folderProven = ProvenBackend() != null
                    || (reported != null
                        && NativeProcessOwnership.NormalizeWindowsPath(reported) is { } there
                        && NativeProcessOwnership.NormalizeWindowsPath(_root) is { } here
                        && there.Equals(here, StringComparison.OrdinalIgnoreCase));
                if (folderProven)
                {
                    _log("Backend already up and current (build and folder match).");
                    return;
                }
                _log("A current PanGen backend is on the port, but it could not "
                     + "be proven to be this folder's; it will not be talked to.");
            }
            if (Launcher.PortOpen(Logic.AppPort))
            {
                var proven = ProvenBackend();
                if (proven == null)
                    throw new InvalidOperationException(
                        "Something is already using PanGen's local port (8765), and PanGen "
                        + "could not prove it is this folder's own backend, so it did not "
                        + "stop it.\n\nClose whatever that is, or run Stop PanGen.bat once "
                        + "as a rescue, then start PanGen again. Your models and output are kept.");
                _log(configChanged
                    ? "install.json changed under this folder's backend; restarting it with the current profile and folders."
                    : health == null
                    ? "This folder's backend is on the port but not answering; restarting it."
                    : NativeJson.Str(health, "backend_build") == null
                        ? "A backend from before the version handshake is running; restarting it."
                        : "The running backend is a different build from app\\wallpaper_app.py; restarting it.");
                if (action == NativeBackendAction.WaitForJobs)
                    await WaitForJobsAsync(status, ct);
                if (Launcher.PortOpen(Logic.AppPort))
                {
                    status("Updating PanGen's backend…");
                    // Re-prove after the wait: the process on the port
                    // now is the only one that may be stopped.
                    proven = ProvenBackend() ?? throw new InvalidOperationException(
                        "PanGen's local port changed hands while an update was waiting, "
                        + "so nothing was stopped. Start PanGen again.");
                    await StopProvenBackendAsync(proven, ct);
                    await WaitForPortFreeAsync(Logic.AppPort, TimeSpan.FromSeconds(15), ct);
                }
            }
        }

        ct.ThrowIfCancellationRequested();
        status("Starting PanGen…");
        var psi = new ProcessStartInfo(python)
        {
            WorkingDirectory = _root, UseShellExecute = false, CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(BackendScript);
        // Backend only, with no window of its own: the native main
        // window is the whole interface.
        psi.Environment["WALLPAPER_APP_NO_BROWSER"] = "1";
        _backend = Track(Process.Start(psi));

        status("Waiting for PanGen to answer…");
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(2);
        while (DateTime.UtcNow < deadline)
        {
            var health = await ProbeAsync(ct: ct);
            if (health != null)
            {
                if (Install.Str(health, "app") == Logic.AppName
                    && NativeBackendBuild.Matches(disk, NativeJson.Str(health, "backend_build")))
                {
                    ct.ThrowIfCancellationRequested();
                    _log("Backend up; build verified against app\\wallpaper_app.py.");
                    return;
                }
                throw new InvalidOperationException(
                    "The backend that answered is not the app\\wallpaper_app.py in this "
                    + "folder, so the window was not opened against it.\n\n"
                    + "Run Stop PanGen.bat once as a rescue, then start PanGen again. "
                    + "Your models and output are kept.");
            }
            await Task.Delay(500, ct);
        }
        throw new TimeoutException(
            "PanGen did not answer at " + Logic.AppUrl + "health within 2 minutes. "
            + "See logs\\launcher.log, and try Stop PanGen.bat as a rescue, then launch again.");
    }

    private async Task WaitForPortFreeAsync(int port, TimeSpan limit, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < deadline)
        {
            if (!Launcher.PortOpen(port)) return;
            await Task.Delay(250, ct);
        }
        throw new InvalidOperationException(
            $"PanGen's local port ({port}) was still busy after its backend was stopped. "
            + "Wait a moment and start PanGen again; Stop PanGen.bat is the rescue if it stays busy.");
    }

    // ---- stopping, proven processes only -----------------------------------

    private Proven? ProvenBackend() =>
        Listener(Logic.AppPort) is { } p
        && NativeProcessOwnership.IsBackend(p.Identity, _root, TrackedPid(_backend))
            ? p : null;

    private Proven? ProvenComfy() =>
        Listener(Logic.ComfyPort) is { } p
        && NativeProcessOwnership.IsComfy(p.Identity, _root, TrackedPid(_comfy))
            ? p : null;

    /// Is the ComfyUI on the port this folder's?  Only for the log:
    /// an unproven ComfyUI is used as it always was and left running
    /// on close.
    public bool ComfyIsOwn() => ProvenComfy() != null;

    /// Is this folder's backend or ComfyUI listening right now?
    /// For the uninstaller: proven processes only, never a guess
    /// from a busy port.
    public bool OwnProcessesRunning() =>
        (Launcher.PortOpen(Logic.AppPort) && ProvenBackend() != null)
        || (Launcher.PortOpen(Logic.ComfyPort) && ProvenComfy() != null);

    /// Stop this folder's backend if one is running.  True when the
    /// port is clear afterwards; false when something unproven holds
    /// it and was left alone.
    public async Task<bool> StopBackendAsync(Action<string>? status = null,
        bool waitForJobs = false, CancellationToken ct = default)
    {
        if (!Launcher.PortOpen(Logic.AppPort))
        {
            await StopTrackedAsync(_backend, "backend", ct);
            _backend = null;
            return true;
        }
        var proven = ProvenBackend();
        if (proven == null)
        {
            _log("Something on port 8765 could not be proven to be this folder's "
                 + "PanGen backend, so it was left running.");
            return false;
        }
        if (waitForJobs)
        {
            var health = await ProbeAsync(ct: ct);
            if ((NativeJson.Int(health, "active_jobs") ?? 0) > 0)
                await WaitForJobsAsync(status ?? _log, ct);
            if (!Launcher.PortOpen(Logic.AppPort)) { _backend = null; return true; }
            proven = ProvenBackend();
            if (proven == null)
            {
                _log("Port 8765 changed hands while waiting; nothing was stopped.");
                return false;
            }
        }
        await StopProvenBackendAsync(proven, ct);
        return !Launcher.PortOpen(Logic.AppPort);
    }

    private async Task StopProvenBackendAsync(Proven proven, CancellationToken ct)
    {
        // The polite endpoint first (it answers, then leaves); an
        // older backend without it, or one still alive after a few
        // seconds, is killed by its proven PID only.
        bool asked = await PostShutdownAsync(ct);
        if (asked && await WaitForExitAsync(proven, TimeSpan.FromSeconds(4), ct))
        {
            _log($"PanGen backend stopped (pid {proven.Identity.Pid}).");
        }
        else
        {
            await KillAsync(proven, "backend", ct);
        }
        if (_backend?.Pid == proven.Identity.Pid) _backend = null;
    }

    private async Task StopComfyAsync(CancellationToken ct = default)
    {
        if (!Launcher.PortOpen(Logic.ComfyPort))
        {
            await StopTrackedAsync(_comfy, "ComfyUI", ct);
            _comfy = null;
            return;
        }
        var proven = ProvenComfy();
        if (proven == null)
        {
            _log("The ComfyUI on port 8188 could not be proven to be this folder's, "
                 + "so it was left running.");
            return;
        }
        // ComfyUI has no shutdown endpoint: close its window if it
        // has one, give it a few seconds, then kill the proven PID
        // and its children so the VRAM really comes back.
        bool closed = false;
        try
        {
            using var process = Process.GetProcessById(proven.Identity.Pid);
            closed = SameProcess(process, proven) && process.CloseMainWindow();
        }
        catch { /* already gone, or no window to close */ }
        if (!closed || !await WaitForExitAsync(proven, TimeSpan.FromSeconds(3), ct))
            await KillAsync(proven, "ComfyUI", ct);
        else
            _log($"ComfyUI stopped (pid {proven.Identity.Pid}).");
        if (_comfy?.Pid == proven.Identity.Pid) _comfy = null;
    }

    /// Close means stop: backend first, so no job can start another
    /// ComfyUI pass, then ComfyUI.  Each half is best-effort and
    /// bounded -- a dead backend, an unproven process or a slow exit
    /// can never hang the exe or leave it holding the mutex.
    public async Task StopAllAsync()
    {
        try { await StopBackendAsync(); }
        catch (Exception e) { _log("Stopping the backend hit a problem: " + e.Message); }
        try { await StopComfyAsync(); }
        catch (Exception e) { _log("Stopping ComfyUI hit a problem: " + e.Message); }
    }

    /// A splash that never reached the main window cleans up only
    /// what this launch itself started.  In particular, cancelling
    /// or timing out while an update waits for a running job must
    /// not turn into the blind kill the wait exists to prevent, and
    /// a bad install.json must not stop orphans it never inspected.
    /// If an untracked backend still holds the port, even a ComfyUI
    /// started here is left alone: that backend may be using it,
    /// and the next launch can reuse it.
    public async Task StopStartedAsync()
    {
        try
        {
            if (TrackedPid(_backend) != null)
                await StopBackendAsync();
            else if (Launcher.PortOpen(Logic.AppPort))
            {
                if (TrackedPid(_comfy) != null)
                    _log("Startup did not finish and an existing backend still holds "
                         + "port 8765, so the ComfyUI started here was left running.");
                return;
            }
            if (TrackedPid(_comfy) != null)
                await StopComfyAsync();
        }
        catch (Exception e)
        {
            _log("Cleaning up after startup hit a problem: " + e.Message);
        }
    }

    /// A process this launch started that is no longer listening
    /// (hung, or still starting) is still this launch's to stop.
    private async Task StopTrackedAsync(Tracked? tracked, string what, CancellationToken ct)
    {
        if (tracked == null || TrackedPid(tracked) == null) return;
        if (Identity(tracked.Pid) is { } proven)
            await KillAsync(proven, what, ct);
    }

    /// The tracked PID, only while that exact process is alive: a
    /// start time that differs is a recycled PID, not ours.
    private int? TrackedPid(Tracked? tracked)
    {
        if (tracked?.StartUtc == null) return null;
        try
        {
            using var process = Process.GetProcessById(tracked.Pid);
            return !process.HasExited && StartUtc(process) == tracked.StartUtc
                ? tracked.Pid : null;
        }
        catch { return null; }
    }

    private static bool SameProcess(Process process, Proven proven) =>
        proven.StartUtc == null || StartUtc(process) == proven.StartUtc;

    private async Task<bool> WaitForExitAsync(Proven proven, TimeSpan limit, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < deadline)
        {
            if (!Alive(proven)) return true;
            await Task.Delay(150, ct);
        }
        return !Alive(proven);
    }

    private static bool Alive(Proven proven)
    {
        try
        {
            using var process = Process.GetProcessById(proven.Identity.Pid);
            return !process.HasExited && SameProcess(process, proven);
        }
        catch { return false; }
    }

    private async Task KillAsync(Proven proven, string what, CancellationToken ct)
    {
        try
        {
            using var process = Process.GetProcessById(proven.Identity.Pid);
            if (process.HasExited || !SameProcess(process, proven)) return;
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e)
        {
            _log($"PanGen's {what} (pid {proven.Identity.Pid}) could not be stopped: {e.Message}");
            return;
        }
        bool gone = await WaitForExitAsync(proven, TimeSpan.FromSeconds(5), ct);
        _log(gone
            ? $"PanGen's {what} stopped (pid {proven.Identity.Pid})."
            : $"PanGen's {what} (pid {proven.Identity.Pid}) was told to stop but is still exiting.");
    }

    // ---- who is listening, and what is it ----------------------------------
    // GetExtendedTcpTable for the owning PID (what Get-NetTCPConnection
    // reads, without shelling PowerShell), then the process image and
    // command line.  Every step can fail -- another user, a process
    // that just exited, Wine -- and every failure means unproven.

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort,
        int ipVersion, int tableClass, int reserved);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(
        IntPtr process, int flags, StringBuilder name, ref int size);
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr process, int informationClass, IntPtr information, int length, out int returnLength);

    private Proven? Listener(int port) =>
        ListeningPid(port) is { } pid ? Identity(pid) : null;

    private static int? ListeningPid(int port)
    {
        foreach (var (family, rowBytes, stateAt, portAt, pidAt) in new[]
                 {
                     (2, 24, 0, 8, 20),    // AF_INET, MIB_TCPROW_OWNER_PID
                     (23, 56, 48, 20, 52), // AF_INET6, MIB_TCP6ROW_OWNER_PID
                 })
        {
            try
            {
                int size = 0;
                // 3 = TCP_TABLE_OWNER_PID_LISTENER: listeners, with
                // PIDs.  The table can grow between sizing and
                // reading; ERROR_INSUFFICIENT_BUFFER (122) hands back
                // the new size, so ask again rather than giving up on
                // proof because another program opened a socket.
                GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 3, 0);
                for (int attempt = 0; attempt < 4 && size >= 4; attempt++)
                {
                    var buffer = Marshal.AllocHGlobal(size);
                    try
                    {
                        uint result = GetExtendedTcpTable(buffer, ref size, false, family, 3, 0);
                        if (result == 122) continue;
                        if (result != 0) break;
                        int count = Math.Clamp(Marshal.ReadInt32(buffer), 0, (size - 4) / rowBytes);
                        for (int i = 0; i < count; i++)
                        {
                            var row = IntPtr.Add(buffer, 4 + i * rowBytes);
                            if (Marshal.ReadInt32(row, stateAt) != 2) continue;   // MIB_TCP_STATE_LISTEN
                            int raw = Marshal.ReadInt32(row, portAt) & 0xFFFF;   // network byte order
                            int local = ((raw & 0xFF) << 8) | (raw >> 8);
                            if (local == port) return Marshal.ReadInt32(row, pidAt);
                        }
                        break;
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                }
            }
            catch { /* no table, no proof */ }
        }
        return null;
    }

    private static Proven? Identity(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited) return null;
            string? exe = null, commandLine = null;
            var handle = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (handle != IntPtr.Zero)
            {
                try
                {
                    var name = new StringBuilder(1024);
                    int size = name.Capacity;
                    if (QueryFullProcessImageName(handle, 0, name, ref size))
                        exe = name.ToString();
                    commandLine = CommandLine(handle);
                }
                finally { CloseHandle(handle); }
            }
            return new Proven(
                new NativeProcessIdentity(pid, process.ProcessName, exe, commandLine),
                StartUtc(process));
        }
        catch { return null; }
    }

    /// ProcessCommandLineInformation (60), a UNICODE_STRING.  No WMI,
    /// no PowerShell, and a failure is simply no command line.
    private static string? CommandLine(IntPtr handle)
    {
        try
        {
            NtQueryInformationProcess(handle, 60, IntPtr.Zero, 0, out int length);
            if (length <= 0) return null;
            var buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (NtQueryInformationProcess(handle, 60, buffer, length, out _) != 0)
                    return null;
                int bytes = Marshal.ReadInt16(buffer);
                var text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return bytes > 0 && text != IntPtr.Zero
                    ? Marshal.PtrToStringUni(text, bytes / 2) : null;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch { return null; }
    }
}
