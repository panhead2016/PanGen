using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PanGenMac.Core;

namespace PanGenMac;

/// Dark charcoal-navy, flat, violet only where it means something.
/// Same palette values as the Windows build (contrast-checked there).
public static class Palette
{
    public static SolidColorBrush B(int r, int g, int b) => new(Color.FromRgb((byte)r, (byte)g, (byte)b));
    public static readonly SolidColorBrush Bg = B(19, 21, 29);
    public static readonly SolidColorBrush Panel = B(26, 29, 39);
    public static readonly SolidColorBrush Surface = B(33, 36, 50);
    public static readonly SolidColorBrush Surface2 = B(42, 46, 62);
    public static readonly SolidColorBrush Field = B(22, 24, 34);
    public static readonly SolidColorBrush Line = B(53, 58, 77);
    public static readonly SolidColorBrush Text = B(238, 239, 246);
    public static readonly SolidColorBrush Muted = B(172, 177, 195);
    public static readonly SolidColorBrush Faint = B(147, 153, 173);
    public static readonly SolidColorBrush Accent = B(151, 116, 240);
    public static readonly SolidColorBrush AccentSoft = B(48, 40, 76);
    public static readonly SolidColorBrush AccentText = B(203, 187, 255);
    public static readonly SolidColorBrush Primary = B(117, 83, 207);
    public static readonly SolidColorBrush Good = B(82, 201, 155);
    public static readonly SolidColorBrush Bad = B(243, 133, 133);
}

public sealed class MainWindow : Window
{
    private readonly Engine _engine = new();
    private readonly Jobs _jobs;
    private readonly OutputFolderSetting _output = new();
    private readonly MacInfo _mac = MacInfo.Detect();
    private readonly List<string> _queue = new();
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _downloadCts;

