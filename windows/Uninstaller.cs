using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalGenerator;

/// Removes the program and its shortcuts. ComfyUI, the models, downloads,
/// output, app-data and install.json stay unless the user explicitly ticks the
/// opt-in box — tens of gigabytes should never vanish by default.
public sealed class UninstallerForm : Form
{
    private readonly string _root = Paths.ExeDir;
    private readonly CheckBox _everything = Theme.Check(
        "Also delete ComfyUI, models, downloads, this install's output and app-data\r\n" +
        "(history, prompts, queue, wallpaper upscale data and copied originals, and generated pictures — cannot be undone)");
    private bool _removing;

    public UninstallerForm()
    {
        Theme.Style(this);
        Text = "Uninstall " + Logic.DisplayName;
        Ui.Window(this, 580, 360, 420, 300);

        var title = Theme.Label("Uninstall " + Logic.DisplayName + "?", 16f, bold: true);
        var body = Theme.Label(
            $"Folder: {_root}\r\n\r\n" +
            "This removes the native program, its app files, and the desktop / " +
            "Start Menu shortcuts. ComfyUI, your models, downloads, output, app-data and install.json " +
            "are kept, so reinstalling later does not re-download anything. A custom output folder you chose in PanGen is never deleted by the uninstaller, even with the box below ticked.\r\n\r\n" +
            "Close PanGen first — closing it stops its backend and ComfyUI too.",
            10f, muted: true);
        // _everything stays unchecked by default, on purpose

        var cancel = Theme.Button("Cancel");
        cancel.Click += (_, _) => Close();
        var go = Theme.Button("Uninstall", primary: true);
        go.Click += async (_, _) => { go.Enabled = false; try { await RemoveAsync(); } finally { if (!IsDisposed) go.Enabled = true; } };
        var scroll = new BufferedPanel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Bg };
        scroll.Controls.AddRange(new Control[] { title, body, _everything });
        var bottom = NativeUi.Row(DockStyle.Bottom, new Padding(20, 10, 20, 10), alignRight: true);
        bottom.BackColor = Theme.Panel;
        bottom.Controls.AddRange(new Control[] { cancel, go }); // primary at the right edge
        Controls.Add(scroll); Controls.Add(bottom);
        void Layout()
        {
            if (scroll.Width <= 0) return;
            scroll.AutoScrollPosition = Point.Empty;
            int x = Ui.Px(this, 28), width = scroll.Width - SystemInformation.VerticalScrollBarWidth - 2 * x, y = Ui.Px(this, 22);
            foreach (Control c in new Control[] { title, body, _everything })
            {
                c.Width = width;
                if (c is ResponsiveLabel l) l.FitHeight();
                if (c is ResponsiveCheckBox k) k.FitHeight();
                c.SetBounds(x, y, width, c.Height);
                y += c.Height + Ui.Px(this, 12);
            }
            scroll.AutoScrollMinSize = new Size(0, y);
            Ui.Repaint(scroll);
        }
        scroll.Resize += (_, _) => Layout();
        Shown += (_, _) => Layout();
        DpiChanged += (_, _) => BeginInvoke(Layout);
        Layout();
        CancelButton = cancel;
        FormClosing += (_, e) =>
        {
            // Deletion is already running off-thread; closing the
            // window over it would only lose the result message.
            if (_removing) e.Cancel = true;
        };
    }

    private async Task RemoveAsync()
    {
        if (_removing) return;
        _removing = true;
        try { await RemoveCoreAsync(); }
        finally { _removing = false; }
    }

    private async Task RemoveCoreAsync()
    {
        if (_everything.Checked &&
            MessageBox.Show(this,
                "Really delete ComfyUI, the models, downloads, the output folder inside this install and " +
                "app-data (history, saved prompts, the batch queue, wallpaper upscale data and copied originals) as well?\n\n" +
                "A custom output folder elsewhere is not touched. This cannot be undone.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        // Live check, proven processes only: deleting app files
        // under a running backend is how an uninstall half-works.
        bool running = await Task.Run(() =>
            new PanGenProcesses(_root, _ => { }).OwnProcessesRunning());
        if (running)
        {
            MessageBox.Show(this,
                "PanGen is still running from this folder. Close PanGen first — "
                + "closing stops its backend and ComfyUI — then uninstall. Nothing was removed.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var log = new FileLog(_root, "uninstall.log");
        var problems = new List<string>();
        bool everything = _everything.Checked;
        void Try(string what, Action a)
        {
            try { a(); log.Write("removed " + what); }
            catch (Exception e) { problems.Add($"{what}: {e.Message}"); log.Write($"FAILED {what}: {e.Message}"); }
        }
        void DeleteFile(string p) { if (File.Exists(p)) Try(p, () => File.Delete(p)); }
        void DeleteDir(string p) { if (Directory.Exists(p)) Try(p, () => Directory.Delete(p, recursive: true)); }

        // Tens of gigabytes can take a while; the window stays alive.
        await Task.Run(() =>
        {
            DeleteFile(Paths.DesktopShortcut);
            DeleteDir(Paths.StartMenuDir);
            Install.RemoveOldShortcuts(log.Write); // no old-name launcher left behind
            Install.UnregisterUninstall(); // new and old Apps entries

            // Program files only: the payload's own files, by name/pattern.
            DeleteDir(Path.Combine(_root, "app"));
            // By exact name, never "*.bat": someone may have installed into a
            // folder that holds scripts of their own.
            foreach (var name in new[]
            {
                "Install.bat", "Start PanGen.bat", "Stop PanGen.bat",
                "Start Wallpaper Generator.bat", "Stop Wallpaper Generator.bat",
                "Download Qwen Model.bat", "Update Best Model.bat",
                "install.ps1", "start.ps1", "stop.ps1", "Download-Qwen.ps1", "Update-Best-Model.ps1",
                "README.md", "CHANGELOG.md",
            }) DeleteFile(Path.Combine(_root, name));
            // A leftover old-name launcher is this program's too (never the
            // exe currently running; that one deletes itself below).
            var oldExe = Path.Combine(_root, Logic.OldAppName + ".exe");
            if (!string.Equals(Path.GetFullPath(oldExe), Path.GetFullPath(Paths.ExePath),
                    StringComparison.OrdinalIgnoreCase))
                DeleteFile(oldExe);

            if (everything)
            {
                var comfy = Install.FindComfyDir(_root);
                if (comfy != null)
                {
                    // The portable wrapper folder, but only when it is inside
                    // this install — never chase a ComfyUI elsewhere on disk.
                    var parent = Path.GetDirectoryName(comfy);
                    var victim = parent != null && IsInside(parent, _root) && !Same(parent, _root) ? parent : comfy;
                    if (IsInside(victim, _root)) DeleteDir(victim);
                    else problems.Add($"ComfyUI is outside this folder ({comfy}) and was left alone.");
                }
                DeleteDir(Path.Combine(_root, "ComfyUI_windows_portable"));
                DeleteDir(Path.Combine(_root, "ComfyUI"));
                DeleteDir(Path.Combine(_root, "downloads"));
                DeleteDir(Path.Combine(_root, "output"));
                // History, saved prompts and the saved batch queue. Only in
                // this explicit opt-in: by default app-data is kept, like the
                // models and output, so a reinstall loses nothing.
                DeleteDir(Path.Combine(_root, "app-data"));
                DeleteFile(Path.Combine(_root, "install.json"));
            }
        });

        // A running exe cannot delete itself: a detached cmd waits a few
        // seconds for us to exit, then deletes it (and the folder, only if
        // everything was removed and it is empty).
        var exe = Paths.ExePath;
        // Retry: antivirus or a slow exit can hold the exe for a
        // few seconds, and one del three seconds out used to lose.
        var script = string.Join(" & ", Enumerable.Range(0, 8).Select(_ =>
            $"ping 127.0.0.1 -n 3 >nul & if exist \"{exe}\" del /f /q \"{exe}\""));
        if (everything)
            script += $" & rmdir /s /q \"{Path.Combine(_root, "logs")}\" & rmdir \"{_root}\"";
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", "/c " + script)
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() });
        }
        catch (Exception e) { problems.Add("the exe itself: " + e.Message); }

        MessageBox.Show(this,
            (problems.Count == 0
                ? "PanGen was uninstalled."
                : "PanGen was mostly uninstalled. These could not be removed " +
                  "(usually because something is still running):\n\n" + string.Join("\n", problems)) +
            (everything ? "" : "\n\nYour ComfyUI, models, downloads, output, app-data and install.json were kept."),
            Text, MessageBoxButtons.OK,
            problems.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        _removing = false;
        Close();
    }

    private static bool Same(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'),
                      StringComparison.OrdinalIgnoreCase);
    private static bool IsInside(string path, string root) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(root).TrimEnd('\\') + "\\",
                                           StringComparison.OrdinalIgnoreCase) || Same(path, root);
}
