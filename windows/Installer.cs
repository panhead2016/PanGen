using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalGenerator;

/// A real GUI installer, not a script wrapper: folder, detected GPU,
/// model packs with a live download total, licence gates only for the
/// packs actually selected, byte-real progress, resumable parallel
/// downloads, shortcuts, and a Launch button at the end.
/// Existing installs are reused: finished files are skipped by exact
/// size, partials resume, and models/output are never deleted.
public sealed class InstallerForm : Form
{
    private enum State { Options, Installing, Finished, Failed }
    private State _state = State.Options;

    private readonly BufferedPanel _options = new()
    {
        Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Bg,
    };
    private bool _layingOut;
    private readonly List<(Control Control, int Gap)> _rows = new();
    private Panel _folderRow = null!;
    private Button _browse = null!;
    private Panel _fluxRow = null!;
    private int S(int logical) => Ui.Px(this, logical);
    private readonly BufferedPanel _progressPanel = new() { Dock = DockStyle.Fill, Visible = false, BackColor = Theme.Bg };
    private readonly TextBox _folder = new();
    private readonly Label _folderNote = Theme.Label("", 9.5f, muted: true);
    private readonly Label _gpuNote = Theme.Label("", 9.5f, muted: true);
    // Same owner-drawn dark combo as the main window; a plain
    // ComboBox kept the system white border and arrow (rendered
    // 2026-12-14).
    private readonly ComboBox _profile = NativeUi.Combo();
    private readonly Dictionary<Pack, CheckBox> _packs = new();
    private readonly Label _total = Theme.Label("", 11f, bold: true);
    private readonly Label _licenceHead = Theme.Label("Licences for the packs you picked", 11f, bold: true);
    private readonly CheckBox _fluxLicence = Theme.Check(
        "I accepted the FLUX.1-dev Non-Commercial License on the official Hugging Face page.\r\n" +
        "The GGUF conversion used here does not remove those terms.");
    private readonly Button _fluxPage = Theme.Button("Copy licence link");
    private readonly CheckBox _qwenLicence = Theme.Check(
        "I understand Qwen 2.1 Outpaint is under the Qwen Research License — non-commercial use only.");
    private readonly CheckBox _klein9bLicence = Theme.Check(
        "I accepted the FLUX Non-Commercial License for FLUX.2 Klein 9B on the official Hugging Face page — non-commercial use only.");
    private readonly CheckBox _krea2Licence = Theme.Check(
        "I understand Krea 2 is under the Krea Community License and have read its terms on the official page.");
    private readonly CheckBox _ideogramLicence = Theme.Check(
        "I accepted the Ideogram 4.6 Non-Commercial License on the official Hugging Face page.");
    private readonly CheckBox _upscaleLicence = Theme.Check(
        "I understand the Remacri upscaler is CC BY-NC-SA 4.0 — personal, non-commercial use only.\r\n" +
        "(The other upscaler, RealESRGAN, is BSD-3-Clause and has no such restriction.)");
    private readonly CheckBox _desktop = Theme.Check("Desktop shortcut");
    private readonly CheckBox _startMenu = Theme.Check("Start Menu shortcuts (including Uninstall)");
    private readonly Label _status = Theme.Label("", 12f, bold: true);
    private readonly Label _detail = Theme.Label("", 9.5f, muted: true);
    private readonly NativeProgressBar _bar = new();
    private readonly Button _logsButton = Theme.Button("Show logs");
    private bool _logsShown;
    private readonly TextBox _logBox = new();
    private readonly Button _primary = new PanPlayButton("Install", "skillet") { Primary = true, GrayWhenDisabled = true };
    private readonly Button _secondary = Theme.Button("Close");
    private readonly System.Windows.Forms.Timer _folderTimer = new() { Interval = 500 };

    private (string Name, int VramMib) _gpu;
    private bool _applying;
    private bool _needsComfy = true;
    private CancellationTokenSource? _cts;
    private readonly ProgressGate _gate = new();
    // (tick, bytes done) samples for the live speed/ETA, UI thread only:
    // Bytes and Phase both reach it through BeginInvoke.
    private readonly List<(long Time, long Done)> _speedSamples = new();
    private FileLog? _fileLog;
    private string _installedRoot = "";
    private string? _progressGeometry;
    private string? _profileRestoredFor;
    private bool _packsTouched;
    private string? _installedTickedFor;
    private readonly Button _allModels = Theme.Button("All models");
    private Panel _allRow = null!;
    // The install Setup registered last time (1.5.1), read once.
    // Its version is only ever claimed for that exact folder.
    private readonly RegisteredInstall? _registered = Install.Registered();
    private bool _folderRefused;
    // The current verdict's own words, and the label that repeats
    // a refusal directly above the Install button (2.2.5): the
    // folder note sits at the top of a scrolling panel and was
    // scrolled out of view exactly when it mattered, while the
    // disabled Install still painted live.  The label is docked
    // with the footer, so it cannot scroll away.
    private string _folderVerdictText = "";
    private readonly Label _refusalNote = Theme.Label("", 10f);

    public InstallerForm()
    {
        Theme.Style(this);
        Text = Logic.AppName + " Setup";
        Ui.Window(this, 880, 800, 560, 480);

        _gpu = Install.DetectGpu();
        BuildOptions();
        BuildProgress();

        // Docked footer row (UiLayout.cs RowPanel): Install/Close are
        // always reachable, whatever the DPI or window height, and the
        // row re-wraps itself when Install becomes "Launch PanGen".
        // Right-aligned, primary last, so the primary action sits at
        // the right edge.
        var bottom = NativeUi.Row(DockStyle.Bottom, new Padding(24, 12, 24, 12), alignRight: true);
        bottom.BackColor = Theme.Panel;
        _primary.Click += async (_, _) => await PrimaryAsync();
        _secondary.Click += (_, _) =>
        {
            if (_state == State.Installing) { _cts?.Cancel(); _secondary.Enabled = false; _status.Text = "Cancelling… partial downloads are kept and will resume."; }
            else Close();
        };
        bottom.Controls.AddRange(new Control[] { _secondary, _primary });
        // The refusal line docks directly above the footer row:
        // added before `bottom` so it claims the strip above it,
        // and visible only while a folder verdict refuses.
        _refusalNote.Dock = DockStyle.Bottom;
        _refusalNote.BackColor = Theme.Panel;
        _refusalNote.Padding = new Padding(24, 10, 24, 2);
        _refusalNote.Visible = false;
        Controls.Add(_options); Controls.Add(_progressPanel);
        Controls.Add(_refusalNote); Controls.Add(bottom);
        Resize += (_, _) => RefreshRefusalNote();
        _options.Resize += (_, _) => LayoutOptions();
        Shown += (_, _) => { LayoutOptions(); LayoutProgress(); };
        _progressPanel.Resize += (_, _) => LayoutProgress();
        DpiChanged += (_, _) => BeginInvoke(() => { LayoutOptions(); LayoutProgress(); });

        // Priority (InstallDetection.ChooseInstallDir): an install
        // beside Setup, then the registered install -- a custom
        // folder is remembered at last -- then the AppData defaults,
        // the old-name one reused in place, then a fresh folder.
        _folder.Text = InstallDetection.ChooseInstallDir(Paths.ExeDir, Install.HasInstall(Paths.ExeDir),
            _registered,
            Paths.OldDefaultInstallDir, Install.HasInstall(Paths.OldDefaultInstallDir),
            Paths.DefaultInstallDir, Install.HasInstall(Paths.DefaultInstallDir));
        _folderTimer.Tick += (_, _) => { _folderTimer.Stop(); RefreshFolder(); };
        _folder.TextChanged += (_, _) => { _folderTimer.Stop(); _folderTimer.Start(); };
        FormClosing += (_, e) =>
        {
            // The X mid-install means cancel, not vanish while a
            // download thread is still writing: partials are kept,
            // the terminal screen says so, then Close really closes.
            if (_state != State.Installing) return;
            e.Cancel = true;
            _cts?.Cancel();
            _secondary.Enabled = false;
            _status.Text = "Cancelling… partial downloads are kept and will resume.";
        };
        ApplyProfileDefaults(Logic.ProfileForVram(_gpu.VramMib));
        RefreshFolder();
    }

