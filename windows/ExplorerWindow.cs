using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace LocalGenerator;

/// Opening a folder in Explorer, in front.
///
/// This used to be the Python backend's os.startfile, and panhead2016
/// (2026-12-15) kept losing the window: "it puts windows explorer
/// in the background making it hard to find it if I have other
/// stuff open."  That is exactly what Windows does with a window
/// asked for by an invisible background process -- the backend has
/// no foreground rights, so Explorer opened behind everything.
/// The native window panhead2016 just clicked does have them, so the
/// opening happens here, and only here: every "Open output folder"
/// button (result card and batch queue; there are no other
/// folder-opening paths) comes through this one method.
///
/// Explorer itself decides new window versus new tab, as panhead2016 has
/// it set.  Afterwards the window actually showing the folder is
/// found through the shell and brought forward once, bounded to
/// the couple of seconds right after the click -- no topmost, no
/// flashing, nothing that steals focus later.
public static class ExplorerWindow
{
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);

    private const int SwRestore = 9;
    private const uint GaRoot = 2;

    /// Open the folder and bring its Explorer window to the front.
    /// Best-effort about the focusing only: if the shell will not
    /// enumerate its windows, Explorer was still asked from the
    /// foreground window, which is the part that was broken.
    public static async Task OpenFolderAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        var before = Showing(folder);
        string explorer = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "explorer.exe");
        var psi = new ProcessStartInfo(
            File.Exists(explorer) ? explorer : "explorer.exe")
        {
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(folder);   // quoted for us, spaces and all
        // Explorer hands the folder to the shell already running and
        // this process leaves at once, sometimes with a nonzero code
        // for a perfectly good open, so its exit is never judged.
        using (Process.Start(psi)) { }

        // The window can take a moment to exist, longer on a cold
        // shell.  Bounded, and only ever right after panhead2016's click.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2.5);
        while (true)
        {
            if (NativeExplorerFolder.PickWindow(Showing(folder), before)
                    is { } hwnd && hwnd != 0)
            {
                // A Windows 11 tab is a child of the Explorer window;
                // the root is what comes forward.
                var root = GetAncestor((IntPtr)hwnd, GaRoot);
                if (root == IntPtr.Zero) root = (IntPtr)hwnd;
                if (IsIconic(root)) ShowWindow(root, SwRestore);
                SetForegroundWindow(root);
                return;
            }
            if (DateTime.UtcNow >= deadline) return;
            await Task.Delay(100);
        }
    }

    /// Open the folder with this exact file selected, from the
    /// foreground window like OpenFolderAsync.  A missing file
    /// opens its folder instead of an Explorer error.
    public static async Task ShowFileAsync(string file)
    {
        if (!File.Exists(file))
        {
            await OpenFolderAsync(Path.GetDirectoryName(file) ?? ".");
            return;
        }
        string explorer = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "explorer.exe");
        var psi = new ProcessStartInfo(
            File.Exists(explorer) ? explorer : "explorer.exe")
        {
            UseShellExecute = false,
            Arguments = "/select,\"" + file + "\"",
        };
        using (Process.Start(psi)) { }
        await Task.Delay(150);
    }

    /// Handles of the shell windows showing exactly this folder.
    /// Empty if the shell cannot be asked -- never an error panhead2016
    /// has to read about a folder that did open.
    private static List<long> Showing(string folder)
    {
        var found = new List<long>();
        object? shell = null;
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return found;
            shell = Activator.CreateInstance(type);
            if (shell == null) return found;
            foreach (dynamic window in ((dynamic)shell).Windows())
            {
                try
                {
                    string? location = window.LocationURL as string;
                    if (NativeExplorerFolder.SameFolder(location, folder))
                        found.Add(Convert.ToInt64(window.HWND));
                }
                catch { /* a window closing while we look, or not a folder */ }
            }
        }
        catch { /* no shell to ask; Explorer was still opened in front */ }
        finally
        {
            if (shell != null && Marshal.IsComObject(shell))
                Marshal.ReleaseComObject(shell);
        }
        return found;
    }
}
