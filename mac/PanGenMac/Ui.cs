using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using PanGenMac.Core;

namespace PanGenMac;

/// Dark charcoal-navy, flat, violet only where it means something.
/// Same palette values as the Windows build (contrast-checked there).
public static class Palette
{
    public static SolidColorBrush B(int r, int g, int b) => new(Color.FromRgb((byte)r, (byte)g, (byte)b));
    public static readonly SolidColorBrush Bg = B(23, 20, 18);          // #171412
    public static readonly SolidColorBrush Panel = B(30, 26, 23);       // #1E1A17
    public static readonly SolidColorBrush Surface = B(38, 33, 29);     // #26211D card
    public static readonly SolidColorBrush Surface2 = B(46, 40, 34);    // #2E2822 card 2
    public static readonly SolidColorBrush Field = B(18, 16, 14);       // #12100E photo well
    public static readonly SolidColorBrush PhotoHover = B(30, 25, 21);  // #1E1915
    public static readonly SolidColorBrush Line = B(69, 59, 49);        // #453B31
    public static readonly SolidColorBrush Text = B(245, 240, 232);     // #F5F0E8
    public static readonly SolidColorBrush Muted = B(188, 174, 158);    // #BCAE9E
    public static readonly SolidColorBrush Faint = B(157, 142, 125);    // #9D8E7D
    public static readonly SolidColorBrush Accent = B(217, 142, 50);    // #D98E32
    public static readonly SolidColorBrush AccentSoft = B(61, 42, 23);  // #3D2A17 selected
    public static readonly SolidColorBrush AccentText = B(240, 181, 107); // #F0B56B
    public static readonly SolidColorBrush Primary = B(201, 122, 36);   // #C97A24 Generate
    public static readonly SolidColorBrush PrimaryText = B(32, 19, 7);  // #201307
    public static readonly SolidColorBrush MenuBg = B(43, 37, 31);      // #2B251F
    public static readonly SolidColorBrush MenuLine = B(102, 85, 68);   // #665544
    public static readonly SolidColorBrush Good = B(74, 200, 140);      // #4AC88C
    public static readonly SolidColorBrush Bad = B(238, 123, 114);      // #EE7B72
    public static readonly SolidColorBrush Gold = B(240, 181, 107);
    public static readonly SolidColorBrush ToastGood = B(26, 46, 36);
    public static readonly SolidColorBrush ToastBad = B(58, 28, 26);
}

/// PanGen 2.0 final layout, matching Windows E1/F1b/G1: top toolbar
/// (Output folder first on the right), fixed left control panel, results
/// right with F1b tile buttons + custom menu, full-size view instead of
/// an inspector, Complete! banner, G1 cast iron + amber. Code-only UI.
public sealed class MainWindow : Window
{
    private readonly Engine _engine = new();
    private readonly Jobs _jobs;
    private readonly OutputFolderSetting _output = new();
    private readonly MacInfo _mac = MacInfo.Detect();
    private readonly List<string> _queue = new();
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _downloadCts;
    private bool _running;
    private bool _downloading;
    private bool _updating;
    private readonly UpdateSettings _updateSettings = UpdateSettings.Load();
    private UpdateRelease? _pendingUpdate;
    private bool _updateDialogOpen;
    private Button _pauseBtn = new() { Content = "Pause" };
    private Button _retryFailedBtn = new() { Content = "Retry failed", IsEnabled = false };
    private List<string> _lastFailedFiles = new();
    private JobSettings? _lastSettings;
    private string _lastFolder = "";
    private List<Dictionary<string, JsonElement>> _historyEntries = new();
    private readonly TextBlock _updateStatus = Wrap("", Palette.Muted);
    private readonly CheckBox _checkStartup = new()
    {
        Content = "Check for Mac updates on launch (one quiet check; Windows releases are never offered)",
    };
    private bool Busy => _running || _downloading || _updating;

    // Views: 0 Make, 1 Models/Setup, 2 History, 3 Help, 4 About, 5 Settings.
    private readonly Panel _viewHost = new();
    private readonly List<Control> _views = new();
    private int _viewIndex;
    private int _taskIndex;
    private readonly Button[] _taskButtons = new Button[4];
    private Button _historyBtn = new(), _modelsBtn = new(), _settingsBtn = new(), _moreBtn = new();
    private readonly Border _dropGlow = new()
    {
        BorderBrush = Palette.Accent, BorderThickness = new Thickness(3),
        IsHitTestVisible = false, IsVisible = false,
    };