    // Heights are never supplied here any more: text is measured at the
    // real width/font in LayoutOptions, fields size to their font.
    private void Add(Control c, int spaceAfter = 6)
    {
        _rows.Add((c, spaceAfter));
        _options.Controls.Add(c);
    }

    private void LayoutOptions()
    {
        // Rows live directly in the scroll panel and AutoScrollMinSize
        // carries the total: no intermediate column can clip them (the
        // blank-Setup bug).  Scrollbar width is always reserved, so a
        // scrollbar appearing can never trigger a resize loop.
        if (_layingOut || _options.Width <= 0) return;
        _layingOut = true;
        try
        {
            int scrollY = -_options.AutoScrollPosition.Y;
            _options.AutoScrollPosition = Point.Empty;
            int available = _options.Width - SystemInformation.VerticalScrollBarWidth;
            int margin = S(32);
            int width = LayoutLogic.ContentWidth(available, margin, S(920));
            int x = LayoutLogic.ContentLeft(available, margin, width);
            var heights = new int[_rows.Count];
            var stackRows = new List<(int, int, bool)>();
            for (int i = 0; i < _rows.Count; i++)
            {
                var (c, gap) = _rows[i];
                int height = 0;
                if (c.Visible)
                {
                    if (c == _folderRow)
                    {
                        var browseSize = Ui.ButtonSize(_browse, width);
                        height = Math.Max(browseSize.Height, Ui.FieldHeight(_folder));
                        _browse.SetBounds(width - browseSize.Width, 0, browseSize.Width, height);
                        _folder.SetBounds(0, 0, Math.Max(S(160), width - browseSize.Width - S(12)), height);
                    }
                    else if (c == _allRow)
                    {
                        var size = Ui.ButtonSize(_allModels, width);
                        height = size.Height;
                        _allModels.SetBounds(0, 0, Math.Min(size.Width, width), height);
                    }
                    else if (c == _fluxRow)
                    {
                        var size = Ui.ButtonSize(_fluxPage, Math.Max(1, width - S(26)));
                        height = size.Height;
                        _fluxPage.SetBounds(S(26), 0, Math.Min(size.Width, width - S(26)), height);
                    }
                    else if (c is ComboBox or TextBox)
                        height = Ui.FieldHeight(c);
                    else
                    {
                        c.Width = width;
                        if (c is ResponsiveLabel l) l.FitHeight();
                        if (c is ResponsiveCheckBox k) k.FitHeight();
                        height = c.Height;
                    }
                }
                heights[i] = height;
                stackRows.Add((height, S(gap), c.Visible));
            }
            var (tops, total) = LayoutLogic.Stack(stackRows, S(18), S(18));
            for (int i = 0; i < _rows.Count; i++)
                // The graphics-card select is capped and left-aligned;
                // text rows and the folder path may use the column.
                _rows[i].Control.SetBounds(x, tops[i],
                    _rows[i].Control is ComboBox
                        ? Math.Min(S(660), width) : width,
                    heights[i]);
            _options.AutoScrollMinSize = new Size(0, total);
            _options.AutoScrollPosition = new Point(0,
                Math.Clamp(scrollY, 0, Math.Max(0, total - _options.ClientSize.Height)));
        }
        finally { _layingOut = false; }
        Ui.Repaint(_options);
    }

    private void LayoutProgress()
    {
        if (_progressPanel.ClientSize.Width <= 0) return;
        int margin = S(32);
        int width = LayoutLogic.ContentWidth(_progressPanel.ClientSize.Width, margin, S(1100));
        int x = LayoutLogic.ContentLeft(_progressPanel.ClientSize.Width, margin, width);
        int y = S(24);
        _status.Width = width; ((ResponsiveLabel)_status).FitHeight();
        _status.SetBounds(x, y, width, _status.Height); y += _status.Height + S(10);
        _bar.SetBounds(x, y, width, S(20)); y += S(32);
        _detail.Width = width; ((ResponsiveLabel)_detail).FitHeight();
        _detail.SetBounds(x, y, width, _detail.Height); y += _detail.Height + S(12);
        // Clean progress by default: status, bar and the byte line.
        // The log itself lives behind Show logs (2026-12-16), and a
        // failure opens it without being asked.
        var logsSize = Ui.ButtonSize(_logsButton, width);
        _logsButton.SetBounds(x, y, logsSize.Width, logsSize.Height);
        y += logsSize.Height + S(12);
        _logBox.Visible = _logsShown;
        if (_logsShown)
            _logBox.SetBounds(x, y, width,
                Math.Max(S(100), _progressPanel.ClientSize.Height - y - S(20)));
        _progressGeometry = ProgressGeometry();
        Ui.Repaint(_progressPanel);   // host background only, never the log box
    }

    /// Download callbacks arrive constantly; only a wrapped-height,
    /// size or DPI change may relayout Setup's progress screen.  A
    /// normal byte tick updates the bar and the detail text alone.
    private string ProgressGeometry()
    {
        int margin = S(32);
        int width = LayoutLogic.ContentWidth(_progressPanel.ClientSize.Width, margin, S(1100));
        return string.Join("|", _progressPanel.ClientSize.Width,
            _progressPanel.ClientSize.Height, DeviceDpi,
            Ui.MeasureHeight(_status, _status.Text, width),
            Ui.MeasureHeight(_detail, _detail.Text, width), _logsShown);
    }

    private void LayoutProgressIfGeometryChanged()
    {
        if (ProgressGeometry() != _progressGeometry) LayoutProgress();
    }

    private void BuildOptions()
    {
        Add(Theme.Label("🍳  Welcome to " + Logic.AppName, 22f, bold: true));
        Add(Theme.Label("Version " + Logic.Version, 9.5f, muted: true));
        Add(Theme.Label("Wallpapers, logo editing and image creation that run entirely on this PC. " +
                        "Nothing is uploaded anywhere. You need a current Nvidia driver.", 10f, muted: true));
        Add(Theme.Label("●  Where it lives      ●  Graphics card      ●  Models", 10f, bold: true));

        Add(Theme.Label("1 — Where it lives", 13f, bold: true));
        _folderRow = new BufferedPanel();
        var row = _folderRow;
        _folder.BackColor = Theme.Panel; _folder.ForeColor = Theme.Text;
        _folder.BorderStyle = BorderStyle.FixedSingle; _folder.Font = Theme.Font();
        _browse = Theme.Button("Browse…");
        var browse = _browse;
        browse.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog
            { Description = "Choose the PanGen folder. An existing install there will be reused.", UseDescriptionForTitle = true };
            if (Directory.Exists(_folder.Text)) d.SelectedPath = _folder.Text;
            if (d.ShowDialog(this) == DialogResult.OK) { _folder.Text = d.SelectedPath; RefreshFolder(); }
        };
        row.Controls.AddRange(new Control[] { _folder, browse });
        Add(row);
        Add(_folderNote);

        Add(Theme.Label("2 — Graphics card (auto-detected)", 13f, bold: true));
        _gpuNote.Text = Logic.GpuProfileNote(_gpu.Name, _gpu.VramMib,
            Logic.ProfileForVram(_gpu.VramMib));
        Add(_gpuNote);
        _profile.Items.AddRange(new object[]
        {
            "16 GB card — Qwen wallpapers and Edit",
            "12 GB card — Klein Edit/Create, optional Qwen Edit, no Qwen wallpaper",
            "8 GB card — Fast only (32 GB RAM recommended)",
        });
        _profile.SelectedIndexChanged += (_, _) => { if (!_applying) ApplyProfileDefaults(Profile); };
        Add(_profile);

        Add(Theme.Label("3 — Models (only what you need)", 13f, bold: true));
        Add(Theme.Label("Only what you tick is downloaded. Run Setup again any time to add more — finished files are skipped.",
            9.5f, muted: true));
        _allModels.Click += (_, _) =>
        {
            // Every pack in one click, all FLUX.1 quantizations
            // included -- even ones this profile would not offer by
            // default. Licences are never ticked for you: the licence
            // boxes below are shown and the first unticked one is
            // scrolled to and focused.
            _packsTouched = true;
            foreach (var c in _packs.Values) { c.Enabled = true; c.Checked = true; }
            RefreshTotal();
            var licence = new[] { _fluxLicence, _qwenLicence, _klein9bLicence, _krea2Licence, _ideogramLicence, _upscaleLicence }
                .FirstOrDefault(c => c.Visible && !c.Checked);
            if (licence != null)
            {
                _options.ScrollControlIntoView(_licenceHead);
                licence.Focus();
            }
        };
        _allRow = new BufferedPanel { Name = "allModelsRow" };
        _allRow.Controls.Add(_allModels);
        Add(_allRow);