    private readonly ComboBox _task = new();
    private readonly ComboBox _preset = new();
    private readonly ComboBox _mode = new();
    private readonly ComboBox _route = new();
    private readonly ComboBox _attempts = new();
    private readonly ComboBox _createSize = new();
    private readonly ComboBox _resizeScale = new();
    private readonly CheckBox _exact7680 = new() { Content = "Exact 7680x2160 file (sized up, not native, not AI upscale)" };
    private readonly TextBox _prompt = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 86 };
    private readonly TextBox _seed = new() { Watermark = "Blank for random" };
    private readonly TextBlock _taskInfo = Wrap("", Palette.Muted);
    private readonly TextBlock _sizeInfo = Wrap("", Palette.AccentText);
    private readonly TextBlock _queueText = Wrap("No photos yet.", Palette.Muted);
    private readonly TextBlock _status = Wrap("Ready.", Palette.Text);
    private readonly TextBlock _progressDetail = Wrap("", Palette.Faint);
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 100, Height = 10 };
    private readonly Button _generate = new() { Content = "Generate" };
    private readonly Button _cancel = new() { Content = "Cancel", IsEnabled = false };
    private readonly TextBlock _outputText = new() { Foreground = Palette.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _setupStatus = Wrap("", Palette.Text);
    private readonly ProgressBar _downloadBar = new() { Minimum = 0, Maximum = 100, Height = 10 };
    private readonly CheckBox _licence = new();
    private readonly ListBox _historyList = new();
    private readonly TabControl _tabs = new();
    private StackPanel _wallpaperControls = new();
    private StackPanel _createControls = new();
    private StackPanel _resizeControls = new();
    private Border _dropPanel = new();

    private static readonly string[] TaskKeys = { "wallpaper", "edit", "create", "resize" };
    private static readonly Size2[] CreateSizes =
        { new(1024, 1024), new(1312, 736), new(832, 1216), new(1536, 864), new(864, 1536), new(768, 768) };

    public MainWindow()
    {
        _jobs = new Jobs(_engine);
        Title = $"PanGen for Mac {PanGenVersion.Version} — {PanGenVersion.Untested}";
        Width = 1220; Height = 860; MinWidth = 980; MinHeight = 680;
        Background = Palette.Bg;
        AppPaths.Ensure();
        Log.Write($"PanGen for Mac {PanGenVersion.Version} started. {PanGenVersion.Untested}. {_mac.Summary}");

        _tabs.Items.Add(new TabItem { Header = "Make", Content = BuildMakeTab() });
        _tabs.Items.Add(new TabItem { Header = "Setup", Content = BuildSetupTab() });
        _tabs.Items.Add(new TabItem { Header = "History", Content = BuildHistoryTab() });
        _tabs.Items.Add(new TabItem { Header = "Help & limits", Content = TextTab(Copy.Help) });
        _tabs.Items.Add(new TabItem { Header = "About", Content = TextTab(Copy.About) });

        var root = new DockPanel { Margin = new Thickness(16) };
        var header = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(new TextBlock { Text = "PanGen for Mac", FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text });
        header.Children.Add(new TextBlock { Text = Copy.Subtitle, Foreground = Palette.Muted });
        header.Children.Add(new TextBlock
        {
            Text = PanGenVersion.Untested + " — first beta; the logs in Setup are what to send back.",
            Foreground = Palette.AccentText, FontWeight = FontWeight.SemiBold,
        });
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var strip = BuildOutputStrip();
        DockPanel.SetDock(strip, Dock.Top);
        root.Children.Add(strip);
        root.Children.Add(_tabs);
        Content = root;

        _jobs.Status = s => Dispatcher.UIThread.Post(() => _status.Text = s);
        _jobs.ProgressChanged = () => Dispatcher.UIThread.Post(RefreshProgress);
        RefreshOutputStrip();
        RefreshTask();
        RefreshSetup();
        RefreshHistory();
        Closing += (_, _) => { _cts?.Cancel(); _downloadCts?.Cancel(); _engine.Stop(); };
    }

    public void SelectTab(int i) => _tabs.SelectedIndex = Math.Clamp(i, 0, 4);

    // ---------- helpers ----------
    private static TextBlock Wrap(string text, IBrush brush) =>
        new() { Text = text, Foreground = brush, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Label(string text) =>
        new() { Text = text, Foreground = Palette.Faint, FontSize = 12, Margin = new Thickness(0, 8, 0, 3) };
    private static Border Card(Control child) => new()
    {
        Background = Palette.Panel, BorderBrush = Palette.Line, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10), Padding = new Thickness(14), Child = child,
    };
    private static Button Btn(string text, Action onClick, bool primary = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(14, 7) };
        if (primary) { b.Background = Palette.Primary; b.Foreground = Palette.Text; }
        b.Click += (_, _) => onClick();
        return b;
    }
    private static void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(OperatingSystem.IsMacOS() ? "/usr/bin/open" : "xdg-open", path) { UseShellExecute = false }); }
        catch (Exception ex) { Log.Write($"Open failed for {path}: {ex.Message}"); }
    }

    private Border BuildOutputStrip()
    {
        var row = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Btn("Change", async () =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Output folder" });
            var path = folders.FirstOrDefault()?.TryGetLocalPath();
            if (path is null) return;
            var error = _output.Choose(path);
            _status.Text = error ?? $"New images go to {path}. Old images were not moved or deleted.";
            RefreshOutputStrip();
        }));
        buttons.Children.Add(Btn("Open", () => OpenPath(_output.Current)));
        buttons.Children.Add(Btn("Reset to default", () => { _output.Reset(); RefreshOutputStrip(); }));
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = "Output folder", Foreground = Palette.Faint, FontSize = 12 });
        text.Children.Add(_outputText);
        row.Children.Add(text);
        var card = Card(row);
        card.Margin = new Thickness(0, 0, 0, 10);
        card.Padding = new Thickness(14, 8);
        return card;
    }

    private void RefreshOutputStrip()
    {
        var current = _output.Current;
        _outputText.Text = _output.Problem ?? current;
        _outputText.Foreground = _output.Problem is null ? Palette.Muted : Palette.Bad;
    }

    // ---------- Make tab ----------
    private Control BuildMakeTab()
    {
        _task.ItemsSource = new[] { "Make wallpaper", "Edit image", "Create image", "Resize (Lanczos, not AI)" };
        _task.SelectedIndex = 0;
        _preset.ItemsSource = Presets.All.Select(p => p.Label).ToArray();
        _preset.SelectedIndex = 2;
        _mode.ItemsSource = new[] { "Standard (about 1 MP a stage)", "Safe (about 0.6 MP a stage)" };
        _mode.SelectedIndex = 0;
        _route.ItemsSource = new[] { "Training prompt (default)", "Original prompt" };
        _route.SelectedIndex = 0;
        _attempts.ItemsSource = new[] { "1 attempt", "2 attempts", "3 attempts", "4 attempts", "5 attempts", "6 attempts" };
        _attempts.SelectedIndex = 0;
        _createSize.ItemsSource = CreateSizes.Select(s => s.ToString()).ToArray();
        _createSize.SelectedIndex = 0;
        _resizeScale.ItemsSource = new[] { "2x", "3x", "4x" };
        _resizeScale.SelectedIndex = 0;
        _prompt.Text = Prompts.BackgroundPrompt;
        foreach (var c in new[] { _task, _preset, _mode, _route, _createSize })
            c.SelectionChanged += (_, _) => RefreshTask();
        _exact7680.IsCheckedChanged += (_, _) => RefreshTask();
        foreach (var c in new Control[] { _task, _preset, _mode, _route, _attempts, _createSize, _resizeScale, _prompt, _seed })
            c.HorizontalAlignment = HorizontalAlignment.Stretch;

        _wallpaperControls = new StackPanel();
        _wallpaperControls.Children.Add(Label("Output"));
        _wallpaperControls.Children.Add(_preset);
        _wallpaperControls.Children.Add(Label("Native size a stage"));
        _wallpaperControls.Children.Add(_mode);
        _wallpaperControls.Children.Add(Label("Prompt route"));
        _wallpaperControls.Children.Add(_route);
        _exact7680.Margin = new Thickness(0, 10, 0, 0);
        _wallpaperControls.Children.Add(_exact7680);

        _createControls = new StackPanel();
        _createControls.Children.Add(Label("Size (Klein caps at 1536 a side)"));
        _createControls.Children.Add(_createSize);

        _resizeControls = new StackPanel();
        _resizeControls.Children.Add(Label("Scale"));
        _resizeControls.Children.Add(_resizeScale);

        var left = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 14, 0) };
        left.Children.Add(Label("Task"));
        left.Children.Add(_task);
        left.Children.Add(_taskInfo);
        left.Children.Add(_wallpaperControls);
        left.Children.Add(_createControls);
        left.Children.Add(_resizeControls);
        _sizeInfo.Margin = new Thickness(0, 10, 0, 0);
        left.Children.Add(_sizeInfo);
        left.Children.Add(Label("Prompt"));
        left.Children.Add(_prompt);
        left.Children.Add(Label("Attempts"));
        left.Children.Add(_attempts);
        left.Children.Add(Label("Seed"));
        left.Children.Add(_seed);

        var dropContent = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        dropContent.Children.Add(new TextBlock
        {
            Text = Copy.DropTitle, FontSize = 19, FontWeight = FontWeight.SemiBold,
            Foreground = Palette.Text, HorizontalAlignment = HorizontalAlignment.Center,
        });
        dropContent.Children.Add(new TextBlock
        {
            Text = "Photos run one at a time. Originals are never touched. PNG out.",
            Foreground = Palette.Muted, HorizontalAlignment = HorizontalAlignment.Center,
        });
        var pickRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        pickRow.Children.Add(Btn("Choose photos", async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Photos", AllowMultiple = true,
                FileTypeFilter = new[] { new FilePickerFileType("Images") { Patterns = Codec.Extensions.Select(e => "*" + e).ToArray() } },
            });
            AddPaths(files.Select(f => f.TryGetLocalPath()).Where(p => p is not null).Cast<string>());
        }));
        pickRow.Children.Add(Btn("Choose folder", async () =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder of photos" });
            var path = folders.FirstOrDefault()?.TryGetLocalPath();
            if (path is not null) AddPaths(new[] { path });
        }));
        pickRow.Children.Add(Btn("Clear queue", () => { _queue.Clear(); RefreshQueue(); }));
        dropContent.Children.Add(pickRow);
        _dropPanel = new Border
        {
            Background = Palette.Field, BorderBrush = Palette.Accent, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), MinHeight = 170, Padding = new Thickness(16), Child = dropContent,
        };
        DragDrop.SetAllowDrop(_dropPanel, true);
        _dropPanel.AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = DragDropEffects.Copy);
        _dropPanel.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            var paths = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).Where(p => p is not null).Cast<string>();
            if (paths is not null) AddPaths(paths);
        });

        _generate.Background = Palette.Primary;
        _generate.Foreground = Palette.Text;
        _generate.Padding = new Thickness(22, 9);
        _generate.Click += async (_, _) => await GenerateAsync();
        _cancel.Padding = new Thickness(18, 9);
        _cancel.Click += (_, _) => _cts?.Cancel();
        _bar.Foreground = Palette.Accent;
        _bar.Background = Palette.Surface2;

        var right = new StackPanel { Spacing = 12 };
        right.Children.Add(_dropPanel);
        right.Children.Add(Card(_queueText));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        actions.Children.Add(_generate);
        actions.Children.Add(_cancel);
        right.Children.Add(actions);
        right.Children.Add(_bar);
        right.Children.Add(_progressDetail);
        right.Children.Add(Card(_status));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("400,*"), Margin = new Thickness(0, 12, 0, 0) };
        var scroll = new ScrollViewer { Content = left, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetColumn(scroll, 0);
        var rightScroll = new ScrollViewer { Content = right, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetColumn(rightScroll, 1);
        grid.Children.Add(scroll);
        grid.Children.Add(rightScroll);
        return grid;
    }

    private string TaskKey => TaskKeys[Math.Clamp(_task.SelectedIndex, 0, 3)];
    private string Mode => _mode.SelectedIndex == 1 ? "safe" : "standard";

    private void RefreshTask()
    {
        var task = TaskKey;
        _wallpaperControls.IsVisible = task == "wallpaper";
        _createControls.IsVisible = task == "create";
        _resizeControls.IsVisible = task == "resize";
        _dropPanel.IsVisible = task != "create";
        _attempts.IsEnabled = task != "resize";
        if (task == "wallpaper" && string.IsNullOrWhiteSpace(_prompt.Text)) _prompt.Text = Prompts.BackgroundPrompt;
        if (task != "wallpaper" && _prompt.Text == Prompts.BackgroundPrompt) _prompt.Text = "";
        _prompt.IsEnabled = task != "resize";
        _taskInfo.Text = task switch
        {
            "wallpaper" => "Qwen-Image 2.1 4-bit + ausboss outpaint LoRA · 25 steps · guidance 1.0 · whole photo on gray, never cropped, original composited back." +
                           (Engine.QwenInstalled ? "" : " Not downloaded yet — see Setup (11.21 GB + LoRA)."),
            "edit" => "FLUX.2 Klein 4B instruction edit · 4 steps · no mask painting in this engine; the whole frame is regenerated." +
                      (Engine.KleinInstalled ? "" : " Klein is not downloaded yet — see Setup (4.62 GB, optional)."),
            "create" => "FLUX.2 Klein 4B text-to-image · 4 steps." +
                        (Engine.KleinInstalled ? "" : " Klein is not downloaded yet — see Setup (4.62 GB, optional)."),
            _ => "Plain high-quality Lanczos-3 resize. mlx-serve has no AI upscale endpoint, and PanGen does not fake one.",
        };
        if (task == "wallpaper")
        {
            var preset = Presets.All[Math.Clamp(_preset.SelectedIndex, 0, Presets.All.Count - 1)];
            var native = Presets.Canvas(preset, Mode);
            var final = Presets.FinalSize(preset, Mode, _exact7680.IsChecked == true);
            _exact7680.IsVisible = preset.Key == "ultrawide";
            _sizeInfo.Text = native == final
                ? $"Native {native} · final file {final} (final = native). Staging is automatic; minutes a pass is normal."
                : $"Native {native} a stage (about {(Mode == "safe" ? "0.6" : "1")} MP — the engine conditions references at about 1024x1024) · final file {final}, sized up with the real photo composited back. Staging is automatic; minutes a pass is normal.";
        }
        else
        {
            _sizeInfo.Text = task switch
            {
                "edit" => "Edit size follows the photo, capped at 1536 a side and about 1 MP.",
                "create" => $"Native and final: {CreateSizes[Math.Clamp(_createSize.SelectedIndex, 0, CreateSizes.Length - 1)]}.",
                _ => "No model needed. Works before any download.",
            };
        }
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
                _queue.AddRange(Directory.EnumerateFiles(path).Where(Codec.LooksLikeImage).OrderBy(p => p));
            else if (File.Exists(path) && Codec.LooksLikeImage(path))
                _queue.Add(path);
        }
        var distinct = _queue.Distinct().ToList();
        _queue.Clear(); _queue.AddRange(distinct);
        RefreshQueue();
    }

    private void RefreshQueue()
    {
        _queueText.Text = _queue.Count == 0 ? "No photos yet."
            : $"{_queue.Count} photo(s) queued:\n" + string.Join("\n", _queue.Take(12).Select(Path.GetFileName)) +
              (_queue.Count > 12 ? $"\n… and {_queue.Count - 12} more" : "");
    }

    private void RefreshProgress()
    {
        var t = _jobs.Tracker;
        if (t is null) return;
        _bar.IsIndeterminate = t.Indeterminate;
        _bar.Value = t.Percent ?? 0;
        var eta = t.Eta is { } e ? (t.Terminal ? "" : $" · ETA about {FormatTime(e)}") : t.Terminal ? "" : " · ETA after a few real sampler steps";
        _progressDetail.Text =
            $"{t.Headline} · {(t.Percent is { } p ? $"{p:0.0}%" : "no real percent yet")} · pass {Math.Min(t.TotalPasses, t.CompletedPasses + (t.Terminal ? 0 : 1))} of {t.TotalPasses} · elapsed {FormatTime(t.Elapsed)}{eta}";
    }

    private static string FormatTime(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m {t.Seconds:00}s" : $"{t.Seconds}s";

    private async Task GenerateAsync()
    {
        var task = TaskKey;
        try
        {
            if (task != "resize" && _mac.Blocker is { } blocker) { _status.Text = blocker; return; }
            if (task == "wallpaper" && !Engine.QwenInstalled)
            { _status.Text = "Qwen and the outpaint LoRA are not downloaded yet. Open Setup — 11.21 GB + 159 MB, behind the Qwen Research License checkbox."; _tabs.SelectedIndex = 1; return; }
            if (task is "edit" or "create" && !Engine.KleinInstalled)
            { _status.Text = "Klein is not downloaded yet. Open Setup if you want it (4.62 GB, optional) — wallpaper does not need it."; _tabs.SelectedIndex = 1; return; }
            if (task != "create" && _queue.Count == 0) { _status.Text = "Drop a photo or a folder first."; return; }
            var seed = Seeds.Parse(_seed.Text);
            var folder = _output.ResolveForJob();
            var settings = new JobSettings(task,
                Presets.All[Math.Clamp(_preset.SelectedIndex, 0, Presets.All.Count - 1)].Key, Mode,
                _route.SelectedIndex == 1 ? Prompts.OriginalRoute : Prompts.TrainingRoute,
                _prompt.Text ?? "", seed, _attempts.SelectedIndex + 1, _exact7680.IsChecked == true,
                CreateSizes[Math.Clamp(_createSize.SelectedIndex, 0, CreateSizes.Length - 1)],
                _resizeScale.SelectedIndex + 2);
            _cts = new CancellationTokenSource();
            _generate.IsEnabled = false; _cancel.IsEnabled = true;
            var outcome = await Task.Run(() => _jobs.Run(_queue.ToList(), settings, folder, _cts.Token));
            var tracker = _jobs.Tracker!;
            if (outcome.Cancelled)
            {
                tracker.Cancel();
                _status.Text = $"Cancelled. {outcome.Saved.Count} finished file(s) are kept in {folder}." +
                               (outcome.Failures.Count > 0 ? "\n" + string.Join("\n", outcome.Failures) : "");
            }
            else if (outcome.Saved.Count == 0 && outcome.Failures.Count > 0)
            {
                tracker.Fail(outcome.Failures[0]);
                _status.Text = "Failed.\n" + string.Join("\n", outcome.Failures);
            }
            else
            {
                tracker.Done();
                _status.Text = $"Finished: {outcome.Saved.Count} saved to {folder}" +
                               (outcome.Failures.Count > 0 ? $", {outcome.Failures.Count} failed or skipped:\n" + string.Join("\n", outcome.Failures) : ".") +
                               "\n" + string.Join("\n", outcome.Saved.Take(10));
            }
            _status.Foreground = outcome.Failures.Count > 0 && outcome.Saved.Count == 0 ? Palette.Bad : Palette.Text;
            RefreshProgress();
            RefreshHistory();
        }
        catch (Exception ex)
        {
            _jobs.Tracker?.Fail(ex.Message);
            _status.Text = ex.Message;
            _status.Foreground = Palette.Bad;
            RefreshProgress();
            Log.Write("Job error: " + ex);
        }
        finally
        {
            _generate.IsEnabled = true; _cancel.IsEnabled = false;
        }
    }

    // ---------- Setup tab ----------
    private Control BuildSetupTab()
    {
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(0, 12, 0, 0), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(Card(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "This machine", FontWeight = FontWeight.SemiBold, Foreground = Palette.Text },
                Wrap(_mac.Summary, Palette.Muted),
                Wrap(_mac.Blocker ?? "Apple Silicon and macOS 26.2+ check passed. That is a version check, not proof generation works — this build is untested on real Mac hardware.",
                    _mac.Blocker is null ? Palette.Good : Palette.Bad),
                Wrap($"Free disk where PanGen keeps models: {FreeDisk()} · Models live in {AppPaths.DataDir}", Palette.Muted),
            },
        }));

        _licence.Content = "I accept the Qwen Research License (non-commercial research/evaluation only) for Qwen-Image 2.1 and the ausboss outpaint LoRA";
        var downloads = new StackPanel { Spacing = 10 };
        downloads.Children.Add(new TextBlock { Text = "First-run downloads (nothing is bundled)", FontWeight = FontWeight.SemiBold, Foreground = Palette.Text });
        downloads.Children.Add(Wrap(
            $"Engine: mlx-serve {PanGenVersion.EngineVersion}, {Catalog.Human(Catalog.EngineTarball.Bytes)}, MIT with its notices kept. " +
            $"Qwen-Image 2.1 4-bit: {Catalog.Human(Catalog.Qwen.TotalBytes)} — yes, that big — plus the {Catalog.Human(Catalog.Ausboss.Bytes)} outpaint LoRA. " +
            $"Klein 4B: {Catalog.Human(Catalog.Klein.TotalBytes)}, Apache-2.0, optional (edit/create only). " +
            "Pinned revisions, checksum-verified, resume from the bytes on disk, one connection in this beta so the big model takes a while.", Palette.Muted));
        downloads.Children.Add(_licence);
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        links.Children.Add(Btn("Read the Qwen Research License", () => OpenPath(Catalog.QwenLicenceUrl)));
        links.Children.Add(Btn("Apache-2.0", () => OpenPath(Catalog.ApacheUrl)));
        downloads.Children.Add(links);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Btn("Download engine", async () => await DownloadAsync("engine")));
        buttons.Children.Add(Btn("Download Qwen + LoRA (11.37 GB)", async () => await DownloadAsync("qwen"), primary: true));
        buttons.Children.Add(Btn("Download Klein (optional)", async () => await DownloadAsync("klein")));
        buttons.Children.Add(Btn("Cancel download", () => _downloadCts?.Cancel()));
        downloads.Children.Add(buttons);
        _downloadBar.Foreground = Palette.Accent;
        _downloadBar.Background = Palette.Surface2;
        downloads.Children.Add(_downloadBar);
        downloads.Children.Add(_setupStatus);
        panel.Children.Add(Card(downloads));

        var diag = new StackPanel { Spacing = 10 };
        diag.Children.Add(new TextBlock { Text = "Logs & diagnostics", FontWeight = FontWeight.SemiBold, Foreground = Palette.Text });
        diag.Children.Add(Wrap($"App log and engine log live in {AppPaths.LogDir}. After any failure, these are what to send back.", Palette.Muted));
        var diagButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        diagButtons.Children.Add(Btn("Open logs folder", () => { Directory.CreateDirectory(AppPaths.LogDir); OpenPath(AppPaths.LogDir); }));
        diagButtons.Children.Add(Btn("Copy diagnostics", async () =>
        {
            var text = Diagnostics();
            if (Clipboard is not null) await Clipboard.SetTextAsync(text);
            _setupStatus.Text = "Diagnostics copied: version, machine, installed pieces, and the last app/engine log lines.";
        }));
        diag.Children.Add(diagButtons);
        panel.Children.Add(Card(diag));
        return new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    private string FreeDisk()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            return Catalog.Human(FreeBytes());
        }
        catch { return "unknown"; }
    }

    private long FreeBytes()
    {
        try
        {
            var full = Path.GetFullPath(AppPaths.DataDir);
            var drive = DriveInfo.GetDrives().Where(d => d.IsReady && full.StartsWith(d.RootDirectory.FullName))
                .OrderByDescending(d => d.RootDirectory.FullName.Length).FirstOrDefault();
            return drive?.AvailableFreeSpace ?? long.MaxValue;
        }
        catch { return long.MaxValue; }
    }

    private string Diagnostics() => $"""
        PanGen for Mac {PanGenVersion.Version} — {PanGenVersion.Untested}
        Machine: {_mac.Summary}
        Blocker: {_mac.Blocker ?? "none"}
        Engine installed: {Engine.EngineInstalled} · Qwen+LoRA: {Engine.QwenInstalled} · Klein: {Engine.KleinInstalled}
        Data: {AppPaths.DataDir} · Free disk: {FreeDisk()}
        Output folder: {_output.Current}

        --- pangen.log (last 60 lines) ---
        {Log.Tail(Log.Path_, 60)}

        --- mlx-serve.log (last 60 lines) ---
        {Log.Tail(_engine.EngineLogPath, 60)}
        """;

    private void RefreshSetup()
    {
        _setupStatus.Text =
            $"Engine: {(Engine.EngineInstalled ? "installed" : "not downloaded")} · " +
            $"Qwen + LoRA: {(Engine.QwenInstalled ? "installed" : "not downloaded")} · " +
            $"Klein: {(Engine.KleinInstalled ? "installed" : "not downloaded (optional)")}.";
    }

    private async Task DownloadAsync(string what)
    {
        try
        {
            if (_mac.Blocker is { } blocker) { _setupStatus.Text = blocker; return; }
            if (what == "qwen" && _licence.IsChecked != true)
            {
                _setupStatus.Text = "Qwen needs the licence checkbox first. It is the Qwen Research License — non-commercial use only — whatever the model card says.";
                return;
            }
            var needed = what switch
            {
                "engine" => Catalog.EngineTarball.Bytes * 3,
                "qwen" => Catalog.Qwen.TotalBytes + Catalog.Ausboss.Bytes + 1_000_000_000,
                _ => Catalog.Klein.TotalBytes + 1_000_000_000,
            };
            if (FreeBytes() < needed)
            {
                _setupStatus.Text = $"Not enough free disk: this needs about {Catalog.Human(needed)} with headroom, and {FreeDisk()} is free.";
                return;
            }
            _downloadCts = new CancellationTokenSource();
            var ct = _downloadCts.Token;
            await Task.Run(async () =>
            {
                using var downloader = new Downloader();
                void Progress(Downloader.Progress p) => Dispatcher.UIThread.Post(() =>
                {
                    _downloadBar.Value = p.TotalBytes > 0 ? 100.0 * p.DoneBytes / p.TotalBytes : 0;
                    _setupStatus.Text = $"{p.File} — {Catalog.Human(p.DoneBytes)} of {Catalog.Human(p.TotalBytes)}" +
                        (p.BytesPerSecond > 0 ? $" · {Catalog.Human((long)p.BytesPerSecond)}/s" : "") +
                        " · real bytes on disk; cancel keeps the partial.";
                });
                if (what == "engine" || !Engine.EngineInstalled && what != "engine")
                {
                    var tarball = Path.Combine(AppPaths.DataDir, "Engine", Catalog.EngineTarball.Path);
                    await downloader.Download(Catalog.EngineUrl, Catalog.EngineTarball, tarball, Progress, 0, Catalog.EngineTarball.Bytes, ct);
                    Engine.UnpackEngine(tarball);
                    if (what == "engine") return;
                }
                if (what == "qwen")
                {
                    var total = Catalog.Qwen.TotalBytes + Catalog.Ausboss.Bytes;
                    long done = 0;
                    foreach (var f in Catalog.Qwen.Files)
                    {
                        await downloader.Download(Catalog.Qwen.BaseUrl + f.Path, f, Path.Combine(AppPaths.QwenDir, f.Path), Progress, done, total, ct);
                        done += f.Bytes;
                    }
                    await downloader.Download(Catalog.AusbossUrl, Catalog.Ausboss, AppPaths.LoraPath, Progress, done, total, ct);
                }
                else if (what == "klein")
                {
                    long done = 0;
                    foreach (var f in Catalog.Klein.Files)
                    {
                        await downloader.Download(Catalog.Klein.BaseUrl + f.Path, f, Path.Combine(AppPaths.KleinDir, f.Path), Progress, done, Catalog.Klein.TotalBytes, ct);
                        done += f.Bytes;
                    }
                }
            }, ct);
            _downloadBar.Value = 100;
            RefreshSetup();
            _setupStatus.Text += " Download verified by size and checksum.";
            RefreshTask();
        }
        catch (OperationCanceledException)
        {
            _setupStatus.Text = "Download cancelled. The partial files were kept; pressing download again resumes them.";
        }
        catch (Exception ex)
        {
            _setupStatus.Text = "Download failed: " + ex.Message;
            _setupStatus.Foreground = Palette.Bad;
            Log.Write("Download error: " + ex);
        }
    }

    // ---------- History / text tabs ----------
    private Control BuildHistoryTab()
    {
        var panel = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 10) };
        top.Children.Add(Btn("Refresh", RefreshHistory));
        top.Children.Add(Btn("Open output folder", () => OpenPath(_output.Current)));
        top.Children.Add(new TextBlock
        {
            Text = "Newest first. The original photo is never copied — only its name — so rerunning means adding the photo again.",
            Foreground = Palette.Muted, VerticalAlignment = VerticalAlignment.Center,
        });
        DockPanel.SetDock(top, Dock.Top);
        panel.Children.Add(top);
        _historyList.Background = Palette.Panel;
        panel.Children.Add(_historyList);
        return panel;
    }

    private void RefreshHistory()
    {
        try
        {
            var entries = new HistoryStore().Load();
            _historyList.ItemsSource = entries.Count == 0
                ? new[] { "Nothing yet. Finished images land here with the folder they are really in." }
                : entries.Select(e =>
                {
                    string Get(string k) => e.TryGetValue(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : "";
                    var exists = File.Exists(Path.Combine(Get("output_dir"), Get("file")));
                    return $"{Get("timestamp")[..Math.Min(16, Get("timestamp").Length)].Replace('T', ' ')} · {Get("file")} · {Get("route")} · " +
                           $"native {Get("native_generation_resolution")} → {Get("final_file_resolution")} · {Get("output_dir")}{(exists ? "" : " · (file not there now)")}";
                }).ToArray();
        }
        catch (Exception ex) { _historyList.ItemsSource = new[] { "History could not be read: " + ex.Message }; }
    }

    private static Control TextTab(string text) => new ScrollViewer
    {
        Content = new TextBlock
        {
            Text = text, Foreground = Palette.Text, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 16, 24, 24), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left, LineHeight = 21,
        },
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
    };
}