    // Make-view controls.
    private readonly ComboBox _preset = new() { Width = 250 };
    private readonly ComboBox _route = new() { Width = 220 };
    private readonly ComboBox _attempts = new() { Width = 150 };
    private readonly ComboBox _createSize = new() { Width = 180 };
    private readonly ComboBox _resizeScale = new() { Width = 110 };
    private readonly CheckBox _exact7680 = new() { Content = "Exact 7680x2160 file (sized up, not native, not AI upscale)" };
    private readonly ComboBox _model = new() { Width = 210 };
    private readonly ComboBox _canvas = new() { Width = 252 };
    private readonly StackPanel _modelRow = new();
    private readonly StackPanel _canvasRow = new();
    private readonly StackPanel _sizeSection = new();
    private readonly StackPanel _promptSection = new();
    private int _editModelIdx, _createModelIdx;
    private bool _modelSyncing;
    private readonly TextBox _prompt = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 58 };
    private readonly TextBlock _promptLabel = new() { Text = "Prompt", Foreground = Palette.Faint, FontSize = 12 };
    private readonly TextBox _seed = new() { Watermark = "Blank for random", Width = 150 };
    private readonly TextBlock _taskInfo = Wrap("", Palette.Muted, 12);
    private readonly TextBlock _sizeInfo = Wrap("", Palette.AccentText, 12);
    private readonly TextBlock _sizeLabel = new() { Foreground = Palette.Faint, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _queueText = new()
    {
        Text = "No photos queued.", Foreground = Palette.Muted, FontSize = 11.5,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 240,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _status = new()
    {
        Text = "Ready.", Foreground = Palette.Text, TextWrapping = TextWrapping.Wrap,
        MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _progressDetail = Wrap("", Palette.Faint, 11);
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 100, Height = 8 };
    private readonly Button _generate = new() { Content = "Generate" };
    private readonly Button _cancel = new() { Content = "Cancel", IsEnabled = false };
    private readonly TextBlock _outputText = new() { Foreground = Palette.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _outputPathText = new()
    {
        Foreground = Palette.Muted, FontSize = 11.5, MaxWidth = 430,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
    };
    private StackPanel _routeRow = new();
    private readonly Border _firstRunBanner = new() { IsVisible = false };
    private readonly TextBlock _firstRunText = Wrap("", Palette.Text, 13);
    private readonly Border _modelsDot = new()
    {
        Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Palette.Gold,
        VerticalAlignment = VerticalAlignment.Center, IsVisible = false,
    };

    // Results grid + tiles.
    private sealed class ResultItem
    {
        public required string Path;
        public string Route = "", Prompt = "", Timestamp = "", NativeRes = "", FinalRes = "";
        public bool IsNew;
        public bool Hover;
        public string BeforePath = "";
        public Panel ImagePanel = new();
        public Bitmap? Thumb;
        public Border Root = new();
        public Image ImageControl = new();
        public Border NewBadge = new();
        public TextBlock Star = new();
        public string FileName => System.IO.Path.GetFileName(Path);
    }
    private readonly List<ResultItem> _results = new();
    private readonly HashSet<string> _favorites = new(StringComparer.Ordinal);
    private readonly WrapPanel _wrap = new() { Orientation = Orientation.Horizontal };
    private readonly CheckBox _favFilter = new() { Content = "Favorites" };
    private readonly TextBlock _emptyResults = Wrap(
        "No results yet. Finished images land here, newest first — and the latest ones come back on relaunch.",
        Palette.Muted, 13);
    private Border? _progressTile;
    private readonly TextBlock _progressTilePercent = new()
    {
        Text = "…", FontSize = 22, FontWeight = FontWeight.SemiBold, Foreground = Palette.AccentText,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    private readonly TextBlock _progressTilePhase = new()
    {
        Text = "Working…", FontSize = 10.5, Foreground = Palette.Muted, TextWrapping = TextWrapping.Wrap,
        MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center,
    };
    private ResultItem? _selected;
    private Window? _fullView;
    private ResultItem? _fullViewItem;
    private readonly Border _completeBanner = new() { IsVisible = false };
    private readonly TextBlock _completeText = Wrap("", Palette.Text, 13.5);
    private readonly DispatcherTimer _completeTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private ResultItem? _completeItem;
    private readonly CheckBox _soundCheck = new()
    {
        Content = "Completion sound — the steak sizzle (on by default)",
    };

    // Toast.
    private readonly Border _toast = new() { IsVisible = false, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8) };
    private readonly TextBlock _toastText = new() { Foreground = Palette.Text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(7) };

    // Models / History views.
    private readonly TextBlock _setupStatus = Wrap("", Palette.Text);
    private readonly ProgressBar _downloadBar = new() { Minimum = 0, Maximum = 100, Height = 10 };
    private readonly CheckBox _licence = new();
    private readonly ListBox _historyList = new();
    private readonly TextBlock _favCount = Wrap("", Palette.Muted);

    private static readonly string[] TaskKeys = { "wallpaper", "edit", "create", "resize" };
    private static readonly string[] TaskNames = { "Wallpaper", "Edit", "Create", "Upscale" };
    private static readonly Size2[] CreateSizes =
        { new(1024, 1024), new(1312, 736), new(832, 1216), new(1536, 864), new(864, 1536), new(768, 768) };

    public MainWindow()
    {
        _jobs = new Jobs(_engine);
        Title = $"PanGen {PanGenVersion.Version} — {PanGenVersion.Untested}";
        Width = 1280; Height = 880; MinWidth = 1080; MinHeight = 700;
        Background = Palette.Bg;
        AppPaths.Ensure();
        LoadFavorites();
        Log.Write($"PanGen for Mac {PanGenVersion.Version} started. {PanGenVersion.Untested}. {_mac.Summary}");

        _views.Add(BuildMakeView());
        _views.Add(BuildModelsView());
        _views.Add(BuildHistoryView());
        _views.Add(TextView(Copy.Help));
        _views.Add(BuildAboutView());
        _views.Add(BuildSettingsView());
        foreach (var v in _views) _viewHost.Children.Add(v);

        var root = new DockPanel();
        var toolbar = BuildToolbar();
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        var statusBar = BuildStatusBar();
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(statusBar);
        root.Children.Add(_viewHost);

        var shell = new Panel();
        shell.Children.Add(root);
        shell.Children.Add(_dropGlow);
        Content = shell;

        _jobs.Status = s => Dispatcher.UIThread.Post(() => _status.Text = s);
        _jobs.ProgressChanged = () => Dispatcher.UIThread.Post(RefreshProgress);
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); _toast.IsVisible = false; };
        _completeTimer.Tick += (_, _) => { _completeTimer.Stop(); _completeBanner.IsVisible = false; };
        _editModelIdx = _createModelIdx = Engine.QwenInstalled ? 0 : 1;
        // G1 colours for the tile ··· flyout menus.
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<MenuFlyoutPresenter>())
        {
            Setters =
            {
                new Avalonia.Styling.Setter(BackgroundProperty, Palette.MenuBg),
                new Avalonia.Styling.Setter(BorderBrushProperty, Palette.MenuLine),
                new Avalonia.Styling.Setter(BorderThicknessProperty, new Thickness(1)),
            },
        });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<MenuItem>())
        {
            Setters = { new Avalonia.Styling.Setter(ForegroundProperty, Palette.Text) },
        });

        // Drop anywhere on the window, with a whole-window glow.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            var hasFiles = e.Data.Contains(DataFormats.Files);
            e.DragEffects = hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
            _dropGlow.IsVisible = hasFiles;
        });
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => _dropGlow.IsVisible = false);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            _dropGlow.IsVisible = false;
            var paths = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).Where(p => p is not null).Cast<string>();
            if (paths is null) return;
            AddPaths(paths);
            ShowView(0);
        });
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

        RefreshOutputStrip();
        SetTask(0);
        // Very first launch with nothing installed: land on Models, where the
        // downloads live, instead of a Make screen that cannot generate yet.
        // (Real-Mac feedback, 1.0-beta.1: the download was not obvious.)
        ShowView(!Engine.EngineInstalled && !Engine.QwenInstalled ? 1 : 0);
        RefreshFirstRun();
        RefreshSetup();
        RefreshHistory();
        RestoreResults();
        // Queue restore: paths only, originals never copied; missing
        // files were already dropped by QueueStore.
        _queue.AddRange(new QueueStore().Load().Where(Codec.LooksLikeImage));
        RefreshQueue();
        if (_queue.Count > 0)
            _status.Text = $"Restored {_queue.Count} queued photo(s) from last time. Press Generate when ready.";
        Closing += (_, _) => { _cts?.Cancel(); _downloadCts?.Cancel(); _engine.Stop(); };
        // One quiet background update check on launch (Mac pre-releases
        // only). Silent if current/offline/rate-limited; never while busy.
        if (_updateSettings.CheckOnStartup &&
            Environment.GetEnvironmentVariable("PANGEN_QA_SHOT") is null &&
            Environment.GetEnvironmentVariable("PANGEN_NO_UPDATE_CHECK") is null)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(3000);
                var update = await Updater.CheckAsync(PanGenVersion.Version,
                    _updateSettings.SkippedVersion);
                if (update is not null)
                    Dispatcher.UIThread.Post(() =>
                    {
                        _pendingUpdate = update;
                        MaybeShowPendingUpdate();
                    });
            });
        }
    }

    /// QA screenshots: 0=Make, 1=Setup/Models, 2=History, 3=Help, 4=About (5=Settings).
    public void SelectTab(int i) => ShowView(Math.Clamp(i, 0, _views.Count - 1));
    public void SelectTask(int i) { SetTask(Math.Clamp(i, 0, 3)); ShowView(0); }
    /// QA screenshots only: select the newest result (the full-size view
    /// is a separate window and is not part of the main-window render).
    public void QaInspectFirst() { if (_results.Count > 0) { ShowView(0); SelectItem(_results[0]); } }

    private void ShowView(int i)
    {
        _viewIndex = i;
        for (var k = 0; k < _views.Count; k++) _views[k].IsVisible = k == i;
        if (i == 1) RefreshSetup();
        if (i == 2) RefreshHistory();
        if (i == 5) RefreshSettings();
        RefreshNav();
    }

    // ---------- small helpers ----------
    private static TextBlock Wrap(string text, IBrush brush, double size = 13) =>
        new() { Text = text, Foreground = brush, TextWrapping = TextWrapping.Wrap, FontSize = size };
    private static TextBlock Label(string text) =>
        new() { Text = text, Foreground = Palette.Faint, FontSize = 12 };
    private static Border Card(Control child) => new()
    {
        Background = Palette.Panel, BorderBrush = Palette.Line, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6), Padding = new Thickness(12), Child = child,
    };
    private static Button Btn(string text, Action onClick, bool primary = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 6), CornerRadius = new CornerRadius(6) };
        if (primary) { b.Background = Palette.Primary; b.Foreground = Palette.PrimaryText; b.FontWeight = FontWeight.SemiBold; }
        b.Click += (_, _) => onClick();
        AddHoverPaint(b);
        return b;
    }

    /// Hover is colour only — no lift, no scale, no layout movement
    /// (the Windows H1 rule: movement read as jumpy). Buttons warm their
    /// background; tiles light their whole frame (see RefreshTileChrome).
    private static void AddHoverPaint(Button b)
    {
        IBrush? normal = null;
        b.PointerEntered += (_, _) =>
        {
            normal = b.Background;
            b.Background = b.Background == Palette.Primary ? Palette.Accent : Palette.Surface2;
        };
        b.PointerExited += (_, _) => { if (normal is not null) b.Background = normal; };
    }

    private static void OpenPath(string path)
    {
        try
        {
            var exe = OperatingSystem.IsMacOS() ? "/usr/bin/open" : OperatingSystem.IsWindows() ? "explorer" : "xdg-open";
            Process.Start(new ProcessStartInfo(exe, path) { UseShellExecute = false });
        }
        catch (Exception ex) { Log.Write($"Open failed for {path}: {ex.Message}"); }
    }

    private static void RevealPath(string path)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
                Process.Start(new ProcessStartInfo("/usr/bin/open", $"-R \"{path}\"") { UseShellExecute = false });
            else if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer", $"/select,\"{path}\"") { UseShellExecute = false });
            else
                Process.Start(new ProcessStartInfo("xdg-open", Path.GetDirectoryName(path) ?? path) { UseShellExecute = false });
        }
        catch (Exception ex) { Log.Write($"Reveal failed for {path}: {ex.Message}"); }
    }

    // ---------- toolbar / status bar ----------
    private Button NavButton(string text, Action onClick)
    {
        var b = new Button
        {
            Content = text, Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent, BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Transparent, Foreground = Palette.Text, FontSize = 13.5,
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static void StyleNav(Button b, bool active)
    {
        b.Background = active ? Palette.AccentSoft : Brushes.Transparent;
        b.BorderBrush = active ? Palette.Accent : Brushes.Transparent;
        b.Foreground = active ? Palette.AccentText : Palette.Text;
        b.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
    }

    private void RefreshNav()
    {
        for (var i = 0; i < 4; i++) StyleNav(_taskButtons[i], _viewIndex == 0 && _taskIndex == i);
        StyleNav(_historyBtn, _viewIndex == 2);
        StyleNav(_modelsBtn, _viewIndex == 1);
        if (_viewIndex != 1 && !Engine.QwenInstalled)
        {
            // Models missing: make the button impossible to miss.
            _modelsBtn.BorderBrush = Palette.Accent;
            _modelsBtn.Foreground = Palette.AccentText;
            _modelsBtn.FontWeight = FontWeight.SemiBold;
        }
        _modelsDot.IsVisible = !Engine.QwenInstalled;
        StyleNav(_settingsBtn, _viewIndex == 5);
        StyleNav(_moreBtn, _viewIndex is 3 or 4);
    }

    private Control BuildToolbar()
    {
        var left = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock
        {
            Text = "PanGen", FontSize = 25, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text,
        });
        left.Children.Add(new TextBlock { Text = Copy.Subtitle, FontSize = 11.5, Foreground = Palette.Muted });
        left.Children.Add(new TextBlock
        {
            Text = "This build is untested on real Mac hardware.", FontSize = 11, Foreground = Palette.AccentText,
        });

        var tasks = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        for (var i = 0; i < 4; i++)
        {
            var idx = i;
            _taskButtons[i] = NavButton(TaskNames[i], () => { SetTask(idx); ShowView(0); });
            _taskButtons[i].Padding = new Thickness(13, 8);
            _taskButtons[i].FontSize = 14;
            tasks.Children.Add(_taskButtons[i]);
        }

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
        };
        _historyBtn = NavButton("History", () => ShowView(2));
        _modelsBtn = NavButton("Models", () => ShowView(1));
        _modelsBtn.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { new TextBlock { Text = "Models", VerticalAlignment = VerticalAlignment.Center }, _modelsDot },
        };
        ToolTip.SetTip(_modelsBtn, "Engine and model downloads");
        _settingsBtn = NavButton("Settings", () => ShowView(5));
        // Gear glyph that rotates on hover; the button itself still lifts.
        var gear = new TextBlock
        {
            Text = "⚙", FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = RelativePoint.Center,
            Transitions = new Transitions
            {
                new TransformOperationsTransition
                {
                    Property = Visual.RenderTransformProperty,
                    Duration = TimeSpan.FromMilliseconds(220),
                },
            },
        };
        _settingsBtn.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { gear, new TextBlock { Text = "Settings", VerticalAlignment = VerticalAlignment.Center } },
        };
        _settingsBtn.PointerEntered += (_, _) => gear.RenderTransform = TransformOperations.Parse("rotate(50deg)");
        _settingsBtn.PointerExited += (_, _) => gear.RenderTransform = TransformOperations.Identity;

        _moreBtn = NavButton("More ▾", () => { });
        var helpItem = new MenuItem { Header = "Help & limits" };
        helpItem.Click += (_, _) => ShowView(3);
        var aboutItem = new MenuItem { Header = "About" };
        aboutItem.Click += (_, _) => ShowView(4);
        _moreBtn.Flyout = new MenuFlyout { Items = { helpItem, aboutItem } };

        var outputBtn = new Button
        {
            Content = "Output folder", Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent, BorderThickness = new Thickness(1),
            BorderBrush = Palette.Accent, Foreground = Palette.AccentText, FontSize = 13.5,
        };
        ToolTip.SetTip(outputBtn, "Open the folder new images go to");
        outputBtn.Click += (_, _) =>
        {
            if (Directory.Exists(_output.Current)) OpenPath(_output.Current);
            else _status.Text = $"The output folder {_output.Current} is not there right now. Change it or reset it in Settings.";
        };
        AddHoverPaint(outputBtn);
        right.Children.Add(outputBtn);
        right.Children.Add(_historyBtn);
        right.Children.Add(_modelsBtn);
        right.Children.Add(_settingsBtn);
        right.Children.Add(_moreBtn);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(left, 0); Grid.SetColumn(tasks, 1); Grid.SetColumn(right, 2);
        grid.Children.Add(left); grid.Children.Add(tasks); grid.Children.Add(right);
        return new Border
        {
            Background = Palette.Panel, BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(16, 8), Child = grid,
        };
    }

    private Control BuildStatusBar()
    {
        var machine = _mac.IsMac
            ? $"{_mac.Chip} · {(_mac.RamBytes > 0 ? $"{_mac.RamBytes / 1073741824.0:0.#} GB" : "RAM unknown")}"
            : "Not a Mac — development/QA run";
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto") };
        var sep1 = new TextBlock { Text = "  ·  ", Foreground = Palette.Faint, VerticalAlignment = VerticalAlignment.Center };
        var sep2 = new TextBlock { Text = "  ·  ", Foreground = Palette.Faint, VerticalAlignment = VerticalAlignment.Center };
        var machineText = new TextBlock
        {
            Text = machine, Foreground = Palette.Faint, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_status, 0); Grid.SetColumn(sep1, 1); Grid.SetColumn(_outputPathText, 2);
        Grid.SetColumn(sep2, 3); Grid.SetColumn(machineText, 4);
        grid.Children.Add(_status); grid.Children.Add(sep1); grid.Children.Add(_outputPathText);
        grid.Children.Add(sep2); grid.Children.Add(machineText);
        return new Border
        {
            Background = Palette.Panel, BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 6), Child = grid,
        };
    }

    private void RefreshOutputStrip()
    {
        var current = _output.Current;
        _outputPathText.Text = _output.Problem ?? current;
        _outputPathText.Foreground = _output.Problem is null ? Palette.Muted : Palette.Bad;
        _outputText.Text = _output.Problem ?? current;
        _outputText.Foreground = _output.Problem is null ? Palette.Muted : Palette.Bad;
    }

    private async Task ChangeOutputFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Output folder" });
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (path is null) return;
        var error = _output.Choose(path);
        _status.Text = error ?? $"New images go to {path}. Old images were not moved or deleted.";
        _status.Foreground = error is null ? Palette.Text : Palette.Bad;
        RefreshOutputStrip();
    }

    // ---------- Make view ----------
    private static TextBlock SectionLabel(string text) => new()
    {
        Text = text, FontSize = 11, FontWeight = FontWeight.Bold,
        Foreground = Palette.Faint, Margin = new Thickness(0, 4, 0, 0),
    };

    private static StackPanel OptionRow(string label, Control control)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new TextBlock
        {
            Text = label, Foreground = Palette.Faint, FontSize = 12, Width = 74,
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(control);
        return row;
    }

    private Control BuildMakeView()
    {
        _preset.ItemsSource = Presets.All.Select(p => p.Label).ToArray();
        _preset.SelectedIndex = 2;
        _route.ItemsSource = new[] { "Training prompt (default)", "Original prompt" };
        _route.SelectedIndex = 0;
        _attempts.ItemsSource = new[] { "1 attempt", "2 attempts", "3 attempts", "4 attempts", "5 attempts", "6 attempts" };
        _attempts.SelectedIndex = 0;
        _createSize.ItemsSource = CreateSizes.Select(s => s.ToString()).ToArray();
        _createSize.SelectedIndex = 0;
        _resizeScale.ItemsSource = new[] { "2x", "3x", "4x" };
        _resizeScale.SelectedIndex = 0;
        _canvas.ItemsSource = new[] { "Standard — about 1 MP a stage", "Safe — about 0.6 MP, less memory" };
        _canvas.SelectedIndex = 0;
        _prompt.Text = Prompts.BackgroundPrompt;
        foreach (var c in new[] { _preset, _route, _createSize, _resizeScale, _canvas })
            c.SelectionChanged += (_, _) => RefreshTask();
        _exact7680.IsCheckedChanged += (_, _) => RefreshTask();
        _model.SelectionChanged += (_, _) =>
        {
            if (_modelSyncing) return;
            if (_taskIndex == 1) _editModelIdx = _model.SelectedIndex;
            if (_taskIndex == 2) _createModelIdx = _model.SelectedIndex;
            RefreshTask();
        };

        // YOUR IMAGE: the drop box (dropping works anywhere on the window).
        var dropContent = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        dropContent.Children.Add(new TextBlock
        {
            Text = Copy.DropTitle, FontSize = 15, FontWeight = FontWeight.SemiBold,
            Foreground = Palette.Text, HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        });
        dropContent.Children.Add(new TextBlock
        {
            Text = "Photos run one at a time. Originals are never touched. PNG out.",
            FontSize = 11.5, Foreground = Palette.Muted, HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        });
        var pickRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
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
        dropContent.Children.Add(pickRow);
        var dropPanel = new Border
        {
            Background = Palette.Field, BorderBrush = Palette.Accent, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 10), Child = dropContent,
        };
        var queueRow = new WrapPanel { Orientation = Orientation.Horizontal };
        _queueText.MaxWidth = 360;
        _queueText.Margin = new Thickness(0, 2, 0, 0);
        queueRow.Children.Add(Btn("Paste", async () => await TryPasteAsync(typingInTextBox: false)));
        _pauseBtn = Btn("Pause", () =>
        {
            _jobs.Paused = !_jobs.Paused;
            _pauseBtn.Content = _jobs.Paused ? "Resume" : "Pause";
            _status.Text = _jobs.Paused
                ? "Paused. The pass already generating will finish; the rest of the queue waits. Cancel still works."
                : "Resumed.";
        });
        queueRow.Children.Add(_pauseBtn);
        _retryFailedBtn = Btn("Retry failed", async () =>
        {
            if (_running) { _status.Text = "A job is already running — wait for it or cancel it first."; return; }
            if (_lastSettings is null || _lastFailedFiles.Count == 0)
            {
                _status.Text = "Nothing failed in the last job.";
                return;
            }
            var files = _lastFailedFiles.Where(File.Exists).ToList();
            if (files.Count == 0) { _status.Text = "The failed photos are not there anymore."; return; }
            await RunJobAsync(files, _lastSettings, _lastFolder);
        });
        _retryFailedBtn.IsEnabled = false;
        queueRow.Children.Add(_retryFailedBtn);
        queueRow.Children.Add(Btn("Clear", () => { _queue.Clear(); RefreshQueue(); }));
        foreach (var b in queueRow.Children.OfType<Button>()) b.Margin = new Thickness(0, 0, 6, 6);

        // SIZE section: one labelled combo per task + the size explainer.
        var sizeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sizeRow.Children.Add(_sizeLabel);
        sizeRow.Children.Add(_preset);
        sizeRow.Children.Add(_createSize);
        sizeRow.Children.Add(_resizeScale);
        _sizeSection.Spacing = 6;
        _sizeSection.Children.Add(SectionLabel("SIZE"));
        _sizeSection.Children.Add(sizeRow);
        _sizeSection.Children.Add(_sizeInfo);

        // Prompt section (label is per task, set in RefreshTask).
        _prompt.Height = 52;
        _promptSection.Spacing = 4;
        _promptLabel.TextWrapping = TextWrapping.Wrap;
        _promptSection.Children.Add(_promptLabel);
        _promptSection.Children.Add(_prompt);

        // OPTIONS: attempts, seed, prompt route (wallpaper), model, canvas.
        _routeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _routeRow.Children.Add(new TextBlock
        {
            Text = "Prompt route", Foreground = Palette.Faint, FontSize = 12, Width = 74,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _routeRow.Children.Add(_route);
        _modelRow.Children.Clear();
        _modelRow.Children.Add(OptionRow("Model", _model));
        _canvasRow.Children.Clear();
        _canvasRow.Children.Add(OptionRow("Canvas", _canvas));
        var options = new StackPanel { Spacing = 7 };
        options.Children.Add(SectionLabel("OPTIONS"));
        options.Children.Add(OptionRow("Attempts", _attempts));
        options.Children.Add(OptionRow("Seed", _seed));
        options.Children.Add(_routeRow);
        options.Children.Add(_modelRow);
        options.Children.Add(_canvasRow);
        options.Children.Add(_exact7680);

        // Generate block: big amber Generate + Cancel, progress under.
        _generate.Background = Palette.Primary;
        _generate.Foreground = Palette.PrimaryText;
        _generate.FontWeight = FontWeight.SemiBold;
        _generate.Padding = new Thickness(26, 9);
        _generate.FontSize = 15;
        _generate.CornerRadius = new CornerRadius(6);
        _generate.Click += async (_, _) => await GenerateAsync();
        AddHoverPaint(_generate);
        _cancel.Padding = new Thickness(16, 9);
        _cancel.CornerRadius = new CornerRadius(6);
        _cancel.Click += (_, _) => _cts?.Cancel();
        _bar.Foreground = Palette.Accent;
        _bar.Background = Palette.Surface2;
        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actionRow.Children.Add(_generate);
        actionRow.Children.Add(_cancel);
        var generateBlock = new StackPanel { Spacing = 7 };
        generateBlock.Children.Add(actionRow);
        generateBlock.Children.Add(_bar);
        generateBlock.Children.Add(_progressDetail);

        // The left panel, E1: YOUR IMAGE / SIZE / prompt / OPTIONS / Generate.
        var panelStack = new StackPanel { Spacing = 8 };
        panelStack.Children.Add(SectionLabel("YOUR IMAGE"));
        panelStack.Children.Add(dropPanel);
        panelStack.Children.Add(_queueText);
        panelStack.Children.Add(queueRow);
        panelStack.Children.Add(_sizeSection);
        panelStack.Children.Add(_promptSection);
        panelStack.Children.Add(options);
        panelStack.Children.Add(generateBlock);
        panelStack.Children.Add(_taskInfo);
        var panelScroll = new ScrollViewer
        {
            Content = panelStack, Width = 392,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        var leftPanel = new Border
        {
            Background = Palette.Panel, BorderBrush = Palette.Line,
            BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(14, 12),
            Child = panelScroll,
        };

        // Complete! banner: green, directly above Results, ~6 s, View + x.
        var completeGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        _completeText.VerticalAlignment = VerticalAlignment.Center;
        var viewBtn = Btn("View", () =>
        {
            _completeTimer.Stop();
            _completeBanner.IsVisible = false;
            _completeItem?.Root.BringIntoView();
        });
        viewBtn.Background = Brushes.Transparent;
        var completeClose = Btn("✕", () => { _completeTimer.Stop(); _completeBanner.IsVisible = false; });
        completeClose.Background = Brushes.Transparent;
        completeClose.BorderThickness = new Thickness(0);
        Grid.SetColumn(_completeText, 0); Grid.SetColumn(viewBtn, 1); Grid.SetColumn(completeClose, 2);
        completeGrid.Children.Add(_completeText); completeGrid.Children.Add(viewBtn); completeGrid.Children.Add(completeClose);
        _completeBanner.Background = Palette.ToastGood;
        _completeBanner.BorderBrush = Palette.Good;
        _completeBanner.BorderThickness = new Thickness(1);
        _completeBanner.CornerRadius = new CornerRadius(6);
        _completeBanner.Padding = new Thickness(12, 7);
        _completeBanner.Margin = new Thickness(0, 0, 0, 8);
        _completeBanner.Child = completeGrid;

        // Toast (failures and cancels only; success uses the banner).
        var toastGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var toastClose = Btn("✕", () => { _toastTimer.Stop(); _toast.IsVisible = false; });
        toastClose.Background = Brushes.Transparent;
        toastClose.BorderThickness = new Thickness(0);
        Grid.SetColumn(_toastText, 0); Grid.SetColumn(toastClose, 1);
        toastGrid.Children.Add(_toastText); toastGrid.Children.Add(toastClose);
        _toast.Child = toastGrid;
        _toast.Margin = new Thickness(0, 0, 0, 8);

        // Results header (no search bar, ever).
        var resultsHeader = new DockPanel { Margin = new Thickness(2, 2, 2, 6) };
        var headerLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Center };
        headerLeft.Children.Add(new TextBlock
        {
            Text = "Results", FontSize = 16, FontWeight = FontWeight.SemiBold,
            Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center,
        });
        headerLeft.Children.Add(new TextBlock
        {
            Text = "· newest first", FontSize = 12, Foreground = Palette.Faint,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _favFilter.IsCheckedChanged += (_, _) => RebuildGrid();
        headerLeft.Children.Add(_favFilter);
        resultsHeader.Children.Add(headerLeft);

        var resultsScroll = new ScrollViewer
        {
            Content = _wrap,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        var resultsPanel = new Panel();
        resultsPanel.Children.Add(resultsScroll);
        _emptyResults.Margin = new Thickness(4, 10);
        _emptyResults.VerticalAlignment = VerticalAlignment.Top;
        resultsPanel.Children.Add(_emptyResults);

        var rightSide = new DockPanel();
        DockPanel.SetDock(_completeBanner, Dock.Top);
        rightSide.Children.Add(_completeBanner);
        DockPanel.SetDock(_toast, Dock.Top);
        rightSide.Children.Add(_toast);
        DockPanel.SetDock(resultsHeader, Dock.Top);
        rightSide.Children.Add(resultsHeader);
        rightSide.Children.Add(resultsPanel);

        // First-run banner: with no Qwen model installed, say so right on the
        // Make screen and jump straight to the downloads. (1.0-beta.1
        // real-Mac feedback: "I didnt realize that's where the gen download was.")
        _firstRunText.VerticalAlignment = VerticalAlignment.Center;
        var bannerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var bannerButton = Btn("Download the model to start generating", () => ShowView(1), primary: true);
        bannerButton.Padding = new Thickness(18, 9);
        bannerButton.FontSize = 14;
        Grid.SetColumn(_firstRunText, 0); Grid.SetColumn(bannerButton, 1);
        bannerGrid.Children.Add(_firstRunText);
        bannerGrid.Children.Add(bannerButton);
        _firstRunBanner.Background = Palette.AccentSoft;
        _firstRunBanner.BorderBrush = Palette.Accent;
        _firstRunBanner.BorderThickness = new Thickness(1);
        _firstRunBanner.CornerRadius = new CornerRadius(6);
        _firstRunBanner.Padding = new Thickness(14, 10);
        _firstRunBanner.Margin = new Thickness(0, 0, 0, 10);
        _firstRunBanner.Child = bannerGrid;

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(leftPanel, 0); Grid.SetColumn(rightSide, 1);
        rightSide.Margin = new Thickness(14, 0, 0, 0);
        columns.Children.Add(leftPanel);
        columns.Children.Add(rightSide);

        var make = new DockPanel { Margin = new Thickness(14, 12, 14, 10) };
        DockPanel.SetDock(_firstRunBanner, Dock.Top);
        make.Children.Add(_firstRunBanner);
        make.Children.Add(columns);
        return make;
    }

    // ---------- task state ----------
    private string TaskKey => TaskKeys[_taskIndex];

    /// The Model dropdown is the only model choice. Wallpaper's model is
    /// always Qwen v2; its Standard/Safe canvas is Mode, not a model.
    private string ModelChoice => TaskKey switch
    {
        "edit" => _editModelIdx == 1 ? "klein" : "qwen",
        "create" => _createModelIdx == 1 ? "klein" : "qwen",
        _ => "qwen",
    };
    private string Mode => TaskKey == "wallpaper"
        ? (_canvas.SelectedIndex == 1 ? "safe" : "standard") : "standard";

    private void SetTask(int i)
    {
        _taskIndex = i;
        RefreshTask();
        RefreshNav();
    }

    private void RefreshTask()
    {
        var task = TaskKey;
        _preset.IsVisible = task == "wallpaper";
        _createSize.IsVisible = task == "create";
        _resizeScale.IsVisible = task == "resize";
        _sizeSection.IsVisible = task != "edit";
        _sizeLabel.Text = task switch
        {
            "wallpaper" => "Output",
            "create" => "Size",
            "resize" => "Scale",
            _ => "",
        };
        _sizeLabel.IsVisible = task != "edit";
        _routeRow.IsVisible = task == "wallpaper";
        _canvasRow.IsVisible = task == "wallpaper";
        _modelRow.IsVisible = task != "resize";
        _attempts.IsEnabled = task != "resize";
        _promptSection.IsVisible = task != "resize";
        _prompt.IsEnabled = task != "resize";
        _promptLabel.Text = task switch
        {
            "wallpaper" => "Background prompt (blank, or the untouched prefill, sends the trigger alone)",
            "edit" => ModelChoice == "qwen" ? "What should change? (sent to Qwen verbatim)" : "What should change? (sent to Klein verbatim)",
            "create" => ModelChoice == "qwen" ? "Prompt (sent to Qwen verbatim)" : "Prompt (sent to Klein verbatim)",
            _ => "Prompt (not used by Upscale)",
        };
        if (task == "wallpaper" && string.IsNullOrWhiteSpace(_prompt.Text)) _prompt.Text = Prompts.BackgroundPrompt;
        if (task != "wallpaper" && _prompt.Text == Prompts.BackgroundPrompt) _prompt.Text = "";

        // Model dropdown contents per task; selection remembered per task
        // for the session (Edit and Create choose independently).
        _modelSyncing = true;
        if (task == "wallpaper")
        {
            _model.ItemsSource = new[] { "Qwen v2" };
            _model.SelectedIndex = 0;
        }
        else if (task is "edit" or "create")
        {
            _model.ItemsSource = new[] { "Qwen", "Klein (fast)" };
            _model.SelectedIndex = task == "edit" ? _editModelIdx : _createModelIdx;
        }
        _modelSyncing = false;

        _taskInfo.Text = task switch
        {
            "wallpaper" => "Qwen-Image 2.1 4-bit + ausboss outpaint LoRA · 25 steps · guidance 1.0 · whole photo on plain gray, never cropped, original composited back." +
                           (Engine.QwenInstalled ? "" : " Not downloaded yet — see Models (11.21 GB + LoRA)."),
            "edit" => ModelChoice == "qwen"
                ? "Qwen-Image 2.1 instruction edit · 25 steps · your instruction verbatim, no ausboss LoRA · whole frame regenerated, no mask painting." +
                  (Engine.QwenInstalled ? "" : " Qwen pack missing — see Models.")
                : "FLUX.2 Klein 4B instruction edit (fast) · 4 steps · whole frame regenerated, no mask painting." +
                  (Engine.KleinInstalled ? "" : " Klein is not downloaded yet — see Models (4.62 GB)."),
            "create" => ModelChoice == "qwen"
                ? "Qwen-Image 2.1 text-to-image · 25 steps · your prompt verbatim, no ausboss LoRA." +
                  (Engine.QwenInstalled ? "" : " Qwen pack missing — see Models.")
                : "FLUX.2 Klein 4B text-to-image (fast) · 4 steps." +
                  (Engine.KleinInstalled ? "" : " Klein is not downloaded yet — see Models (4.62 GB)."),
            _ => "Upscale here is plain high-quality Lanczos-3 resize — not AI. mlx-serve has no AI upscale endpoint, and PanGen does not fake one.",
        };

        if (task == "wallpaper")
        {
            var preset = Presets.All[Math.Clamp(_preset.SelectedIndex, 0, Presets.All.Count - 1)];
            var native = Presets.Canvas(preset, Mode);
            var final = Presets.FinalSize(preset, Mode, _exact7680.IsChecked == true);
            _exact7680.IsVisible = preset.Key == "ultrawide";
            _sizeInfo.Text = native == final
                ? $"Native {native} · final file {final} (final = native). Staging is automatic; minutes a pass is normal."
                : $"Native {native} a stage (about {(Mode == "safe" ? "0.6" : "1")} MP) · final file {final}, sized up with the real photo composited back. Staging is automatic; minutes a pass is normal.";
        }
        else
        {
            _exact7680.IsVisible = false;
            _sizeInfo.Text = task switch
            {
                "edit" => ModelChoice == "qwen"
                    ? "Edit size follows the photo at about 1 MP native; the sidecar records the exact sizes."
                    : "Edit size follows the photo, capped at 1536 a side and about 1 MP.",
                "create" => $"Native and final: {CreateSizes[Math.Clamp(_createSize.SelectedIndex, 0, CreateSizes.Length - 1)]}." +
                            (ModelChoice == "qwen" ? " Qwen, 25 steps." : " Klein caps at 1536 a side."),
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
        new QueueStore().Save(_queue);
        _queueText.Text = _queue.Count == 0
            ? "No photos queued."
            : $"{_queue.Count} queued: " + string.Join(", ", _queue.Take(3).Select(Path.GetFileName)) +
              (_queue.Count > 3 ? $" … +{_queue.Count - 3}" : "");
        ToolTip.SetTip(_queueText, _queue.Count == 0 ? null : string.Join("\n", _queue.Select(Path.GetFileName)));
    }

    // ---------- progress / toast ----------
    private void RefreshProgress()
    {
        var t = _jobs.Tracker;
        if (t is null) return;
        _bar.IsIndeterminate = t.Indeterminate;
        _bar.Value = t.Percent ?? 0;
        var eta = t.Eta is { } e ? (t.Terminal ? "" : $" · ETA about {FormatTime(e)}") : t.Terminal ? "" : " · ETA after a few real sampler steps";
        _progressDetail.Text =
            $"{t.Headline} · {(t.Percent is { } p ? $"{p:0.0}%" : "no real percent yet")} · pass {Math.Min(t.TotalPasses, t.CompletedPasses + (t.Terminal ? 0 : 1))} of {t.TotalPasses} · elapsed {FormatTime(t.Elapsed)}{eta}";
        _progressTilePercent.Text = t.Percent is { } pct ? $"{pct:0}%" : "…";
        _progressTilePhase.Text = t.Headline;
    }

    private static string FormatTime(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m {t.Seconds:00}s" : $"{t.Seconds}s";

    private void ShowToast(string text, bool good)
    {
        _toastText.Text = text;
        _toast.Background = good ? Palette.ToastGood : Palette.ToastBad;
        _toast.BorderBrush = good ? Palette.Good : Palette.Bad;
        _toast.BorderThickness = new Thickness(1);
        _toast.IsVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    /// The green Complete! banner above Results (success only), with the
    /// steak sizzle. Failures and cancels keep the toast + status text.
    private void ShowComplete(string text, ResultItem? first)
    {
        _completeText.Text = text;
        _completeItem = first;
        _completeBanner.IsVisible = true;
        _completeTimer.Stop();
        _completeTimer.Start();
        PlaySizzle();
    }

    private string? _sizzlePath;
    /// Avalonia has no audio player; on macOS the system afplay plays the
    /// embedded sizzle WAV (extracted once to app data). Anywhere else —
    /// or if afplay is missing — completion is silent, never an error.
    private void PlaySizzle()
    {
        try
        {
            if (!_updateSettings.SoundOn) return;
            if (!OperatingSystem.IsMacOS() || !File.Exists("/usr/bin/afplay")) return;
            if (_sizzlePath is null)
            {
                var dest = Path.Combine(AppPaths.DataDir, "pangen-complete-sizzle.wav");
                using var src = typeof(MainWindow).Assembly
                    .GetManifestResourceStream("pangen-complete-sizzle.wav");
                if (src is null) return;
                using var fs = File.Create(dest);
                src.CopyTo(fs);
                _sizzlePath = dest;
            }
            Process.Start(new ProcessStartInfo("/usr/bin/afplay", "\"" + _sizzlePath + "\"")
            { UseShellExecute = false });
        }
        catch (Exception ex) { Log.Write("Sizzle failed (silent): " + ex.Message); }
    }

    // ---------- running jobs ----------
    private async Task GenerateAsync()
    {
        var task = TaskKey;
        try
        {
            if (_running) { _status.Text = "A job is already running — wait for it or cancel it first."; return; }
            if (task != "resize" && _mac.Blocker is { } blocker) { _status.Text = blocker; _status.Foreground = Palette.Bad; return; }
            if (task == "wallpaper" && !Engine.QwenInstalled)
            {
                _status.Text = "Qwen and the outpaint LoRA are not downloaded yet. Open Models — 11.21 GB + 159 MB, behind the Qwen Research License checkbox.";
                ShowView(1); return;
            }
            if (task is "edit" or "create" && ModelChoice == "qwen" && !Engine.QwenInstalled)
            {
                _status.Text = "The Model you picked (Qwen) needs the Qwen pack, which is not downloaded. Open Models to download it, or pick Klein (fast) in Options. PanGen will not silently substitute Klein.";
                ShowView(1); return;
            }
            if (task is "edit" or "create" && ModelChoice == "klein" && !Engine.KleinInstalled)
            {
                _status.Text = "Klein is not downloaded yet. Open Models if you want it (4.62 GB)" +
                               (Engine.QwenInstalled ? " — or pick Qwen in Options." : ".");
                ShowView(1); return;
            }
            if (task != "create" && _queue.Count == 0) { _status.Text = "Drop a photo or a folder first."; return; }
            if (task == "edit" && string.IsNullOrWhiteSpace(_prompt.Text)) { _status.Text = "Edit needs an instruction in the prompt box, in the left panel."; return; }
            if (task == "create" && string.IsNullOrWhiteSpace(_prompt.Text)) { _status.Text = "Create needs a prompt, in the left panel."; return; }
            var seed = Seeds.Parse(_seed.Text);
            var folder = _output.ResolveForJob();
            var settings = new JobSettings(task,
                Presets.All[Math.Clamp(_preset.SelectedIndex, 0, Presets.All.Count - 1)].Key, Mode,
                _route.SelectedIndex == 1 ? Prompts.OriginalRoute : Prompts.TrainingRoute,
                _prompt.Text ?? "", seed, _attempts.SelectedIndex + 1, _exact7680.IsChecked == true,
                CreateSizes[Math.Clamp(_createSize.SelectedIndex, 0, CreateSizes.Length - 1)],
                _resizeScale.SelectedIndex + 2, ModelChoice);
            await RunJobAsync(_queue.ToList(), settings, folder);
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
            _status.Foreground = Palette.Bad;
            Log.Write("Generate validation error: " + ex);
        }
    }

    /// Tile "Upscale": a Lanczos resize job on that one file into the
    /// output folder, at the scale the picker chose. Honest label, same
    /// progress/results path.
    private async Task UpscaleItemAsync(ResultItem item, int scale = 2)
    {
        try
        {
            if (_running) { _status.Text = "A job is already running — wait for it or cancel it first."; return; }
            if (!File.Exists(item.Path)) { _status.Text = $"{item.FileName} is not there anymore."; return; }
            var folder = _output.ResolveForJob();
            var settings = new JobSettings("resize",
                Presets.All[Math.Clamp(_preset.SelectedIndex, 0, Presets.All.Count - 1)].Key, "standard",
                Prompts.TrainingRoute, "", Seeds.Parse(null), 1, false,
                CreateSizes[0], scale, "qwen");
            await RunJobAsync(new List<string> { item.Path }, settings, folder, $" (Lanczos {scale}x, not AI)");
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
            _status.Foreground = Palette.Bad;
        }
    }

    private async Task RunJobAsync(List<string> files, JobSettings settings, string folder, string toastSuffix = "")
    {
        _running = true;
        _lastSettings = settings;
        _lastFolder = folder;
        _cts = new CancellationTokenSource();
        _generate.IsEnabled = false; _cancel.IsEnabled = true;
        _status.Foreground = Palette.Text;
        foreach (var r in _results) { r.IsNew = false; r.NewBadge.IsVisible = false; }
        _progressTile = BuildProgressTile();
        _progressTilePercent.Text = "…";
        _progressTilePhase.Text = "Working…";
        RebuildGrid();
        try
        {
            var outcome = await Task.Run(() => _jobs.Run(files, settings, folder, _cts.Token));
            var tracker = _jobs.Tracker!;
            // Saved entries are file names in the output folder (engine contract).
            var newItems = new List<ResultItem>();
            foreach (var name in outcome.Saved)
            {
                var path = Path.Combine(folder, name);
                var existing = _results.FirstOrDefault(r => string.Equals(r.Path, path, StringComparison.Ordinal));
                if (existing is not null) { _results.Remove(existing); existing.Thumb?.Dispose(); }
                var item = new ResultItem
                {
                    Path = path, Route = settings.Task, Prompt = settings.Prompt,
                    Timestamp = DateTimeOffset.Now.ToString("o"), IsNew = true,
                    BeforePath = files.Count == 1 && settings.Task != "create" ? files[0] : "",
                };
                BuildTile(item);
                _results.Insert(0, item);
                newItems.Add(item);
            }
            if (outcome.Cancelled)
            {
                tracker.Cancel();
                _status.Text = $"Cancelled. {outcome.Saved.Count} finished file(s) are kept in {folder}." +
                               (outcome.Failures.Count > 0 ? " " + string.Join(" ", outcome.Failures) : "");
                ShowToast($"Cancelled — {outcome.Saved.Count} finished file(s) kept in {folder}", outcome.Saved.Count > 0);
            }
            else if (outcome.Saved.Count == 0 && outcome.Failures.Count > 0)
            {
                tracker.Fail(outcome.Failures[0]);
                _status.Text = "Failed. " + string.Join(" ", outcome.Failures);
                ShowToast("Failed — " + outcome.Failures[0], good: false);
            }
            else
            {
                tracker.Done();
                _status.Text = $"Finished: {outcome.Saved.Count} saved to {folder}" +
                               (outcome.Failures.Count > 0 ? $", {outcome.Failures.Count} failed or skipped: " + string.Join(" ", outcome.Failures) : ".");
                ShowComplete($"Complete! {outcome.Saved.Count} saved to {folder}{toastSuffix}", newItems.FirstOrDefault());
            }
            _status.Foreground = outcome.Failures.Count > 0 && outcome.Saved.Count == 0 ? Palette.Bad : Palette.Text;
            _lastFailedFiles = outcome.FailedFiles ?? new List<string>();
            _retryFailedBtn.IsEnabled = _lastFailedFiles.Count > 0;
            QueueThumbs(newItems);
            RefreshProgress();
            RefreshHistory();
        }
        catch (Exception ex)
        {
            _jobs.Tracker?.Fail(ex.Message);
            _status.Text = ex.Message;
            _status.Foreground = Palette.Bad;
            ShowToast("Failed — " + ex.Message, good: false);
            RefreshProgress();
            Log.Write("Job error: " + ex);
        }
        finally
        {
            _progressTile = null;
            _running = false;
            _jobs.Paused = false;
            _pauseBtn.Content = "Pause";
            _generate.IsEnabled = true; _cancel.IsEnabled = false;
            RebuildGrid();
            MaybeShowPendingUpdate();
        }
    }

    private Border BuildProgressTile()
    {
        var bar = new ProgressBar { IsIndeterminate = true, Width = 110, Height = 6, Foreground = Palette.Accent, Background = Palette.Surface2 };
        var stack = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
        stack.Children.Add(new TextBlock
        {
            Text = "Working…", FontWeight = FontWeight.SemiBold, Foreground = Palette.Text,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        stack.Children.Add(_progressTilePercent);
        bar.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(bar);
        stack.Children.Add(_progressTilePhase);
        return new Border
        {
            Width = 302, Height = 278, Margin = new Thickness(0, 0, 12, 12),
            Background = Palette.AccentSoft, BorderBrush = Palette.Accent, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Child = stack,
        };
    }

    // ---------- results grid ----------
    private void RestoreResults()
    {
        try
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var items = new List<ResultItem>();
            foreach (var e in new HistoryStore().Load()) // newest first
            {
                string Get(string k) => e.TryGetValue(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                var file = Get("file");
                var dir = Get("output_dir");
                if (file.Length == 0 || dir.Length == 0) continue;
                var path = Path.Combine(dir, file);
                if (!File.Exists(path) || !seen.Add(path)) continue;
                var item = new ResultItem
                {
                    Path = path, Route = Get("route"), Prompt = Get("prompt"), Timestamp = Get("timestamp"),
                    NativeRes = Get("native_generation_resolution"), FinalRes = Get("final_file_resolution"),
                };
                BuildTile(item);
                items.Add(item);
                if (items.Count >= 60) break;
            }
            _results.AddRange(items);
            RebuildGrid();
            QueueThumbs(items);
        }
        catch (Exception ex)
        {
            Log.Write("Restoring results failed: " + ex.Message);
            RebuildGrid();
        }
    }

    /// Thumbnails decode scaled (never the full 7680 file) on a background
    /// thread, one at a time, and land on the UI thread.
    private void QueueThumbs(List<ResultItem> items)
    {
        if (items.Count == 0) return;
        Task.Run(() =>
        {
            foreach (var item in items)
            {
                Bitmap? bmp = null;
                try
                {
                    using var fs = File.OpenRead(item.Path);
                    bmp = Bitmap.DecodeToWidth(fs, 300);
                }
                catch { bmp = null; }
                var captured = bmp;
                Dispatcher.UIThread.Post(() =>
                {
                    if (captured is not null && _results.Contains(item))
                    {
                        item.Thumb?.Dispose();
                        item.Thumb = captured;
                        item.ImageControl.Source = captured;
                    }
                    else captured?.Dispose();
                });
            }
        });
    }

    private static Button TileBtn(string text)
    {
        var b = new Button
        {
            Content = text, Padding = new Thickness(8, 4), FontSize = 11.5,
            CornerRadius = new CornerRadius(5),
        };
        AddHoverPaint(b);
        return b;
    }

    private void RefreshTileChrome(ResultItem item)
    {
        var selected = _selected == item;
        item.Root.BorderBrush = selected || item.Hover ? Palette.Accent : Palette.Line;
        item.Root.BorderThickness = new Thickness(selected ? 2 : 1);
        item.Root.Background = selected || item.Hover ? Palette.Surface2 : Palette.Surface;
        item.ImagePanel.Background = item.Hover ? Palette.PhotoHover : Palette.Field;
    }

    private void SelectItem(ResultItem item)
    {
        var old = _selected;
        _selected = item;
        if (old is not null && old != item) RefreshTileChrome(old);
        RefreshTileChrome(item);
    }

    private void BuildTile(ResultItem item)
    {
        item.ImageControl = new Image { Stretch = Stretch.UniformToFill };
        var placeholder = new TextBlock
        {
            Text = "…", FontSize = 22, Foreground = Palette.Faint,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        item.NewBadge = new Border
        {
            Background = Palette.Primary, CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1), IsVisible = item.IsNew,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6),
            Child = new TextBlock { Text = "NEW", FontSize = 9, FontWeight = FontWeight.Bold, Foreground = Palette.PrimaryText },
        };
        item.Star = new TextBlock
        {
            Text = "★", FontSize = 17, Foreground = Palette.Gold,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6, 2), IsVisible = _favorites.Contains(item.Path),
        };
        var imagePanel = new Panel { Height = 168, Background = Palette.Field };
        imagePanel.Children.Add(placeholder);
        imagePanel.Children.Add(item.ImageControl);
        imagePanel.Children.Add(item.NewBadge);
        imagePanel.Children.Add(item.Star);
        item.ImagePanel = imagePanel;
        // The picture is the View button: full-size view, no inspector.
        imagePanel.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(imagePanel).Properties.IsLeftButtonPressed)
            {
                SelectItem(item);
                OpenFullView(item);
            }
        };

        var name = new TextBlock
        {
            Text = item.FileName, FontSize = 11.5, Foreground = Palette.Text,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var sub = new TextBlock
        {
            Text = string.Join(" · ", new[] { RouteLabel(item.Route), item.FinalRes }.Where(s => s.Length > 0)),
            FontSize = 10.5, Foreground = Palette.Faint, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var titleStack = new StackPanel { Spacing = 1, Margin = new Thickness(8, 6, 8, 2) };
        titleStack.Children.Add(name);
        titleStack.Children.Add(sub);

        // F1b: five main buttons on the tile + a ··· menu with the rest.
        var row1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(8, 2) };
        var upscaleBtn = TileBtn("Upscale");
        upscaleBtn.Background = Palette.Surface2;
        upscaleBtn.Click += (_, _) => ShowScalePicker(item);
        row1.Children.Add(upscaleBtn);
        if (item.BeforePath.Length > 0 && File.Exists(item.BeforePath))
        {
            var beforeBtn = TileBtn("Before/after");
            beforeBtn.Click += (_, _) => ShowBeforeAfter(item);
            row1.Children.Add(beforeBtn);
        }
        var folderBtn = TileBtn("Open folder");
        folderBtn.Click += (_, _) =>
        {
            var dir = Path.GetDirectoryName(item.Path);
            if (dir is not null && Directory.Exists(dir)) OpenPath(dir);
        };
        row1.Children.Add(folderBtn);

        var row2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(8, 0, 8, 7) };
        var saveBtn = TileBtn("Save a copy");
        saveBtn.Click += async (_, _) => await SaveCopyAsync(item);
        row2.Children.Add(saveBtn);
        var nextBtn = TileBtn("Use as next input");
        nextBtn.Click += (_, _) => UseAsNextInput(item);
        row2.Children.Add(nextBtn);
        var dotsBtn = TileBtn("···");
        dotsBtn.Flyout = BuildTileFlyout(item);
        row2.Children.Add(dotsBtn);

        var grid = new Grid { RowDefinitions = new RowDefinitions("168,Auto,Auto,Auto") };
        Grid.SetRow(imagePanel, 0); Grid.SetRow(titleStack, 1);
        Grid.SetRow(row1, 2); Grid.SetRow(row2, 3);
        grid.Children.Add(imagePanel);
        grid.Children.Add(titleStack);
        grid.Children.Add(row1);
        grid.Children.Add(row2);

        item.Root = new Border
        {
            Width = 302, Height = 278, Margin = new Thickness(0, 0, 12, 12),
            Background = Palette.Surface, BorderBrush = Palette.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = grid,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(item.Root, item.FileName);
        // H1: the WHOLE tile lights on hover — picture, letterbox, title
        // and buttons all count; colour/border only, nothing moves.
        item.Root.PointerEntered += (_, _) => { item.Hover = true; RefreshTileChrome(item); };
        item.Root.PointerExited += (_, _) => { item.Hover = false; RefreshTileChrome(item); };
        item.Root.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(item.Root).Properties.IsLeftButtonPressed) SelectItem(item);
        };
    }

    /// The custom ··· menu: everything that is not a main tile button.
    private MenuFlyout BuildTileFlyout(ResultItem item)
    {
        var flyout = new MenuFlyout();
        var sizeItem = new MenuItem { Header = "Make another size…" };
        sizeItem.Click += (_, _) => ShowSizePicker(item);
        var editItem = new MenuItem { Header = "Edit this" };
        editItem.Click += (_, _) =>
        {
            UseAsNextInput(item, quiet: true);
            SetTask(1);
            ShowView(0);
            _status.Text = $"{item.FileName} is loaded for Edit. Type the instruction and press Generate.";
        };
        var favItem = new MenuItem { Header = "Favorite" };
        favItem.Click += (_, _) => ToggleFavorite(item);
        var wallpaperItem = new MenuItem { Header = "Set as wallpaper" };
        wallpaperItem.Click += (_, _) => SetAsWallpaper(item);
        var copyItem = new MenuItem { Header = "Copy image" };
        copyItem.Click += (_, _) => CopyImage(item);
        var detailsItem = new MenuItem { Header = "Details" };
        detailsItem.Click += (_, _) => OpenFullView(item);
        var deleteItem = new MenuItem { Header = "Delete", Foreground = Palette.Bad };
        deleteItem.Click += (_, _) => DeleteItem(item);
        flyout.Items.Add(sizeItem);
        flyout.Items.Add(editItem);
        flyout.Items.Add(favItem);
        flyout.Items.Add(wallpaperItem);
        flyout.Items.Add(copyItem);
        flyout.Items.Add(detailsItem);
        flyout.Items.Add(new Separator());
        flyout.Items.Add(deleteItem);
        flyout.Opening += (_, _) =>
            favItem.Header = _favorites.Contains(item.Path) ? "Unfavorite" : "Favorite";
        return flyout;
    }

    private void UseAsNextInput(ResultItem item, bool quiet = false)
    {
        if (!File.Exists(item.Path)) { _status.Text = $"{item.FileName} is not there anymore."; return; }
        _queue.Clear();
        _queue.Add(item.Path);
        RefreshQueue();
        ShowView(0);
        if (!quiet) _status.Text = $"{item.FileName} is your next input. Pick a task and press Generate.";
    }

    private async Task SaveCopyAsync(ResultItem item)
    {
        try
        {
            if (!File.Exists(item.Path)) { _status.Text = $"{item.FileName} is not there anymore."; return; }
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save a copy",
                SuggestedFileName = item.FileName,
                FileTypeChoices = new[] { new FilePickerFileType("PNG image") { Patterns = new[] { "*.png" } } },
            });
            var dest = file?.TryGetLocalPath();
            if (dest is null) return;
            File.Copy(item.Path, dest, overwrite: true);
            _status.Text = $"Saved a copy to {dest}.";
        }
        catch (Exception ex)
        {
            _status.Text = $"Save a copy failed: {ex.Message}";
            _status.Foreground = Palette.Bad;
        }
    }

    private void SetAsWallpaper(ResultItem item)
    {
        if (!OperatingSystem.IsMacOS())
        {
            _status.Text = "Set as wallpaper works on macOS (this is a development/QA run).";
            return;
        }
        try
        {
            var script = $"tell application \"System Events\" to set picture of every desktop to \"{item.Path.Replace("\"", "\\\"")}\"";
            var psi = new ProcessStartInfo("/usr/bin/osascript", $"-e \"{script.Replace("\"", "\\\"")}\"") { UseShellExecute = false };
            Process.Start(psi);
            _status.Text = $"Asked macOS to set {item.FileName} as the wallpaper.";
        }
        catch (Exception ex)
        {
            _status.Text = $"Set as wallpaper failed: {ex.Message}";
            _status.Foreground = Palette.Bad;
        }
    }

    private void CopyImage(ResultItem item)
    {
        if (!OperatingSystem.IsMacOS())
        {
            _status.Text = "Copy image works on macOS (this is a development/QA run).";
            return;
        }
        try
        {
            // Results are always PNG; read the file onto the clipboard as
            // image data, the way Finder would.
            var script = $"set the clipboard to (read (POSIX file \"{item.Path}\") as «class PNGf»)";
            var psi = new ProcessStartInfo("/usr/bin/osascript", $"-e \"{script.Replace("\"", "\\\"")}\"") { UseShellExecute = false };
            Process.Start(psi);
            _status.Text = $"Copied {item.FileName} as an image.";
        }
        catch (Exception ex)
        {
            _status.Text = $"Copy image failed: {ex.Message}";
            _status.Foreground = Palette.Bad;
        }
    }

    private Window Dialog(string title, double width, double height)
    {
        var w = new Window
        {
            Title = title, Width = width, Height = height,
            Background = Palette.Bg, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        return w;
    }

    private void ShowScalePicker(ResultItem item)
    {
        var dlg = Dialog($"Upscale {item.FileName} (Lanczos, not AI)", 420, 210);
        var stack = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        stack.Children.Add(Wrap("Plain high-quality Lanczos resize — mlx-serve has no AI upscale, and PanGen does not fake one.", Palette.Muted, 12.5));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var scale in new[] { 2, 3, 4 })
        {
            var s = scale;
            var b = Btn($"{s}x", async () => { dlg.Close(); await UpscaleItemAsync(item, s); }, primary: s == 2);
            row.Children.Add(b);
        }
        row.Children.Add(Btn("Cancel", () => dlg.Close()));
        stack.Children.Add(row);
        dlg.Content = stack;
        dlg.ShowDialog(this);
    }

    private void ShowSizePicker(ResultItem item)
    {
        var dlg = Dialog($"Make another size — {item.FileName}", 460, 420);
        var stack = new StackPanel { Spacing = 8, Margin = new Thickness(18) };
        stack.Children.Add(Wrap("Loads this picture as the Wallpaper input at the size you pick, ready to Generate. The picture itself is never cropped.", Palette.Muted, 12.5));
        for (var i = 0; i < Presets.All.Count; i++)
        {
            var idx = i;
            var b = Btn(Presets.All[i].Label, () =>
            {
                dlg.Close();
                UseAsNextInput(item, quiet: true);
                SetTask(0);
                _preset.SelectedIndex = idx;
                RefreshTask();
                ShowView(0);
                _status.Text = $"Loaded {item.FileName} for Wallpaper at {Presets.All[idx].Label}. Press Generate.";
            });
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            stack.Children.Add(b);
        }
        stack.Children.Add(Btn("Cancel", () => dlg.Close()));
        dlg.Content = new ScrollViewer { Content = stack };
        dlg.ShowDialog(this);
    }

    private void ShowBeforeAfter(ResultItem item)
    {
        var dlg = Dialog($"Before / after — {item.FileName}", 1060, 640);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(14) };
        Control Side(string path, string label)
        {
            var panel = new StackPanel { Spacing = 6, Margin = new Thickness(6) };
            panel.Children.Add(new TextBlock
            {
                Text = label, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            Bitmap? bmp = null;
            try { using var fs = File.OpenRead(path); bmp = Bitmap.DecodeToWidth(fs, 500); } catch { }
            panel.Children.Add(new Image
            {
                Source = bmp, Stretch = Stretch.Uniform, MaxHeight = 520,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            panel.Children.Add(new TextBlock
            {
                Text = Path.GetFileName(path), FontSize = 11, Foreground = Palette.Faint,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            return panel;
        }
        var before = Side(item.BeforePath, "Before");
        var after = Side(item.Path, "After");
        Grid.SetColumn(before, 0); Grid.SetColumn(after, 1);
        grid.Children.Add(before); grid.Children.Add(after);
        var closeRow = new StackPanel { Margin = new Thickness(14, 0, 14, 12) };
        closeRow.Children.Add(Btn("Close", () => dlg.Close()));
        var dock = new DockPanel();
        DockPanel.SetDock(closeRow, Dock.Bottom);
        dock.Children.Add(closeRow);
        dock.Children.Add(grid);
        dlg.Content = dock;
        dlg.ShowDialog(this);
    }

    /// Full-size view: the picture big, its details underneath, Close
    /// only — no duplicated action buttons (the tile has them all).
    private void OpenFullView(ResultItem item)
    {
        SelectItem(item);
        if (_fullView is not null && _fullViewItem == item)
        {
            _fullView.Close();
            return;
        }
        _fullView?.Close();
        var dlg = Dialog(item.FileName, 1020, 780);
        _fullView = dlg;
        _fullViewItem = item;
        dlg.Closed += (_, _) =>
        {
            if (_fullView == dlg) { _fullView = null; _fullViewItem = null; }
        };
        var dims = Codec.TryDimensions(item.Path);
        var dimText = dims is { } d ? d.ToString() : item.FinalRes;
        var when = item.Timestamp.Length >= 16 ? item.Timestamp[..16].Replace('T', ' ') : item.Timestamp;
        var details = string.Join("\n", new[]
        {
            dimText.Length > 0 ? $"Dimensions: {dimText}" : "",
            item.NativeRes.Length > 0 && item.NativeRes != dimText ? $"Native generation: {item.NativeRes}" : "",
            RouteLabel(item.Route).Length > 0 ? $"Task: {RouteLabel(item.Route)}" : "",
            when.Length > 0 ? when : "",
            item.Path,
            string.IsNullOrWhiteSpace(item.Prompt) ? "" : "Prompt: " + item.Prompt,
        }.Where(s => s.Length > 0));
        Bitmap? bmp = null;
        try { using var fs = File.OpenRead(item.Path); bmp = Bitmap.DecodeToWidth(fs, 1400); } catch { }
        var image = new Image
        {
            Source = bmp ?? item.Thumb, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var bottom = new StackPanel { Spacing = 8, Margin = new Thickness(14, 10) };
        bottom.Children.Add(Wrap(details, Palette.Muted, 12));
        bottom.Children.Add(Btn("Close", () => dlg.Close()));
        var dock = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(image);
        dlg.Content = dock;
        dlg.Show(this);
    }

    private static string RouteLabel(string route) => route switch
    {
        "wallpaper" => "Wallpaper",
        "edit" => "Edit",
        "create" => "Create",
        "resize" => "Upscale (Lanczos)",
        "" => "",
        _ => route,
    };

    private void RebuildGrid()
    {
        _wrap.Children.Clear();
        if (_progressTile is not null) _wrap.Children.Add(_progressTile);
        var shown = 0;
        foreach (var item in _results)
        {
            if (_favFilter.IsChecked == true && !_favorites.Contains(item.Path)) continue;
            _wrap.Children.Add(item.Root);
            shown++;
        }
        _emptyResults.IsVisible = shown == 0 && _progressTile is null;
        _emptyResults.Text = _favFilter.IsChecked == true && _results.Count > 0
            ? "No favorites yet. Click a result and hit Favorite, or right-click it."
            : "No results yet. Finished images land here, newest first — and the latest ones come back on relaunch.";
    }

    private void DeleteItem(ResultItem item)
    {
        try
        {
            if (File.Exists(item.Path)) File.Delete(item.Path);
            var sidecar = item.Path + ".json";
            if (File.Exists(sidecar)) File.Delete(sidecar);
            if (_favorites.Remove(item.Path)) SaveFavorites();
            _results.Remove(item);
            item.Thumb?.Dispose();
            if (_selected == item) _selected = null;
            if (_fullViewItem == item) _fullView?.Close();
            RebuildGrid();
            RefreshSettings();
            _status.Text = $"Deleted {item.FileName} and its sidecar.";
            _status.Foreground = Palette.Text;
        }
        catch (Exception ex)
        {
            _status.Text = $"Could not delete {item.FileName}: {ex.Message}";
            _status.Foreground = Palette.Bad;
        }
    }

    // ---------- favorites (AppData favorites.json, full paths) ----------
    private static string FavoritesPath => Path.Combine(AppPaths.DataDir, "favorites.json");

    private void LoadFavorites()
    {
        try
        {
            if (!File.Exists(FavoritesPath)) return;
            var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(FavoritesPath)) ?? new();
            foreach (var p in list) if (!string.IsNullOrWhiteSpace(p)) _favorites.Add(p);
        }
        catch (Exception ex) { Log.Write("Favorites could not be read: " + ex.Message); }
    }

    private void SaveFavorites()
    {
        try
        {
            AppPaths.Ensure();
            AtomicFile.WriteJson(FavoritesPath, _favorites.OrderBy(p => p).ToList());
        }
        catch (Exception ex) { Log.Write("Favorites could not be saved: " + ex.Message); }
    }

    private void ToggleFavorite(ResultItem item)
    {
        if (!_favorites.Remove(item.Path)) _favorites.Add(item.Path);
        SaveFavorites();
        item.Star.IsVisible = _favorites.Contains(item.Path);
        if (_favFilter.IsChecked == true) RebuildGrid();
        RefreshSettings();
    }

    // ---------- keyboard: paste + spacebar inspector ----------
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        var focused = FocusManager?.GetFocusedElement() as Control;
        var typing = focused is TextBox;
        if (e.Key == Key.V && (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)))
        {
            if (!typing) e.Handled = true;
            _ = TryPasteAsync(typing);
            return;
        }
        if (e.Key == Key.Space && _viewIndex == 0 && _selected is not null &&
            focused is not (TextBox or Button or ComboBox or CheckBox))
        {
            OpenFullView(_selected);
            e.Handled = true;
        }
    }

    private async Task TryPasteAsync(bool typingInTextBox)
    {
        try
        {
            if (Clipboard is null) return;
            var formats = await Clipboard.GetFormatsAsync() ?? Array.Empty<string>();
            // While typing, a clipboard that carries text pastes as text
            // (the default we did not block); only image/file pastes queue.
            if (typingInTextBox && formats.Contains(DataFormats.Text)) return;

            if (formats.Contains(DataFormats.Files))
            {
                try
                {
                    if (await Clipboard.GetDataAsync(DataFormats.Files) is IEnumerable<IStorageItem> files)
                    {
                        var paths = files.Select(f => f.TryGetLocalPath())
                            .Where(p => p is not null).Cast<string>().ToList();
                        var before = _queue.Count;
                        if (paths.Count > 0) AddPaths(paths);
                        if (_queue.Count > before)
                        {
                            ShowView(0);
                            _status.Text = "Pasted file(s) added to the queue.";
                            return;
                        }
                        if (paths.Count > 0)
                        {
                            _status.Text = "The pasted file(s) are not images PanGen can queue.";
                            return;
                        }
                    }
                }
                catch (Exception ex) { Log.Write("Paste files failed: " + ex.Message); }
            }

            // Image data in whatever format the source app offered. Each
            // format is tried on its own: one app's odd format must not
            // poison the paste. Bytes are sniffed for their real type so
            // a JPEG paste is not saved as a lying .png.
            foreach (var format in formats)
            {
                var f = format.ToLowerInvariant();
                if (!f.Contains("png") && !f.Contains("jpeg") && !f.Contains("jpg") &&
                    !f.Contains("image") && !f.Contains("bitmap") && !f.Contains("tiff") &&
                    !f.Contains("webp") && !f.Contains("gif") && !f.Contains("bmp")) continue;
                object? data;
                try { data = await Clipboard.GetDataAsync(format); }
                catch (Exception ex)
                {
                    Log.Write($"Paste format {format} failed: {ex.Message}");
                    continue;
                }
                var dir = Path.Combine(Path.GetTempPath(), "PanGen");
                Directory.CreateDirectory(dir);
                var stem = Path.Combine(dir,
                    $"paste-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..40]);
                string? path = null;
                switch (data)
                {
                    case Bitmap bmp:
                        path = stem + ".png";
                        bmp.Save(path);
                        break;
                    case byte[] bytes when bytes.Length > 0:
                        path = stem + SniffImageExtension(bytes);
                        await File.WriteAllBytesAsync(path, bytes);
                        break;
                    case Stream stream:
                    {
                        using var ms = new MemoryStream();
                        await stream.CopyToAsync(ms);
                        var bytes = ms.ToArray();
                        if (bytes.Length == 0) continue;
                        path = stem + SniffImageExtension(bytes);
                        await File.WriteAllBytesAsync(path, bytes);
                        break;
                    }
                    default:
                        continue;
                }
                if (Codec.TryDimensions(path) is null)
                {
                    try { File.Delete(path); } catch { /* best effort */ }
                    _status.Text = "The pasted image could not be read as an image PanGen supports. " +
                                   "Try copying it again, or drop the file instead.";
                    continue;
                }
                AddPaths(new[] { path });
                ShowView(0);
                _status.Text = "Pasted image added to the queue.";
                return;
            }
            if (!typingInTextBox)
                _status.Text = "Nothing to paste: the clipboard has no image or image file right now.";
        }
        catch (Exception ex)
        {
            Log.Write("Paste failed: " + ex.Message);
            if (!typingInTextBox)
                _status.Text = "Paste failed: " + ex.Message;
        }
    }

    private static string SniffImageExtension(byte[] b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50) return ".png";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8) return ".jpg";
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[8] == 'W') return ".webp";
        if (b.Length >= 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F') return ".gif";
        if (b.Length >= 2 && b[0] == 'B' && b[1] == 'M') return ".bmp";
        if (b.Length >= 4 && ((b[0] == 'I' && b[1] == 'I') || (b[0] == 'M' && b[1] == 'M')))
            return ".tiff";
        return ".png";
    }

    // ---------- Models view (downloads / setup) ----------
    private Control BuildModelsView()
    {
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(14, 12), MaxWidth = 880, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(new TextBlock { Text = "Models", FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text });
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
            "Qwen powers Wallpaper and Qwen Edit/Create. " +
            $"Klein 4B: {Catalog.Human(Catalog.Klein.TotalBytes)}, Apache-2.0, optional (the fast Edit/Create model). " +
            "Pinned revisions, checksum-verified, and downloaded in 64 MiB segments over up to 12 connections (one stream is throttled hard by the CDN). Partials resume — including a partial started by an older single-stream beta, whose bytes are kept as the prefix and never fetched again.", Palette.Muted));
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
            if (Clipboard is not null) await Clipboard.SetTextAsync(Diagnostics());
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

    /// Banner on Make + Models dot whenever the Qwen pack is missing.
    private void RefreshFirstRun()
    {
        var qwenMissing = !Engine.QwenInstalled;
        _firstRunBanner.IsVisible = qwenMissing;
        if (qwenMissing)
            _firstRunText.Text = !Engine.EngineInstalled
                ? "First run: PanGen needs its engine and the Qwen model before it can generate — about 11.5 GB, one time, behind the Qwen Research License checkbox. Nothing is bundled and nothing is uploaded. (Upscale works right now; it needs no model.)"
                : "The Qwen model is not downloaded yet — Wallpaper and Qwen Edit/Create need it (11.21 GB + LoRA, one time, behind the Qwen Research License checkbox).";
        RefreshNav();
    }

    private void RefreshSetup()
    {
        RefreshFirstRun();
        _setupStatus.Text =
            $"Engine: {(Engine.EngineInstalled ? "installed" : "not downloaded")} · " +
            $"Qwen + LoRA: {(Engine.QwenInstalled ? "installed" : "not downloaded")} · " +
            $"Klein: {(Engine.KleinInstalled ? "installed" : "not downloaded (optional)")}.";
    }

    private async Task DownloadAsync(string what)
    {
        if (_downloading)
        {
            _setupStatus.Text = "A download is already running. Cancel it first if you want a different one.";
            return;
        }
        _downloading = true;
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
                        (p.Eta is { } eta && eta > TimeSpan.Zero ? $" · ETA about {FormatTime(eta)}" : "") +
                        (p.Connections > 1 ? $" · {p.Connections} connections" : "") +
                        " · real bytes on disk; cancel keeps the partial and pressing download again resumes it.";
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
            _setupStatus.Text = "Download cancelled. The partial files were kept; pressing download again resumes them in segments, keeping every byte already here.";
        }
        catch (Exception ex)
        {
            _setupStatus.Text = "Download failed: " + ex.Message;
            _setupStatus.Foreground = Palette.Bad;
            Log.Write("Download error: " + ex);
        }
        finally
        {
            _downloading = false;
            MaybeShowPendingUpdate();
        }
    }

    // ---------- Settings view ----------
    private Control BuildSettingsView()
    {
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(14, 12), MaxWidth = 880, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(new TextBlock { Text = "Settings", FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text });

        var output = new StackPanel { Spacing = 8 };
        output.Children.Add(new TextBlock { Text = "Output folder", FontWeight = FontWeight.SemiBold, Foreground = Palette.Text });
        output.Children.Add(Wrap("Where new images go. Changing it never moves or deletes old images; History and the results grid remember which folder each result is really in.", Palette.Muted));
        output.Children.Add(_outputText);
        var outputButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        outputButtons.Children.Add(Btn("Change", async () => await ChangeOutputFolderAsync()));
        outputButtons.Children.Add(Btn("Open", () =>
        {
            if (Directory.Exists(_output.Current)) OpenPath(_output.Current);
            else _status.Text = $"The output folder {_output.Current} is not there right now.";
        }));
        outputButtons.Children.Add(Btn("Reset to default", () => { _output.Reset(); RefreshOutputStrip(); _status.Text = $"New images go to {_output.Current}."; }));
        output.Children.Add(outputButtons);
        panel.Children.Add(Card(output));

        var machine = new StackPanel { Spacing = 6 };
        machine.Children.Add(new TextBlock { Text = "This machine", FontWeight = FontWeight.SemiBold, Foreground = Palette.Text });
        machine.Children.Add(Wrap(_mac.Summary, Palette.Muted));
        machine.Children.Add(Wrap(_mac.Blocker ?? "Apple Silicon and macOS 26.2+ check passed. This build itself is untested on real Mac hardware.",
            _mac.Blocker is null ? Palette.Good : Palette.Bad));
        panel.Children.Add(Card(machine));

        var favorites = new StackPanel { Spacing = 8 };
        favorites.Children.Add(new TextBlock { Text = "Favorites", FontWeight = FontWeight.SemiBold, Foreground = Palette.Text });
        favorites.Children.Add(_favCount);
        favorites.Children.Add(Btn("Clear all favorites", () =>
        {
            _favorites.Clear();
            SaveFavorites();
            foreach (var r in _results) r.Star.IsVisible = false;
            RebuildGrid();
            RefreshSettings();
        }));
        panel.Children.Add(Card(favorites));

        var diag = new StackPanel { Spacing = 8 };
        diag.Children.Add(new TextBlock { Text = "Logs & diagnostics", FontWeight = FontWeight.SemiBold, Foreground = Palette.Text });
        diag.Children.Add(Wrap($"App log and engine log live in {AppPaths.LogDir}.", Palette.Muted));
        var diagButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        diagButtons.Children.Add(Btn("Open logs folder", () => { Directory.CreateDirectory(AppPaths.LogDir); OpenPath(AppPaths.LogDir); }));
        diagButtons.Children.Add(Btn("Copy diagnostics", async () =>
        {
            if (Clipboard is not null) await Clipboard.SetTextAsync(Diagnostics());
            _status.Text = "Diagnostics copied.";
        }));
        diag.Children.Add(diagButtons);
        panel.Children.Add(Card(diag));

        var updates = new StackPanel { Spacing = 8 };
        updates.Children.Add(new TextBlock { Text = "Updates", FontWeight = FontWeight.SemiBold, Foreground = Palette.Text });
        updates.Children.Add(Wrap(
            "PanGen checks GitHub for newer Mac betas only (mac-v* pre-releases) — never the Windows release. " +
            "No account, no token, no telemetry. An update ZIP is verified by exact size and SHA-256 against GitHub " +
            "before anything is replaced, PanGen.app is swapped in place, and your models, output, History and " +
            "settings in Application Support are not touched. Builds stay ad-hoc signed and not notarized; the " +
            "quarantine flag is removed from PanGen's own digest-verified update bundle only, so Gatekeeper does " +
            "not block the update PanGen just verified.", Palette.Muted));
        _checkStartup.IsChecked = _updateSettings.CheckOnStartup;
        _checkStartup.IsCheckedChanged += (_, _) =>
        {
            _updateSettings.CheckOnStartup = _checkStartup.IsChecked == true;
            _updateSettings.Save();
        };
        updates.Children.Add(_checkStartup);
        var updateButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        updateButtons.Children.Add(Btn("Check for updates now", async () => await CheckForUpdatesAsync(manual: true)));
        updateButtons.Children.Add(Btn("Open releases page", () =>
            OpenPath("https://github.com/panhead2016/PanGen/releases")));
        updates.Children.Add(updateButtons);
        updates.Children.Add(_updateStatus);
        panel.Children.Add(Card(updates));

        var sound = new StackPanel { Spacing = 8 };
        sound.Children.Add(new TextBlock { Text = "Completion sound", FontWeight = FontWeight.SemiBold, Foreground = Palette.Text });
        sound.Children.Add(Wrap("When a job finishes, the Complete! banner lands over Results and PanGen plays the steak sizzle — the signature pan sound. Turn it off here if you would rather finish quietly. Playback uses macOS's built-in afplay; there is no sound anywhere else.", Palette.Muted));
        _soundCheck.IsChecked = _updateSettings.SoundOn;
        _soundCheck.IsCheckedChanged += (_, _) =>
        {
            _updateSettings.SoundOn = _soundCheck.IsChecked == true;
            _updateSettings.Save();
        };
        sound.Children.Add(_soundCheck);
        panel.Children.Add(Card(sound));

        var about = new StackPanel { Spacing = 8 };
        about.Children.Add(Wrap($"PanGen {PanGenVersion.Version} · {PanGenVersion.Untested}. No account, no telemetry.", Palette.Muted));
        about.Children.Add(Btn("About PanGen", () => ShowView(4)));
        panel.Children.Add(Card(about));

        return new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    private void RefreshSettings()
    {
        RefreshOutputStrip();
        _checkStartup.IsChecked = _updateSettings.CheckOnStartup;
        _soundCheck.IsChecked = _updateSettings.SoundOn;
        if (string.IsNullOrEmpty(_updateStatus.Text))
            _updateStatus.Text = $"You are on {PanGenVersion.Version}." +
                (_updateSettings.SkippedVersion is { } skipped
                    ? $" Version {skipped} is skipped; a newer Mac beta will still be offered, and Check now ignores the skip."
                    : "");
        _favCount.Text = _favorites.Count == 0
            ? "No favorites yet. Star a result from its tile's \u00b7\u00b7\u00b7 menu; favorites are kept in favorites.json in PanGen's app-data folder."
            : $"{_favorites.Count} favorite(s), kept in favorites.json in PanGen's app-data folder. The Favorites checkbox over the results grid filters to just these.";
    }

    // ---------- History / text views ----------
    private Control BuildHistoryView()
    {
        var panel = new DockPanel { Margin = new Thickness(14, 12) };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        top.Children.Add(new TextBlock
        {
            Text = "History", FontSize = 20, FontWeight = FontWeight.SemiBold,
            Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center,
        });
        top.Children.Add(Btn("Refresh", RefreshHistory));
        top.Children.Add(Btn("Rerun selected", RerunSelectedHistory));
        top.Children.Add(Btn("Delete entry", () => DeleteSelectedHistory(deleteFile: false)));
        top.Children.Add(Btn("Delete file + entry", () => DeleteSelectedHistory(deleteFile: true)));
        top.Children.Add(Btn("Open output folder", () => OpenPath(_output.Current)));
        var header = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(top);
        header.Children.Add(Wrap(
            "Newest first. Select an entry to rerun its settings or delete it. " +
            "The latest finished images also restore into the results grid on launch. " +
            "The original photo is never copied — only its name.", Palette.Muted, 12));
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        _historyList.Background = Palette.Panel;
        panel.Children.Add(_historyList);
        return panel;
    }

    private void RefreshHistory()
    {
        try
        {
            var entries = new HistoryStore().Load();
            _historyEntries = entries;
            _historyList.ItemsSource = entries.Count == 0
                ? new[] { "Nothing yet. Finished images land here with the folder they are really in." }
                : entries.Select(e =>
                {
                    string Get(string k) => e.TryGetValue(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                    var exists = File.Exists(Path.Combine(Get("output_dir"), Get("file")));
                    return $"{Get("timestamp")[..Math.Min(16, Get("timestamp").Length)].Replace('T', ' ')} · {Get("file")} · {Get("route")} · " +
                           $"native {Get("native_generation_resolution")} → {Get("final_file_resolution")} · {Get("output_dir")}{(exists ? "" : " · (file not there now)")}";
                }).ToArray();
        }
        catch (Exception ex) { _historyList.ItemsSource = new[] { "History could not be read: " + ex.Message }; }
    }

    // ---------- About view (with manual update check) ----------
    private Control BuildAboutView()
    {
        var panel = new DockPanel();
        var top = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Margin = new Thickness(18, 12, 18, 0),
        };
        top.Children.Add(Btn("Check for updates", async () => await CheckForUpdatesAsync(manual: true)));
        top.Children.Add(Wrap("Mac betas only — Windows releases are never offered here.",
            Palette.Muted, 12));
        DockPanel.SetDock(top, Dock.Top);
        panel.Children.Add(top);
        panel.Children.Add(TextView(Copy.About));
        return panel;
    }

    // ---------- updater ----------
    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (Busy)
        {
            if (manual)
            {
                _updateStatus.Text = "PanGen is busy (generating, downloading or updating). " +
                                     "Updates are never offered mid-job — check again when it finishes.";
                _status.Text = _updateStatus.Text;
            }
            return;
        }
        if (manual) _updateStatus.Text = "Checking GitHub for a newer Mac beta…";
        // A manual check ignores a skipped version: the user asked.
        var update = await Updater.CheckAsync(PanGenVersion.Version,
            manual ? null : _updateSettings.SkippedVersion);
        if (update is null)
        {
            if (manual)
                _updateStatus.Text = $"You are on the latest Mac beta ({PanGenVersion.Version}), " +
                                     "or GitHub could not be reached just now. Windows releases are never offered here.";
            return;
        }
        _pendingUpdate = update;
        _updateStatus.Text = $"PanGen {update.Version} for Mac is available ({Catalog.Human(update.AssetSize)}).";
        MaybeShowPendingUpdate();
    }

    /// Show the update popup only when nothing is running. A check that
    /// lands mid-job waits quietly until the job/download finishes.
    private void MaybeShowPendingUpdate()
    {
        if (_pendingUpdate is null || _updateDialogOpen || Busy) return;
        var update = _pendingUpdate;
        _updateDialogOpen = true;
        var status = Wrap(
            $"PanGen {update.Version} for Mac is available ({Catalog.Human(update.AssetSize)}). " +
            $"You are on {PanGenVersion.Version}.\n\n" +
            "Update now downloads the exact ZIP from GitHub, verifies its size and SHA-256, " +
            "replaces PanGen.app in place and relaunches. Your models, output, History and " +
            "settings are not touched. The build is still ad-hoc signed and not notarized; " +
            "the quarantine flag is removed from this digest-verified bundle only.", Palette.Text);
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, IsVisible = false,
            Foreground = Palette.Accent, Background = Palette.Surface2 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var dialog = new Window
        {
            Title = "PanGen update available",
            Width = 520, Height = 320, CanResize = false,
            Background = Palette.Bg,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var updateNow = Btn("Update now", async () =>
            await UpdateNowAsync(update, dialog, status, bar, buttons), primary: true);
        var later = Btn("Later", () =>
        {
            _pendingUpdate = null; // not again this session; next launch re-checks
            dialog.Close();
        });
        var skip = Btn("Skip this version", () =>
        {
            _updateSettings.SkippedVersion = update.Version;
            _updateSettings.Save();
            _pendingUpdate = null;
            _updateStatus.Text = $"Version {update.Version} skipped. A newer Mac beta will still be offered.";
            dialog.Close();
        });
        buttons.Children.Add(updateNow);
        buttons.Children.Add(later);
        buttons.Children.Add(skip);
        var stack = new StackPanel { Spacing = 12, Margin = new Thickness(18) };
        stack.Children.Add(new TextBlock
        {
            Text = $"PanGen {update.Version} for Mac", FontSize = 18,
            FontWeight = FontWeight.SemiBold, Foreground = Palette.Text,
        });
        stack.Children.Add(status);
        stack.Children.Add(bar);
        stack.Children.Add(buttons);
        dialog.Content = stack;
        dialog.Closed += (_, _) => _updateDialogOpen = false;
        _ = dialog.ShowDialog(this);
    }

    private async Task UpdateNowAsync(UpdateRelease update, Window dialog, TextBlock status,
        ProgressBar bar, StackPanel buttons)
    {
        if (Busy)
        {
            status.Text = "PanGen is busy (generating or downloading). Finish or cancel that first — " +
                          "an update never interrupts a job.";
            return;
        }
        _updating = true;
        foreach (var b in buttons.Children.OfType<Button>()) b.IsEnabled = false;
        bar.IsVisible = true;
        try
        {
            var bundle = Updater.CurrentBundlePath();
            if (bundle is null)
            {
                status.Text = "This copy of PanGen is not running from a PanGen.app bundle, so it " +
                              "cannot replace itself in place. Download the ZIP from the releases " +
                              "page and swap PanGen.app by hand — your models and settings stay put.";
                return;
            }
            var staging = Path.Combine(AppPaths.DataDir, "Updates", update.Version);
            status.Text = $"Downloading PanGen {update.Version} ({Catalog.Human(update.AssetSize)})…";
            var zip = await Updater.DownloadVerified(update, staging, p =>
                Dispatcher.UIThread.Post(() =>
                {
                    bar.Value = p.TotalBytes > 0 ? 100.0 * p.DoneBytes / p.TotalBytes : 0;
                    status.Text = $"Downloading PanGen {update.Version} — " +
                        $"{Catalog.Human(p.DoneBytes)} of {Catalog.Human(p.TotalBytes)}" +
                        (p.BytesPerSecond > 0 ? $" · {Catalog.Human((long)p.BytesPerSecond)}/s" : "") +
                        (p.Eta is { } eta && eta > TimeSpan.Zero ? $" · ETA about {FormatTime(eta)}" : "");
                }), CancellationToken.None);
            status.Text = "Download verified by size and SHA-256. Preparing the new app…";
            var newApp = Updater.ExtractVerifiedApp(zip, staging, update.Version);
            var logPath = Path.Combine(AppPaths.LogDir, "update.log");
            Updater.LaunchSwap(bundle, newApp, staging, logPath);
            status.Text = "Verified. PanGen will now quit, swap itself in place and relaunch. " +
                          "Your models, output, History and settings are not touched.";
            Log.Write($"Update to {update.Version} verified; swap launched.");
            await Task.Delay(900);
            _pendingUpdate = null;
            dialog.Close();
            _engine.Stop();
            Close();
        }
        catch (Exception ex)
        {
            // Nothing was replaced: verification happens before any swap.
            status.Text = "Update failed, and nothing was changed: " + ex.Message;
            Log.Write("Update error: " + ex);
            foreach (var b in buttons.Children.OfType<Button>()) b.IsEnabled = true;
        }
        finally
        {
            _updating = false;
        }
    }

    // ---------- History rerun / delete ----------
    private Dictionary<string, JsonElement>? SelectedHistoryEntry()
    {
        var i = _historyList.SelectedIndex;
        return i >= 0 && i < _historyEntries.Count ? _historyEntries[i] : null;
    }

    private static string HistStr(Dictionary<string, JsonElement> e, string key) =>
        e.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    private void DeleteSelectedHistory(bool deleteFile)
    {
        var entry = SelectedHistoryEntry();
        if (entry is null)
        {
            _status.Text = "Select a History entry first.";
            return;
        }
        var file = HistStr(entry, "file");
        var dir = HistStr(entry, "output_dir");
        try
        {
            if (deleteFile && file.Length > 0 && dir.Length > 0)
            {
                var path = Path.Combine(dir, file);
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(path + ".json")) File.Delete(path + ".json");
                var item = _results.FirstOrDefault(r => r.Path == path);
                if (item is not null)
                {
                    _results.Remove(item);
                    item.Thumb?.Dispose();
                    if (_selected == item) _selected = null;
                    if (_fullViewItem == item) _fullView?.Close();
                    RebuildGrid();
                }
                if (_favorites.Remove(path)) SaveFavorites();
            }
            new HistoryStore().Remove(file, dir);
            RefreshHistory();
            _status.Text = deleteFile
                ? $"Deleted {file}, its sidecar and its History entry."
                : $"Removed the History entry for {file}. The image file was not touched.";
        }
        catch (Exception ex)
        {
            _status.Text = $"Could not delete that History entry: {ex.Message}";
            _status.Foreground = Palette.Bad;
        }
    }

    /// Load a History entry's task/settings/prompt back into the Make
    /// screen. The original photo is never copied into History, so
    /// Wallpaper/Edit/Upscale ask for it again by name; Create is ready
    /// to Generate as-is.
    private void RerunSelectedHistory()
    {
        var entry = SelectedHistoryEntry();
        if (entry is null)
        {
            _status.Text = "Select a History entry first.";
            return;
        }
        var settings = entry.TryGetValue("settings", out var sEl) &&
                       sEl.ValueKind == JsonValueKind.Object
            ? sEl.EnumerateObject().ToDictionary(p => p.Name, p => p.Value)
            : new Dictionary<string, JsonElement>();
        string SStr(string key) =>
            settings.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? "" : "";
        var task = SStr("task");
        if (task.Length == 0) task = HistStr(entry, "route");
        var taskIndex = Array.IndexOf(TaskKeys, task);
        if (taskIndex < 0)
        {
            _status.Text = $"That History entry is a '{task}' job, which this Mac build cannot rerun.";
            return;
        }
        SetTask(taskIndex);
        var presetKey = SStr("output");
        var presetIndex = Presets.All.ToList().FindIndex(p => p.Key == presetKey);
        if (presetIndex >= 0) _preset.SelectedIndex = presetIndex;
        _route.SelectedIndex = SStr("prompt_route") == Prompts.OriginalRoute ? 1 : 0;
        if (settings.TryGetValue("attempts", out var attempts) &&
            attempts.ValueKind == JsonValueKind.Number && attempts.TryGetInt32(out var n))
            _attempts.SelectedIndex = Math.Clamp(n - 1, 0, 5);
        if (settings.TryGetValue("exact_7680", out var exact) &&
            exact.ValueKind is JsonValueKind.True or JsonValueKind.False)
            _exact7680.IsChecked = exact.GetBoolean();
        var sizeText = SStr("size");
        var sizeIndex = Array.FindIndex(CreateSizes, s => s.ToString() == sizeText);
        if (sizeIndex >= 0) _createSize.SelectedIndex = sizeIndex;
        if (settings.TryGetValue("scale", out var scale) &&
            scale.ValueKind == JsonValueKind.Number && scale.TryGetInt32(out var sc))
            _resizeScale.SelectedIndex = Math.Clamp(sc - 2, 0, 2);
        if (task == "wallpaper")
            _canvas.SelectedIndex = SStr("mode") == "safe" ? 1 : 0;
        else if (task is "edit" or "create")
        {
            var model = SStr("model");
            var idx = model.Length > 0
                ? (model == "klein" ? 1 : 0)
                : settings.TryGetValue("best_quality", out var best) &&
                  best.ValueKind == JsonValueKind.True ? 0 : 1;
            if (task == "edit") _editModelIdx = idx; else _createModelIdx = idx;
        }
        var prompt = HistStr(entry, "prompt");
        _prompt.Text = prompt.Length > 0 ? prompt
            : task == "wallpaper" ? Prompts.BackgroundPrompt : "";
        RefreshTask();
        ShowView(0);
        var source = HistStr(entry, "source_name");
        _status.Text = task == "create"
            ? "Rerun ready — the Create prompt and settings are loaded. Press Generate."
            : $"Rerun ready — settings loaded. Add the original photo again" +
              (source.Length > 0 ? $" ({source})" : "") +
              " (History never copies originals), then press Generate.";
        _status.Foreground = Palette.Text;
    }

    private static Control TextView(string text) => new ScrollViewer
    {
        Content = new TextBlock
        {
            Text = text, Foreground = Palette.Text, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(18, 16, 24, 24), MaxWidth = 880, HorizontalAlignment = HorizontalAlignment.Left, LineHeight = 21,
        },
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
    };
}