        void PackBox(Pack p, string text)
        {
            var c = Theme.Check(text);
            c.CheckedChanged += (_, _) =>
            {
                if (!_applying) _packsTouched = true;
                RefreshTotal();
            };
            _packs[p] = c; Add(c, 4);
        }
        PackBox(Pack.Qwen, "Qwen 2.1 Outpaint — wallpapers + smarter Edit, 16 GB only   ·   ~17.6 GB\r\n" +
                           "Edit and Cut out a logo from the base model, plus Qwen v2 · Recommended wallpapers by default, the Qwen v2 · Original fallback and Qwen v1 · Big zoom-out (test). Qwen Research License (non-commercial).");
        PackBox(Pack.QwenEdit, "Qwen 2.1 Edit (12GB) — optional, unticked   ·   17.29 GB\r\n" +
                               "Smarter Edit and Cut out a logo only, about 1 MP and slow; no Qwen wallpaper. Measured on real RTX 3060 12 GB cards with 32 GB RAM (16 GB RAM untested), not yet run in PanGen on a real GPU. Qwen Research License (non-commercial).");
        PackBox(Pack.Klein, "FLUX.2 Klein 4B — fast Edit + Create, recommended   ·   ~12.5 GB\r\n" +
                            "Fast edits, screenshots and logos, and Create. Apache 2.0, no licence gate.");
        PackBox(Pack.Klein9B, "FLUX.2 Klein 9B — Wallpaper engine, 16 GB only   ·   ~18.4 GB\r\n" +
                              "A third way to extend wallpapers: one pass over the whole canvas on ComfyUI's official outpainting template, original photo composited back. FLUX Non-Commercial License (non-commercial).");
        PackBox(Pack.Krea2, "Krea 2 Wallpaper (community outpaint LoRA) — Wallpaper engine, 16 GB only   ·   ~19.2 GB\r\n" +
                            "A fourth way to extend wallpapers: Krea 2 Turbo with the community krea2-outpaint LoRA (registered outpainting), original photo composited back. A young community adapter, not an official Krea route. Krea Community License.");
        PackBox(Pack.Ideogram, "Ideogram 4.6 Wallpaper — Wallpaper engine, 16 GB only   ·   ~19.1 GB\r\n" +
                               "A sixth way to extend wallpapers: Ideogram's precise-editing model, one 12-step pass, original photo composited back. The text encoder runs on CPU on 16 GB, so it starts slower. Ideogram 4.6 Non-Commercial License (gated).");
        PackBox(Pack.IdeogramGgufQ6, "Ideogram 4.6 GGUF Q6_K — the 16 GB route, 16 GB only   ·   ~18.9 GB\r\n" +
                               "The same Ideogram 4.6 engine on molbal's GGUF build (ungated) through the ComfyUI-GGUF fork's Dynamic VRAM loader, so the backbone and encoder take turns in VRAM instead of the encoder living on CPU — the route that makes Ideogram run properly on a 16 GB card. Shares the encoder, Magic Prompt LoRA and VAE above (counted once). Ideogram 4.6 Non-Commercial License (the shared LoRA is gated).");
        PackBox(Pack.IdeogramGgufQ4, "Ideogram 4.6 GGUF Q4_K_M — lighter 16 GB route, 16 GB only   ·   ~17.4 GB\r\n" +
                               "The smaller GGUF build (6.88 GB backbone) through the same Dynamic VRAM loader. Pick it when the disk or the download matters more than the last of the fine detail. Shares the encoder, Magic Prompt LoRA and VAE above (counted once). Ideogram 4.6 Non-Commercial License (the shared LoRA is gated).");
        PackBox(Pack.Moss, "MOSS AnyPaint Wallpaper — Wallpaper engine, 16 GB only   ·   ~16.7 GB\r\n" +
                               "A seventh way to extend wallpapers: MOSS-Image-Base with the community AnyPaint adapter holds known pixels during sampling, original photo composited back. Unofficial adapter; reads the source through a 384 px reference. Apache 2.0, no licence gate.");
        PackBox(Pack.FillQ6, "FLUX.1 Fill Q6_K — required for masked/brush edits (16 GB; may spill on 12 GB)   ·   9.9 GB + shared ~5.7 GB\r\n" +
                             "Repaint just the masked area; also the FLUX wallpaper fallback. Qwen can't do masked edits.");
        PackBox(Pack.FillQ8, "FLUX.1 Fill Q8_0 — optional   ·   12.7 GB\r\n" +
                             "Higher precision, but may crawl or spill to RAM on 16 GB. Q6_K is the one masked edits need.");
        PackBox(Pack.FillQ3, "FLUX.1 Fill Q3_K_S — required for masked/brush edits (8/12 GB)   ·   5.2 GB + shared ~5.7 GB\r\n" +
                             "The small-card Fill model: masked/brush edits and wallpapers on 8/12 GB cards.");
        PackBox(Pack.Upscale, "AI Upscale — recommended, tiny   ·   ~134 MB\r\n" +
                              "RealESRGAN (BSD-3-Clause) + Remacri (CC BY-NC-SA 4.0, personal/non-commercial) 4x upscalers.");
        PackBox(Pack.BackgroundRemoval, "AI Background Removal — recommended   ·   ~224 MB + CPU onnxruntime\r\n" +
                                        "BiRefNet (MIT) cut-outs, run on the CPU. No licence gate.");
        Add(_total);

        Add(_licenceHead);
        Add(_fluxLicence);
        _fluxPage.Click += (_, _) =>
        {
            // Copy, never open: this program launches no browser and no
            // web page, not even for a licence. The address is also in
            // the README.
            try { Clipboard.SetText(Catalog.FluxLicenceUrl); _fluxPage.Text = "Licence link copied"; }
            catch { _fluxPage.Text = "Link is in the README"; }
            LayoutOptions(); // the label changed; its measured width did too
        };
        _fluxRow = new BufferedPanel { Name = "fluxPageRow" };
        var pageRow = _fluxRow;
        pageRow.Controls.Add(_fluxPage);
        Add(pageRow);
        Add(_qwenLicence);
        Add(_klein9bLicence);
        Add(_krea2Licence);
        Add(_ideogramLicence);
        Add(_upscaleLicence);

        Add(Theme.Label("Shortcuts", 11f, bold: true));
        _desktop.Checked = true; _startMenu.Checked = true;
        Add(_desktop);
        Add(_startMenu);
        Add(Theme.Label("Setup and the app are not code-signed, so Windows SmartScreen may warn the first time: " +
                        "More info → Run anyway. PanGen is its own native Windows app — no browser. " +
                        "ComfyUI and a local backend run behind the scenes; the models download separately, only what you tick above.",
            9f, muted: true), 4);
    }

    private void BuildProgress()
    {
        _logBox.Multiline = true; _logBox.ReadOnly = true; _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.BackColor = Theme.Panel; _logBox.ForeColor = Theme.Muted;
        _logBox.BorderStyle = BorderStyle.None; _logBox.Font = new Font("Consolas", 9f);
        Theme.DarkScrollbars(_logBox);
        _logBox.Visible = false;
        _logsButton.Click += (_, _) => SetLogs(!_logsShown);
        _progressPanel.Controls.AddRange(new Control[] { _status, _bar, _detail, _logsButton, _logBox });
    }

    private void SetLogs(bool shown)
    {
        _logsShown = shown;
        _logsButton.Text = shown ? "Hide logs" : "Show logs";
        LayoutProgress();
        if (shown) { _logBox.SelectionStart = _logBox.TextLength; _logBox.ScrollToCaret(); }
    }

    private string Profile => _profile.SelectedIndex switch { 0 => "16gb", 1 => "12gb", _ => "8gb" };
    private HashSet<Pack> Selected => _packs.Where(kv => kv.Value.Checked).Select(kv => kv.Key).ToHashSet();

    private void ApplyProfileDefaults(string profile, bool keepTouchedPacks = false)
    {
        _applying = true;
        _profile.SelectedIndex = profile switch { "16gb" => 0, "12gb" => 1, _ => 2 };
        if (!keepTouchedPacks)
        {
            var defaults = Logic.DefaultPacks(profile);
            foreach (var (p, c) in _packs) c.Checked = defaults.Contains(p);
        }
        _packs[Pack.Qwen].Enabled = profile == "16gb"; // wallpaper stays 16 GB
        _packs[Pack.Klein9B].Enabled = profile == "16gb"; // 9B engine: 16 GB only, like Qwen wallpaper
        if (profile != "16gb") _packs[Pack.Klein9B].Checked = false;
        _packs[Pack.Krea2].Enabled = profile == "16gb"; // Krea 2 Turbo int8 alone exceeds a 12 GB card
        if (profile != "16gb") _packs[Pack.Krea2].Checked = false;
        _packs[Pack.Ideogram].Enabled = profile == "16gb"; // int8 pair is a 24 GB set; CPU encoder on 16 GB
        if (profile != "16gb") _packs[Pack.Ideogram].Checked = false;
        _packs[Pack.IdeogramGgufQ6].Enabled = profile == "16gb"; // GGUF route is the 16 GB fix; pointless below it
        if (profile != "16gb") _packs[Pack.IdeogramGgufQ6].Checked = false;
        _packs[Pack.IdeogramGgufQ4].Enabled = profile == "16gb";
        if (profile != "16gb") _packs[Pack.IdeogramGgufQ4].Checked = false;
        _packs[Pack.Moss].Enabled = profile == "16gb"; // Base + encoder is a 16 GB set
        if (profile != "16gb") _packs[Pack.Moss].Checked = false;
        _packs[Pack.QwenEdit].Enabled = profile == "12gb";
        if (profile != "12gb") _packs[Pack.QwenEdit].Checked = false;
        // Q8 below 16 GB is a spill with a download attached; the
        // backend catalog is unchanged, Setup simply does not offer it.
        _packs[Pack.FillQ8].Enabled = profile == "16gb";
        if (profile != "16gb")
        {
            _packs[Pack.Qwen].Checked = false;
            _packs[Pack.FillQ8].Checked = false;
        }
        _applying = false;
        _gpuNote.Text = Logic.GpuProfileNote(_gpu.Name, _gpu.VramMib, profile);
        RefreshTotal();
    }

    private void RefreshFolder()
    {
        var root = _folder.Text.Trim();
        string? comfy = null;
        try { if (root != "") comfy = Install.FindComfyDir(root); } catch { }
        _needsComfy = comfy == null;
        // An existing install knows its own profile.  Restoring it
        // matters most when nvidia-smi fails: a detection failure
        // must never silently downgrade panhead2016's 16 GB install (or
        // the other install's 12 GB one) to the safe 8 GB guess on an update.
        // Once per folder, so a profile picked by hand afterwards
        // is never talked over.
        string? restored = null;
        string? savedProfile = root == "" ? null
            : Install.Str(Install.ReadJson(root), "profile");
        if (root != "" && _profileRestoredFor != root)
        {
            _profileRestoredFor = root;
            if (savedProfile is "16gb" or "12gb" or "8gb" && savedProfile != Profile)
            {
                restored = savedProfile;
                ApplyProfileDefaults(savedProfile, keepTouchedPacks: _packsTouched);
            }
        }
        // The verdict, re-judged for every folder change: a manual
        // choice always wins, the registered version is claimed only
        // for the registered folder itself, and an AMD beta or newer
        // install refuses this folder (Install disabled, not a crash).
        var verdict = InstallDetection.Verdict(Logic.Version,
            _registered != null && InstallDetection.SameFolder(root, _registered.Folder)
                ? _registered.DisplayVersion : null,
            savedProfile, comfy != null,
            root != "" && File.Exists(Path.Combine(root, "install.json")));
        // Remember his ticks: packs already installed in this folder
        // start ticked, once per folder, so an update never asks him
        // to re-tick Q6/Q8/Q3 one by one. Union only -- defaults and
        // anything ticked by hand stay ticked.
        if (comfy != null && root != "" && _installedTickedFor != root)
        {
            _installedTickedFor = root;
            try
            {
                foreach (var pack in UpdateModels.Detected(comfy))
                    if (_packs.TryGetValue(pack, out var box))
                    { box.Enabled = true; box.Checked = true; }
            }
            catch { /* detection is a courtesy, never a gate */ }
        }
        _folderRefused = verdict.Refused;
        _folderVerdictText = verdict.Text;
        _folderNote.Text = verdict.Text + (comfy != null || savedProfile != null
            ? " Existing install found — your models, history, output and settings stay exactly where they are."
            : " New install — pick a folder with room for the models you tick.");
        if (restored != null)
            _folderNote.Text += $" Profile restored from this install ({restored.Replace("gb", " GB")}).";
        RefreshRefusalNote();
        RefreshTotal();
    }

    /// The refusal, repeated where the eye already is (2.2.5):
    /// visible only in Options while the folder verdict refuses,
    /// carrying the verdict's own words, docked above the footer
    /// buttons where it cannot scroll out of view.  The label
    /// measures its own wrapped height (ResponsiveLabel), so this
    /// only ever decides text and visibility.
    private void RefreshRefusalNote()
    {
        bool show = _state == State.Options && _folderRefused;
        _refusalNote.Text = show ? _folderVerdictText : "";
        _refusalNote.Visible = show;
    }

    private void RefreshTotal()
    {
        var sel = Selected;
        bool fill = sel.Any(Logic.IsFill), qwen = sel.Any(Logic.IsQwen);
        bool klein9b = sel.Contains(Pack.Klein9B);
        bool krea2 = sel.Contains(Pack.Krea2);
        bool ideogram = sel.Contains(Pack.Ideogram) || sel.Contains(Pack.IdeogramGgufQ6)
                        || sel.Contains(Pack.IdeogramGgufQ4);
        bool upscale = Logic.RequiresUpscaleLicence(sel);
        _licenceHead.Visible = fill || qwen || klein9b || krea2 || ideogram || upscale;
        _fluxLicence.Visible = fill;
        _fluxRow.Visible = fill;
        _qwenLicence.Visible = qwen;
        _klein9bLicence.Visible = klein9b;
        _krea2Licence.Visible = krea2;
        _ideogramLicence.Visible = ideogram;
        _upscaleLicence.Visible = upscale;
        _total.Text = sel.Count == 0
            ? "Tick at least one model pack."
            : $"Download: about {Logic.FormatSize(Logic.EstimateBytes(sel, _needsComfy))}" +
              (_needsComfy ? "  (including ComfyUI portable)" : "  (ComfyUI already here)") +
              " — less if some files are already downloaded.";
        _primary.Enabled = _state != State.Options || (sel.Count > 0 && !_folderRefused);
        LayoutOptions();
    }

    // ---- install ---------------------------------------------------------
    private void Log(string line)
    {
        _fileLog?.Write(line);
        if (IsDisposed) return;
        BeginInvoke(() => { _logBox.AppendText(line + Environment.NewLine); });
    }

    private void Phase(string status, bool marquee = true)
    {
        Log("=== " + status + " ===");
        int run = _gate.Current;
        BeginInvoke(() =>
        {
            if (!_gate.Live(run)) return; // stale: a terminal state already won
            _status.Text = status;
            _detail.Text = "";
            _speedSamples.Clear(); // speed/ETA are per phase, from its own first sample
            if (marquee) _bar.Set(null, indeterminate: true);
            else _bar.Set(0, indeterminate: false);
            LayoutProgressIfGeometryChanged();
        });
    }

    private void Bytes(long done, long total, string detail)
    {
        int run = _gate.Current;
        BeginInvoke(() =>
        {
            if (!_gate.Live(run)) return; // stale: a terminal state already won
            _bar.Set(100.0 * done / Math.Max(1, total), indeterminate: false);
            string speed = SpeedText(done, total);
            string text = $"{Logic.FormatSize(done)} of {Logic.FormatSize(total)}  ·  {100.0 * done / Math.Max(1, total):0.0}%"
                + (speed == "" ? "" : $"  ·  {speed}") + $"  ·  {detail}";
            if (_detail.Text != text) _detail.Text = text;
            LayoutProgressIfGeometryChanged();
        });
    }

    // "84.2 MB/s · about 6 min left" from a rolling ~10 s window of real
    // byte samples. The phase's first sample is the baseline, so bytes
    // that were already on disk never count as speed; hidden until two
    // seconds of samples exist, and again once the phase is done.
    private string SpeedText(long done, long total)
    {
        long now = Environment.TickCount64;
        if (_speedSamples.Count > 0 && done < _speedSamples[^1].Done)
            _speedSamples.Clear(); // a file restarted; old samples would lie
        if (_speedSamples.Count == 0 || now - _speedSamples[^1].Time >= 250 || done >= total)
            _speedSamples.Add((now, done));
        _speedSamples.RemoveAll(s => now - s.Time > 10_000);
        if (done >= total || _speedSamples.Count < 2) return "";
        double seconds = (now - _speedSamples[0].Time) / 1000.0;
        long bytes = done - _speedSamples[0].Done;
        if (seconds < 2 || bytes <= 0) return "";
        double speed = bytes / seconds;
        string rate = speed >= 1_000_000 ? $"{speed / 1_000_000.0:0.0} MB/s"
            : speed >= 1_000 ? $"{speed / 1_000.0:0} kB/s" : $"{speed:0} bytes/s";
        double left = (total - done) / speed;
        long minutes = Math.Max(1, (long)Math.Round(left / 60));
        string eta = left < 60 ? $"about {Math.Max(1, Math.Round(left)):0} sec left"
            : minutes < 60 ? $"about {minutes} min left"
            : $"about {minutes / 60} h {minutes % 60} min left";
        return $"{rate} · {eta}";
    }

    private async Task PrimaryAsync()
    {
        if (_state == State.Finished)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Path.Combine(_installedRoot, Logic.AppName + ".exe"))
                { UseShellExecute = true, WorkingDirectory = _installedRoot });
                Close();
            }
            catch (Exception e) { MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            return;
        }
        if (_state == State.Failed)
        {
            _state = State.Options;
            _progressPanel.Visible = false; _options.Visible = true;
            _primary.Text = "Install"; _secondary.Text = "Close"; _secondary.Enabled = true;
            RefreshFolder();
            return;
        }
        if (_state != State.Options) return;
        RefreshFolder();  // a just-typed folder: profile/Comfy state first
        if (_folderRefused) { _folder.Focus(); return; }  // the note says why
        var root = _folder.Text.Trim();
        var sel = Selected;
        if (root == "")
        {
            MessageBox.Show(this, "Choose an install folder first.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            _folder.Focus();
            return;
        }
        try { root = Path.GetFullPath(root); }
        catch (Exception e)
        {
            MessageBox.Show(this, "That install folder cannot be used: " + e.Message,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _folder.Focus();
            return;
        }
        if (sel.Count == 0) return;
        if (sel.Any(Logic.IsFill) && !_fluxLicence.Checked)
        {
            MessageBox.Show(this, "FLUX.1 Fill is gated and non-commercial. Copy the licence link, accept it there, " +
                                  "then tick the box — or untick the FLUX.1 Fill packs.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            _options.ScrollControlIntoView(_fluxLicence); // licences can sit below the fold
            return;
        }
        if (sel.Any(Logic.IsQwen) && !_qwenLicence.Checked)
        {
            MessageBox.Show(this, "Please tick the Qwen Research License box (non-commercial use only), or untick Qwen.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            _options.ScrollControlIntoView(_qwenLicence);
            return;
        }
        if (sel.Contains(Pack.Klein9B) && !_klein9bLicence.Checked)
        {
            MessageBox.Show(this, "FLUX.2 Klein 9B is non-commercial. Accept the FLUX Non-Commercial License " +
                                  "on its official Hugging Face page, then tick the box — or untick FLUX.2 Klein 9B.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            _options.ScrollControlIntoView(_klein9bLicence);
            return;
        }
        if (sel.Contains(Pack.Krea2) && !_krea2Licence.Checked)
        {
            MessageBox.Show(this, "Krea 2 is under the Krea Community License. Read its terms on the official " +
                                  "page, then tick the box — or untick Krea 2.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            _options.ScrollControlIntoView(_krea2Licence);
            return;
        }
        if ((sel.Contains(Pack.Ideogram) || sel.Contains(Pack.IdeogramGgufQ6)
             || sel.Contains(Pack.IdeogramGgufQ4)) && !_ideogramLicence.Checked)
        {
            MessageBox.Show(this, "Ideogram 4.6 is gated under its Non-Commercial License. Accept the terms " +
                                  "on its official Hugging Face page, then tick the box — or untick Ideogram 4.6.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            _options.ScrollControlIntoView(_ideogramLicence);
            return;
        }
        if (Logic.RequiresUpscaleLicence(sel) && !_upscaleLicence.Checked)
        {
            MessageBox.Show(this, "Please tick the Remacri licence box (CC BY-NC-SA 4.0 — personal, " +
                                  "non-commercial use only; RealESRGAN is BSD), or untick AI Upscale.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            _options.ScrollControlIntoView(_upscaleLicence);
            return;
        }
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!);
            long want = Logic.EstimateBytes(sel, _needsComfy);
            if (drive.IsReady && drive.AvailableFreeSpace < want &&
                MessageBox.Show(this,
                    $"This drive has about {Logic.FormatSize(drive.AvailableFreeSpace)} free and the selected " +
                    $"download is about {Logic.FormatSize(want)} (already-downloaded files reduce that). Continue anyway?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
        }
        catch { /* free-space check is a courtesy, not a gate */ }

        _state = State.Installing;
        _gate.Begin();
        AcceptButton = null; // Enter must not press anything mid-install
        _cts = new CancellationTokenSource();
        _logsShown = false; _logsButton.Text = "Show logs";
        _options.Visible = false; _progressPanel.Visible = true;
        _refusalNote.Visible = false;
        _primary.Enabled = false; _primary.Text = "Installing…";
        _secondary.Text = "Cancel"; _secondary.Enabled = true;
        try
        {
            await InstallAsync(root, sel, Profile, _cts.Token);
            // Terminal first, gate closed before the final UI update:
            // the queued "Finishing up" callback that used to run after
            // this and restart the marquee (panhead2016, 2026-12-14) is now
            // stale and cannot touch the window.  Done has to look done.
            _gate.Finish();
            _state = State.Finished;
            _status.Text = "🍳 " + Logic.DisplayName + " is ready.";
            _detail.Text = $"Done — everything is installed. Press Launch {Logic.AppName} below (or Enter) to open it. First generation loads the model, so give it a few minutes. Closing the app window stops PanGen's backend and ComfyUI and frees the VRAM, so each launch starts them again.";
            _bar.Set(100, indeterminate: false, done: true);
            _primary.Text = "Launch " + Logic.AppName; _primary.Enabled = true; _primary.Font = Theme.Font(13f, bold: true);
            _secondary.Text = "Close"; _secondary.Enabled = true;
            AcceptButton = _primary;
            LayoutProgress();
            _primary.Focus();
        }
        catch (Exception e)
        {
            bool cancelled = e is OperationCanceledException;
            Log(cancelled ? "Cancelled. Partial downloads are kept and will resume." : "ERROR: " + e.Message);
            _gate.Finish(); // queued phase/byte updates cannot overwrite this either
            _state = State.Failed;
            _status.Text = cancelled ? "Cancelled — nothing was deleted." : "Setup hit a problem.";
            _detail.Text = cancelled ? "Run Setup again and downloads resume where they stopped." : e.Message;
            _bar.Freeze(failed: !cancelled); // stopped, never a marquee again
            if (!cancelled) { _logsShown = true; _logsButton.Text = "Hide logs"; }
            _primary.Text = "Back to options"; _primary.Enabled = true;
            _secondary.Text = "Close"; _secondary.Enabled = true;
            AcceptButton = _primary;
            LayoutProgress();
            _primary.Focus();
        }
    }

    private async Task InstallAsync(string root, HashSet<Pack> sel, string profile, CancellationToken ct)
    {
        Directory.CreateDirectory(root);
        _installedRoot = root;
        _fileLog = new FileLog(root, "setup.log");
        var existing = Install.ReadJson(root);
        // A re-run over an existing install picks up the Hugging Face
        // token saved in Settings, so the licence-gated packs can
        // download here too; a first install has none yet, which is
        // today's anonymous behaviour (ungated packs unaffected).
        var dl = new Downloader(Log, Bytes, hfToken: HfTokenStore.Load(root));

        var target = Path.Combine(root, Logic.AppName + ".exe");
        // An update never leaves the old backend behind (panhead2016's
        // stale-backend upscale bug, 2026-12-14), and never kills
        // work blindly either.  An open PanGen window is named
        // first -- its exe is locked, and closing it stops its own
        // processes.  With the window closed, this folder's proven
        // backend is stopped before the payload lands, waiting for
        // known jobs or downloads; ComfyUI is left running, and an
        // unproven process on the port is left alone for the
        // launcher's handshake to judge.  Cancel stops the wait.
        if (File.Exists(target)
            && !string.Equals(Path.GetFullPath(target), Path.GetFullPath(Paths.ExePath),
                StringComparison.OrdinalIgnoreCase))
        {
            try { using var _ = File.Open(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new IOException("PanGen is open in that folder. Close PanGen — "
                    + "closing stops its backend and ComfyUI — then run Setup again. "
                    + "Your models, output and app-data are kept.");
            }
        }
        var processes = new PanGenProcesses(root, Log);
        if (!await processes.StopBackendAsync(s => Phase(s), waitForJobs: true, ct))
            Log("The process on PanGen's backend port was left running; "
                + "the launcher's version handshake will judge it on Launch.");

        Phase("Installing the program");
        foreach (var f in Install.ExtractPayload(root)) Log("  " + f);
        if (!string.Equals(Path.GetFullPath(target), Path.GetFullPath(Paths.ExePath), StringComparison.OrdinalIgnoreCase))
        {
            try { File.Copy(Paths.ExePath, target, overwrite: true); }
            catch (IOException)
            {
                throw new IOException("PanGen.exe in that folder is in use. Close PanGen, " +
                                      "then run Setup again.");
            }
        }

        // PanGen.exe is in place, so the old-name launcher can go now:
        // early, before any long download, and with a clear close-it
        // message if the old window is still open.  Same folder, same
        // install.json/ComfyUI/models/output/app-data.
        Install.RemoveOldLaunchers(root, Log);

        var comfy = Install.FindComfyDir(root);
        if (comfy == null)
        {
            Phase("Downloading ComfyUI portable (official Nvidia build)", marquee: false);
            var archive = Path.Combine(root, "downloads", "ComfyUI_windows_portable_nvidia.7z");
            await dl.DownloadManyAsync(new List<DownloadItem>
            {
                new() { Url = Catalog.ComfyUrl, Destination = archive, MinimumBytes = 500_000_000 },
            }, 1, ct);
            Phase("Extracting ComfyUI — this can take a while");
            var tar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
            int code = File.Exists(tar) ? await Install.RunAsync(tar, new[] { "-xf", archive, "-C", root }, root, Log, ct) : 1;
            if (code != 0)
            {
                var seven = new[] { @"C:\Program Files\7-Zip\7z.exe", @"C:\Program Files (x86)\7-Zip\7z.exe" }
                    .FirstOrDefault(File.Exists);
                if (seven != null) code = await Install.RunAsync(seven, new[] { "x", archive, "-o" + root, "-y" }, root, Log, ct);
            }
            comfy = Install.FindComfyDir(root);
            if (comfy == null)
                throw new IOException("Could not extract the .7z with Windows tar.exe or 7-Zip. Install 7-Zip from " +
                                      "https://www.7-zip.org/ , extract downloads\\ComfyUI_windows_portable_nvidia.7z " +
                                      "into this folder, then run Setup again.");
        }
        var python = Install.FindPython(comfy)
            ?? throw new IOException("ComfyUI's embedded Python (python_embeded\\python.exe) was not found next to ComfyUI.");
        Log($"ComfyUI: {comfy}");
        Log($"Python:  {python}");

        if (sel.Any(Logic.IsFill))
        {
            Phase("ComfyUI-GGUF custom node");
            var node = Path.Combine(comfy, "custom_nodes", "ComfyUI-GGUF");
            if (!File.Exists(Path.Combine(node, "nodes.py")))
            {
                var zip = Path.Combine(root, "downloads", "ComfyUI-GGUF-main.zip");
                await dl.DownloadManyAsync(new List<DownloadItem>
                {
                    new() { Url = Catalog.GgufNodeUrl, Destination = zip, MinimumBytes = 10_000 },
                }, 1, ct);
                var temp = Path.Combine(root, "downloads", "gguf-extract");
                if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
                ZipFile.ExtractToDirectory(zip, temp);
                var extracted = Directory.GetDirectories(temp).First();
                Directory.CreateDirectory(Path.GetDirectoryName(node)!);
                if (Directory.Exists(node)) Directory.Delete(node, recursive: true); // incomplete node only; nodes.py was missing
                Directory.Move(extracted, node);
            }
            var req = Path.Combine(node, "requirements.txt");
            if (File.Exists(req) &&
                await Install.RunAsync(python, new[] { "-s", "-m", "pip", "install", "-r", req }, comfy, Log, ct) != 0)
                throw new IOException("Installing ComfyUI-GGUF requirements failed. See logs\\setup.log.");
        }

        Phase("Installing Pillow");
        if (await Install.RunAsync(python, new[] { "-s", "-m", "pip", "install", "Pillow" }, comfy, Log, ct) != 0)
            throw new IOException("Installing Pillow failed. See logs\\setup.log.");

        if (sel.Contains(Pack.BackgroundRemoval))
        {
            // CPU onnxruntime only (never onnxruntime-gpu), into ComfyUI's
            // embedded Python — the interpreter the app itself runs under.
            // An import that already works is left alone, so re-running
            // Setup cannot upgrade or disturb a working environment.
            Phase("Installing CPU onnxruntime for background removal");
            if (await Install.RunAsync(python, new[] { "-s", "-c", "import onnxruntime" }, comfy, _ => { }, ct) != 0)
            {
                if (await Install.RunAsync(python,
                        new[] { "-s", "-m", "pip", "install", Logic.OnnxRuntimePackage }, comfy, Log, ct) != 0 ||
                    await Install.RunAsync(python, new[] { "-s", "-c", "import onnxruntime" }, comfy, Log, ct) != 0)
                    throw new IOException(
                        "AI Background Removal needs the CPU onnxruntime package, and installing it into " +
                        "ComfyUI's embedded Python failed (see logs\\setup.log). Check the internet " +
                        "connection and run Setup again — finished downloads are skipped — or untick " +
                        "AI Background Removal to install everything else.");
            }
            else Log("onnxruntime already importable; leaving it as it is.");
        }

        Phase("Downloading models — segmented, resumable", marquee: false);
        await dl.DownloadManyAsync(Catalog.ModelsFor(sel, comfy), 4, ct);

        foreach (var file in new[] { "flux1-fill-dev-Q6_K.gguf", "flux1-fill-dev-Q8_0.gguf", "flux1-fill-dev-Q3_K_S.gguf" })
            Install.TryHardLink(Path.Combine(comfy, "models", "diffusion_models", file),
                                Path.Combine(comfy, "models", "unet", file), Log);

        Phase("Finishing up");
        var cfg = existing ?? new JsonObject();
        bool wallpaper = sel.Any(Logic.IsWallpaper) || Install.Bool(cfg, "wallpaper");
        bool logo = sel.Contains(Pack.Klein) || Install.Bool(cfg, "logo_general");
        // Its own flag: logo_general means Klein, and a Qwen-Edit-only
        // install must never claim Klein is there.
        bool qwenEdit = sel.Contains(Pack.QwenEdit) || Install.Bool(cfg, "qwen_edit");
        cfg["comfy_dir"] = comfy;
        cfg["python"] = python;
        cfg["profile"] = profile;
        cfg["gpu_name"] = _gpu.Name;
        cfg["vram_mib"] = _gpu.VramMib;
        cfg["model_file"] = Logic.ModelFileFor(sel) ?? Install.Str(cfg, "model_file")
            ?? (profile == "16gb" ? "flux1-fill-dev-Q6_K.gguf" : "flux1-fill-dev-Q3_K_S.gguf");
        cfg["wallpaper"] = wallpaper;
        cfg["logo_general"] = logo;
        cfg["qwen_edit"] = qwenEdit;
        cfg["upscale"] = sel.Contains(Pack.Upscale) || Install.Bool(cfg, "upscale");
        cfg["background_removal"] = sel.Contains(Pack.BackgroundRemoval) || Install.Bool(cfg, "background_removal");
        cfg["install_mode"] = Logic.InstallMode(wallpaper, logo, qwenEdit);
        File.WriteAllText(Path.Combine(root, "install.json"),
            cfg.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Directory.CreateDirectory(Path.Combine(root, "output"));

        var exe = Path.Combine(root, Logic.AppName + ".exe");
        if (_desktop.Checked)
            Log(Install.MakeShortcut(Paths.DesktopShortcut, exe, "", root, Logic.AppName)
                ? "Desktop shortcut created." : "Desktop shortcut could not be created (not fatal).");
        if (_startMenu.Checked)
        {
            bool a = Install.MakeShortcut(Path.Combine(Paths.StartMenuDir, Logic.AppName + ".lnk"), exe, "", root, Logic.AppName);
            bool b = Install.MakeShortcut(Path.Combine(Paths.StartMenuDir, "Uninstall " + Logic.AppName + ".lnk"),
                                          exe, "--uninstall", root, "Uninstall " + Logic.AppName);
            Log(a && b ? "Start Menu shortcuts created." : "A Start Menu shortcut could not be created (not fatal).");
        }
        Install.RemoveOldShortcuts(Log);
        Install.RegisterUninstall(root); // also drops the old-name Apps entry
        Log($"Installed {Logic.DisplayName} to {root} ({profile}, {Logic.InstallMode(wallpaper, logo, qwenEdit)}).");
    }
}

/// Setup's update mode (1.5): --update "&lt;install folder&gt;", with
/// --wait-pid when the app itself handed over.  Future Setups inherit
/// this, so it is deliberately boring: the folder is the one PanGen
/// was running from and cannot be changed here, the closing PanGen is
/// waited for (closing stops its backend and ComfyUI and releases the
/// single-instance mutex, so nothing is locked and the relaunch
/// cannot collide), the model packs already there are detected and
/// left exactly as they are, and only the program is replaced -- the
/// payload, then PanGen.exe staged beside itself and moved over in
/// one step.  install.json is not rewritten, shortcuts already point
/// at the same exe, an Apps entry is refreshed only if one already
/// points here, and PanGen reopens itself at the end.
///
/// A ZIP install updates the same way, because it is the same folder
/// shape: PanGen.exe, install.json, ComfyUI, app-data.  It gains no
/// shortcuts and no registry entry it did not already have.
///
/// Models are never re-downloaded, re-checked against a server or
/// "helpfully" completed here.  A release that ever needs a new model
/// file gets it the normal way -- Models in the app, or Setup run by
/// hand with its licence ticks -- never silently behind an update.
public sealed class UpdateSetupForm : Form
{
    private enum State { Updating, Finished, Failed }

    private readonly UpdateRequest _request;
    private State _state = State.Updating;
    private CancellationTokenSource? _cts;
    private FileLog? _fileLog;
    private string _root = "";
    private bool _started;

    private readonly PanMark _mark = new();
    private readonly Label _title = Theme.Label("Updating " + Logic.AppName, 17f, bold: true);
    private readonly Label _folder;
    private readonly Label _status = Theme.Label("Starting…", 11f, bold: true);
    private readonly NativeProgressBar _bar = new();
    private readonly Label _detail = Theme.Label("", 9.5f, muted: true);
    private readonly TextBox _logBox = new();
    private readonly Button _logsButton = Theme.Button("Show logs");
    private bool _logsShown;
    private readonly RowPanel _buttons = new() { AlignRight = true };
    private readonly Button _primary = Theme.Button("Launch " + Logic.AppName, primary: true);
    private readonly Button _secondary = Theme.Button("Cancel");
    private int S(int logical) => Ui.Px(this, logical);

    public UpdateSetupForm(UpdateRequest request)
    {
        _request = request;
        Theme.Style(this);
        Text = Logic.AppName + " Setup";
        Ui.Window(this, 680, 540, 480, 380);
        _folder = Theme.Label(
            string.IsNullOrWhiteSpace(request.InstallDir)
                ? "No install folder was given."
                : "This folder, and only this folder: "
                  + NativeOutputFolder.Shorten(request.InstallDir, 72),
            9.5f, muted: true);
        new ToolTip().SetToolTip(_folder, request.InstallDir);
        _logBox.Multiline = true; _logBox.ReadOnly = true;
        _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.BackColor = Theme.Panel; _logBox.ForeColor = Theme.Muted;
        _logBox.BorderStyle = BorderStyle.None;
        _logBox.Font = new Font("Consolas", 9f);
        Theme.DarkScrollbars(_logBox);
        _logBox.Visible = false;
        _logsButton.Click += (_, _) =>
        {
            _logsShown = !_logsShown;
            _logsButton.Text = _logsShown ? "Hide logs" : "Show logs";
            LayoutUpdate();
            if (_logsShown) { _logBox.SelectionStart = _logBox.TextLength; _logBox.ScrollToCaret(); }
        };
        _primary.Visible = false;
        _primary.Click += async (_, _) =>
        {
            if (_state == State.Failed) await RunAsync();
            else Launch();
        };
        _secondary.Click += (_, _) =>
        {
            if (_state == State.Updating) _cts?.Cancel();
            else Close();
        };
        _buttons.Controls.AddRange(new Control[] { _secondary, _primary });
        Controls.AddRange(new Control[]
            { _mark, _title, _folder, _status, _bar, _detail, _logsButton, _logBox, _buttons });
        Resize += (_, _) => LayoutUpdate();
        DpiChanged += (_, _) => BeginInvoke(LayoutUpdate);
        FormClosing += (_, e) =>
        {
            // The X mid-update means cancel, not vanish while files
            // are being written; the terminal screen says what state
            // the folder is in, then Close really closes.
            if (_state != State.Updating || !_started) return;
            e.Cancel = true;
            _cts?.Cancel();
        };
        Shown += async (_, _) =>
        {
            LayoutUpdate();
            if (_started) return;
            _started = true;
            await RunAsync();
        };
        LayoutUpdate();
    }

    private void LayoutUpdate()
    {
        if (ClientSize.Width <= 0) return;
        int margin = S(28);
        int width = ClientSize.Width - 2 * margin;
        int footer = _buttons.LayoutAt(width);
        _buttons.SetBounds(margin, ClientSize.Height - margin + S(8) - footer, width, footer);
        int mark = S(44);
        _mark.SetBounds(margin, S(24), mark, mark);
        int x = margin + mark + S(14);
        int headWidth = ClientSize.Width - x - margin;
        _title.Width = headWidth; ((ResponsiveLabel)_title).FitHeight();
        _title.SetBounds(x, S(22), headWidth, _title.Height);
        _folder.Width = headWidth; ((ResponsiveLabel)_folder).FitHeight();
        _folder.SetBounds(x, _title.Bottom + S(3), headWidth, _folder.Height);
        int y = Math.Max(_mark.Bottom, _folder.Bottom) + S(20);
        _status.Width = width; ((ResponsiveLabel)_status).FitHeight();
        _status.SetBounds(margin, y, width, _status.Height); y += _status.Height + S(10);
        _bar.SetBounds(margin, y, width, S(12)); y += S(20);
        _detail.Width = width; ((ResponsiveLabel)_detail).FitHeight();
        if (_detail.Text != "")
        {
            _detail.SetBounds(margin, y, width, _detail.Height);
            y += _detail.Height + S(12);
        }
        var logsSize = Ui.ButtonSize(_logsButton, width);
        _logsButton.SetBounds(margin, y, logsSize.Width, logsSize.Height);
        y += logsSize.Height + S(12);
        _logBox.Visible = _logsShown;
        if (_logsShown)
            _logBox.SetBounds(margin, y, width,
                Math.Max(S(70), _buttons.Top - S(14) - y));
        Ui.Repaint(this);
    }

    private void Log(string line)
    {
        _fileLog?.Write(line);
        if (IsDisposed) return;
        BeginInvoke(() => { if (!IsDisposed) _logBox.AppendText(line + Environment.NewLine); });
    }

    private void Phase(string status, string detail = "")
    {
        Log("=== " + status + " ===");
        if (IsDisposed) return;
        BeginInvoke(() =>
        {
            if (IsDisposed || _state != State.Updating) return;
            _status.Text = status;
            _detail.Text = detail;
            LayoutUpdate();
        });
    }

    private async Task RunAsync()
    {
        _state = State.Updating;
        _cts = new CancellationTokenSource();
        _primary.Visible = false;
        _secondary.Text = "Cancel"; _secondary.Enabled = true;
        _status.Text = "Starting…"; _detail.Text = "";
        _bar.Set(null, indeterminate: true);
        LayoutUpdate();
        try
        {
            await UpdateAsync(_cts.Token);
            _state = State.Finished;
            _status.Text = Logic.DisplayName + " is installed.";
            _detail.Text = "Models, output, History and settings were kept. Reopening PanGen…";
            _bar.Set(100, indeterminate: false, done: true);
            _primary.Text = "Launch " + Logic.AppName; _primary.Visible = true;
            _secondary.Text = "Close";
            AcceptButton = _primary;
            LayoutUpdate();
            // Clean and safe to reopen by itself: the old process is
            // gone, its mutex with it, and Setup's own mutex never
            // blocks the app.  If the launch itself fails, the button
            // above is still here.
            Launch();
        }
        catch (Exception e)
        {
            bool cancelled = e is OperationCanceledException;
            Log(cancelled ? "Update cancelled." : "ERROR: " + e.Message);
            _state = State.Failed;
            _status.Text = cancelled ? "Update cancelled." : "The update hit a problem.";
            _detail.Text = cancelled
                ? "Nothing was deleted. Retry, or close this and start PanGen as it was."
                : e.Message;
            _bar.Freeze(failed: !cancelled);   // terminal is terminal (1.4)
            if (!cancelled) { _logsShown = true; _logsButton.Text = "Hide logs"; }
            _primary.Text = "Retry"; _primary.Visible = true;
            _secondary.Text = "Close"; _secondary.Enabled = true;
            AcceptButton = _primary;
            LayoutUpdate();
            _primary.Focus();
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void Launch()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(_root, Logic.AppName + ".exe"))
            { UseShellExecute = true, WorkingDirectory = _root });
            Close();
        }
        catch (Exception e)
        {
            _detail.Text = "The update finished, but PanGen could not be reopened from here ("
                + e.Message + "). Start it from its shortcut or this folder.";
            LayoutUpdate();
        }
    }

    private async Task UpdateAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_request.InstallDir))
            throw new IOException("Setup was asked to update, but no install folder was given. "
                + "Run Setup normally and point it at your PanGen folder.");
        string root = Path.GetFullPath(_request.InstallDir.Trim());
        _root = root;
        if (!File.Exists(Path.Combine(root, "install.json")))
            throw new IOException("That folder is not a PanGen install (no install.json), so "
                + "update mode will not touch it. Run Setup normally to install there.");
        // One cheap guard, obviously safe (1.5.1): the stable updater
        // only ever runs from the stable app, but if it is ever pointed
        // at an AMD beta folder by hand it refuses before touching a
        // file, exactly as normal Setup does.
        if (InstallDetection.UpdateRefused(
                Install.Str(Install.ReadJson(root), "profile"), root,
                Install.Registered()))
            throw new IOException("That folder is a PanGen AMD beta install, so this "
                + "stable Setup will not update it. Nothing was changed; use the AMD "
                + "beta Setup for that folder.");
        string target = Path.Combine(root, Logic.AppName + ".exe");
        if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(Paths.ExePath),
                StringComparison.OrdinalIgnoreCase))
            throw new IOException("Setup cannot replace the exe it is itself running as. "
                + "Run the downloaded " + Logic.SetupFileName + " instead.");
        _fileLog = new FileLog(root, "setup.log");
        Log($"Updating {root} to {Logic.DisplayName} (program only).");

        if (_request.WaitPid is { } pid && pid != Environment.ProcessId)
        {
            Phase("Waiting for PanGen to close…",
                "Closing stops its backend and ComfyUI, so its files unlock.");
            var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(2);
            while (PanGenStillRunning(pid))
            {
                ct.ThrowIfCancellationRequested();
                if (DateTime.UtcNow >= deadline)
                    throw new IOException("PanGen is still open after two minutes, so its files "
                        + "are still locked. Close PanGen, then press Retry. "
                        + "Your models, output and app-data are untouched.");
                await Task.Delay(250, ct);
            }
        }
        if (File.Exists(target))
        {
            try { using var _ = File.Open(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new IOException("PanGen is open in that folder. Close PanGen — closing "
                    + "stops its backend and ComfyUI — then press Retry. "
                    + "Your models, output and app-data are kept.");
            }
        }
        // A proven backend left behind is stopped the same way normal
        // Setup stops one, waiting for known jobs rather than killing
        // work blindly; an unproven process on the port is left for
        // the launcher's handshake to judge.
        var processes = new PanGenProcesses(root, Log);
        if (!await processes.StopBackendAsync(s => Phase(s), waitForJobs: true, ct))
            Log("The process on PanGen's backend port was left running; "
                + "the launcher's version handshake will judge it on Launch.");

        var cfg = Install.ReadJson(root);
        string? comfy = Install.Str(cfg, "comfy_dir");
        if (comfy == null || !File.Exists(Path.Combine(comfy, "main.py")))
            comfy = Install.FindComfyDir(root);
        if (comfy == null)
            throw new IOException("ComfyUI could not be found in that folder, so this is not a "
                + "program-only update any more. Run Setup normally, point it at the same "
                + "folder, and it will repair the install with finished downloads skipped.");
        string? python = Install.Str(cfg, "python");
        if (python == null || !File.Exists(python)) python = Install.FindPython(comfy);
        if (python == null)
            throw new IOException("ComfyUI's embedded Python could not be found next to ComfyUI. "
                + "Run Setup normally, point it at the same folder, and it will repair the install.");
        string profile = Install.Str(cfg, "profile") ?? "unknown";
        var packs = UpdateModels.Detected(comfy, profile: profile);
        Log($"Install: {profile} profile, ComfyUI at {comfy}.");
        Log(packs.Count == 0
            ? "No model packs detected; none will be downloaded by an update."
            : "Models detected and left exactly as they are: "
              + string.Join(", ", packs.Select(UpdateModels.Name))
              + ". Finished files and partial downloads untouched.");
        Phase("Checking this install…",
            packs.Count == 0
                ? "No models to touch. Only the program is replaced."
                : "Models kept: " + string.Join(", ", packs.Select(UpdateModels.Name)) + ".");

        // Pillow is the one core package, checked before any program
        // file changes: an import that works is left alone, and a
        // repair that fails aborts with the old PanGen still whole.
        if (await Install.RunAsync(python, new[] { "-s", "-c", "import PIL" },
                comfy, _ => { }, ct) != 0)
        {
            Phase("Installing Pillow…");
            if (await Install.RunAsync(python, new[] { "-s", "-m", "pip", "install", "Pillow" },
                    comfy, Log, ct) != 0)
                throw new IOException("Installing Pillow failed, so the update stopped before "
                    + "changing the program. See logs\\setup.log.");
        }
        ct.ThrowIfCancellationRequested();

        Phase("Installing the program…");
        // Stage the new exe beside the old one first and prove its
        // size, so the swap itself is one move on the same volume
        // rather than a long copy over a working program.
        string staged = target + ".update-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(Paths.ExePath, staged);
            if (new FileInfo(staged).Length != new FileInfo(Paths.ExePath).Length)
                throw new IOException("The new PanGen.exe did not copy completely, so the "
                    + "update stopped. The old program is still there.");
            ct.ThrowIfCancellationRequested();
            foreach (string f in Install.ExtractPayload(root)) Log("  " + f);
            File.Move(staged, target, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(staged)) File.Delete(staged); } catch { }
        }
        Install.RemoveOldLaunchers(root, Log);
        Directory.CreateDirectory(Path.Combine(root, "output"));
        Install.RefreshUninstallRegistration(root);
        Log($"Updated to {Logic.DisplayName}. install.json, ComfyUI, models, downloads, "
            + "output and app-data were not rewritten.");
    }

    /// Is that exact PanGen still alive?  A recycled pid belonging to
    /// something else is not PanGen, and must not make Setup wait.
    private static bool PanGenStillRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited
                && (process.ProcessName.Equals(Logic.AppName, StringComparison.OrdinalIgnoreCase)
                    || process.ProcessName.Equals(Logic.OldAppName, StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }
}
