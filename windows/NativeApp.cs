using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalGenerator;

/// The native PanGen window: one screen, no tabs, no browser,
/// no webview.  ComfyUI and the Python app are the invisible backend at
/// Logic.AppUrl, already started by the launcher; every control here is
/// a Windows control or custom drawing, and every fact shown before
/// Generate (route note, native vs final sizes) comes from that same
/// backend, so what is displayed is what runs.
public sealed class NativeMainForm : Form
{
    private sealed record Choice(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class InputImage
    {
        public required byte[] Bytes;
        public required string Name;
        public (int W, int H)? Size;
        public Bitmap? Bitmap;      // oriented, exact size; WebP via the backend
        public string? PreviewError; // why there is no picture, if there is none
        public string? OutputFile;   // set only when this input IS an output PNG
        public string? ResultId;     // 1.6.1 verified-by-backend identification
        public string? GenerationId;
        public string? UpscaleNote;  // state summary or plain reason
    }

    private sealed class BeforeSource
    {
        public byte[]? Bytes;
        public string? Path;
        // A restored 1.6.1 wallpaper: no bytes in this window, but
        // the backend still holds the stored original and its exact
        // rectangle, fetched only if Before / after is pressed.
        public string? StoredResultId;
    }

    private readonly string _root;
    private readonly FileLog _log;
    private readonly NativeApi _api;
    private readonly UpdateCoordinator _updates;
    private NativeUiInfo _info = NativeUiInfo.Mirrored("16gb");
    private JsonArray _models = new();
    // Backend-owned edit/logo/create rows and the three explicit
    // picks (null = dynamic default, decided by those rows at run
    // time).  Each pick is its own: Create never borrows Edit's or
    // Cut out a logo's, or the reverse.
    private List<JsonObject> _editModels = new();
    private string? _editModelPick;
    private string? _logoModelPick;
    private string? _createModelPick;
    private string? _routeErrorKind;
    private bool _syncingEditModel;
    private bool _backendFailed;
    private bool? _kleinInstalled;
    // False on a fresh window: a missing model is only ever named
    // once panhead2016 picks a task, adds an image, applies saved work
    // or presses Generate (NativeModelGuidance).
    private bool _modelGuidanceEngaged;
    private string? _downloadJob;   // a Models download still running behind its dialog
    private bool _closeApproved;
    private bool _closeChecking;
    private string _profile = "16gb";

    private string _action = "extend";
    private string? _tool;
    private InputImage? _input;
    private Bitmap? _mask;
    private int _maskFeather = 4;
    private List<NativeBatchItem> _batch = new();
    private bool _savedBatchKept;
    private bool _batchRunning;
    private bool _running;
    private string? _runningJob;
    private bool _cancelCurrent;
    private bool _cancelAll;
    private bool _pauseAfterCurrent;
    private bool _generateStarting;   // double-Generate guard, before _running
    private readonly NativeUiState? _restored;
    private readonly Dictionary<string, string> _taskPrompts = new();
    private bool _uiStateReady;
    private bool _trainingPromptDefaultMigrated;
    private bool _autoDescribe = true;
    private bool _startWithEmptyPrompt;
    private bool _showExplanations = true;
    private JsonObject? _route;
    private string? _routeError = "Working out the route…";
    private int _routeSeq;
    private bool _applying;
    // A rerun History accepted, applied the moment that dialog is
    // gone; then the same rerun, pending, so adding the photo can
    // say so instead of wiping the one message that mattered.
    private (NativeHistoryRerun Rerun, bool ClearBatch)? _rerunToApply;
    private (NativeHistoryRerun Rerun, string Summary, string? Note)? _pendingRerun;

    // Layout hosts
    private readonly BufferedPanel _header = new();
    private readonly PanScrollPanel _leftScroll = new();
    private readonly BufferedPanel _composer = new();
    private readonly BufferedPanel _actions = new() { BackColor = Theme.Panel };
    private readonly BufferedPanel _right = new();
    private readonly Label _health;
    private string _healthDetail = "";
    private readonly PanMark _mark = new();
    private readonly Label _title;
    private readonly Label _subtitle;
    private readonly RowPanel _headerButtons;
    // D2 top toolbar: History/Models/Settings on the right, Saved
    // prompts and Help & limits in the overflow menu. No sidebar.
    private readonly List<PanPlayButton> _toolbarButtons = new();
    private PanPlayButton? _settingsButton;
    private readonly PanPlayButton _overflowButton = new("More", "");
    private Action? _openPresets;
    private Action? _openLimits;
    private readonly PanCheckBox _favoritesOnly = new("Favorites");
    private readonly Button _deleteAll;
    private NativeCard? _selectedCard;
    // F1b: the green Complete! banner above Results, its ~6 second
    // timer and short fade, and how many images landed in this burst.
    private readonly PanCompleteBanner _complete = new() { Visible = false };
    private readonly System.Windows.Forms.Timer _completeTimer = new() { Interval = 6000 };
    private readonly System.Windows.Forms.Timer _completeFade = new() { Interval = 30 };
    private NativeCard? _completeCard;
    private int _completeCount;
    private long _completeSoundAt;
    private PanProgressTile? _progressTile;
    private readonly List<PanProgressTile> _queuedTiles = new();
    private HashSet<string> _favorites = new();
    private bool _dragOver;
    private readonly Label _dragOverlay;
    private int S(int logical) => Ui.Px(this, logical);
    /// E1 design scale (NativeE1.cs): 1.0 at the mockup's 3823x2128.
    internal double DesignScale => E1.Scale(ClientSize.Width, ClientSize.Height);
    private int D(int design) => E1.Px(DesignScale, design);
    private Font DF(float designPx, bool bold = false, bool semibold = false) =>
        E1.Font(DesignScale, designPx, bold, semibold);
    private readonly BufferedPanel _statusBar = new();
    private string _gpuName = "";
    private PanPlayButton? _outputFolderButton;
    private readonly BufferedPanel _promptCard = new();
    private Label _promptName = null!;
    private Label _promptSub = null!;
    private Button _promptSaved = null!;
    private Button _promptEdit = null!;
    private bool _promptOpen;
    private Label _otherSizesLabel = null!;
    private Label _optionsLabel = null!;
    private Label _attemptsLabel = null!;
    private Label _seedLabel = null!;
    private Label _resolutionLabel = null!;
    private Label _hint = null!;
    private Label _resultsSub = null!;
    private Button _pickButton = null!;
    private Button _folderButton = null!;
    private Button _pasteButton = null!;
    private double _fontsAt = -1;
    private readonly Dictionary<Control, E1FieldHost> _fieldHosts = new();
    private Control Hosted(Control c)
    {
        if (c is not (TextBox or NumericUpDown)) return c;
        if (!_fieldHosts.TryGetValue(c, out var host)) _fieldHosts[c] = host = new E1FieldHost(c);
        return host;
    }

    // Composer controls
    private readonly DropPanel _drop;
    private readonly RowPanel _dropButtons;
    private readonly Button _clearInput;
    private readonly TextBox _prompt;
    private readonly PanPromptHost _promptHost;
    private readonly List<PanTaskButton> _taskButtons = new();
    private readonly List<PanChoiceButton> _editModeButtons = new();
    private readonly List<PanChoiceButton> _sizeButtons = new();
    private readonly Button _moreSizes;
    private readonly Button _useBackgroundPrompt;
    private readonly Button _autoButton;
    private readonly Label _routeDetail;
    private bool _moreSizesOpen;
    private readonly BufferedPanel _maskPanel = new();
    private readonly BufferedPanel _upscalePanel = new();
    private readonly BufferedPanel _backgroundPanel = new();
    private readonly BufferedPanel _logoPanel = new();
    private readonly CheckBox _trimLogo;
    private readonly Label _maskState;
    private readonly List<PanChoiceButton> _upscaleScaleButtons = new();
    private string _upscaleScale = "2";
    private readonly TextBox _upscaleWidth;
    private readonly Label _upscaleWidthLabel;
    private readonly Label _upscaleModelLabel;
    private readonly List<PanChoiceButton> _upscaleModelButtons = new();
    private string _upscaleModel = "realesrgan";
    private readonly List<PanChoiceButton> _backgroundButtons = new();
    private string _backgroundMethod = "ai";
    private readonly List<PanChoiceButton> _placementButtons = new();
    private readonly Label _placementLabel;
    private readonly Label _placementNote;
    private string _placement = "whole";
    private double _placementOffset = 0.5;
    private readonly List<PanChoiceButton> _engineButtons = new();
    private readonly Label _engineLabel;
    private string _engine = "qwen";
    private readonly ComboBox _output;
    // The route sentence as the backend decided it, and the plain
    // label that details a working route under TECHNICAL DETAIL.
    // There is no route bar any more: the hint under Generate is the
    // one immediate status, so "Add an image to generate" is never
    // said twice (E1 QA, 2026-12-16).
    private string _routeText = "";
    private NativeNoteKind _routeKind = NativeNoteKind.Neutral;
    private readonly Label _routeNote;
    private readonly Label _sizeDetail;
    private readonly Button _advancedToggle;
    private readonly BufferedPanel _advanced = new();
    private bool _advancedOpen;
    private readonly ComboBox _resolution;
    private readonly NumericUpDown _attempts;
    private readonly Label _modelLabel;
    private readonly ComboBox _model;
    private readonly Label _modelNote;
    private readonly Label _modelFixed;
    private readonly Label _editModelLabel;
    private readonly ComboBox _editModel;
    private readonly Label _editModelNote;
    private readonly Label _logoCaption;
    private readonly TextBox _seed;
    private readonly TextBox _steps;
    private readonly NumericUpDown _guidance;
    private readonly CheckBox _transparent;
    private readonly CheckBox _ultra7680;
    private readonly CheckBox _fallback;
    private readonly Dictionary<string, CheckBox> _alsoMake = new();
    private readonly Label _imageLabel;
    private readonly Label _promptLabel;
    private readonly Label _actionLabel;
    private readonly Label _outputLabel;
    private readonly Label _resultsTitle;
    private readonly Label _outputLink;
    private bool _outputExpanded;
    private readonly Label _outputFolderLabel;
    private readonly Label _outputFolderPath;
    private readonly Label _outputFolderNote;
    private readonly RowPanel _outputFolderButtons;
    private readonly Button _outputFolderReset;
    private readonly Button _outputFolderChange;
    private readonly ToolTip _toolTip = new();
    private string _outputFolder = "";
    private bool _outputFolderIsDefault = true;
    private string? _outputFolderError;

    // Actions / right side
    private readonly Button _go;
    private readonly Button _cancel;
    private readonly Button _pauseButton;
    private readonly Button _cancelAllButton;
    private readonly Label _banner;
    private readonly BufferedPanel _progressPanel = new();
    private readonly Label _progressHeadline;
    private readonly NativeProgressBar _progressBar = new();
    private readonly Label _progressDetail;
    private readonly Label _batchHeadline;
    private readonly NativeProgressBar _batchBar = new();
    private readonly Label _batchDetail;
    private readonly Label _status;
    private readonly BufferedPanel _queuePanel = new();
    private readonly Label _queueTitle;
    private readonly Label _queueNote;
    private readonly DataGridView _queue;
    private readonly RowPanel _queueButtons;
    private readonly Button _zipButton;
    private readonly PanScrollPanel _resultsScroll = new();
    private readonly BufferedPanel _results;
    private readonly Label _resultsEmpty;
    private readonly Dictionary<string, Bitmap> _thumbs = new();
    private int _thumbSeq;
    private int _inputSeq;   // a slow WebP decode never overwrites a newer input
    private int _batchSeq;
    private string? _rightGeometry;
    private string? _composerGeometry;
    private string? _resultsLayoutKey;
    private bool _restoreStarted;   // History is put back once per launch
    // Restored results past the launch window (2.2.4): their grid
    // slots are reserved by the layout from the first frame, and
    // the cards themselves are built as scrolling brings their
    // slots near.  Newest first, the pane's own order.
    private readonly List<PendingRestored> _pendingRestored = new();
    private bool _materializingRestored;
    // Dialogs built ahead of their first click (2.2.4), warmed on
    // the header buttons' first hover and handed over on click.
    private NativeHistoryDialog? _warmHistory;
    private NativeModelsDialog? _warmModels;
    private string? _warmModelsJob;
    private Form? _warmSettings;
    private (bool Animations, bool Sound, bool AutoDescribe, bool StartEmpty, bool ShowExpl, string Token)? _warmSettingsState;
    // Results deleted or removed from History this session, and a
    // whole-list clear: a restore still loading behind the modal
    // History dialog must never resurrect what was just removed.
    private readonly HashSet<string> _removedResults = new();
    private bool _historyCleared;
    private int _resultsScrollY;   // where the last right pass wants the view
    private int _progressUpdateDepth;
    private readonly ProgressGate _jobGate = new();   // one live job may paint the bar
    private readonly UpscaleChoiceState _upscaleChoice = new();
    private readonly NotifyIcon _notify;
    private readonly System.Windows.Forms.Timer _routeTimer = new() { Interval = 250 };
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 500 };
    private readonly System.Windows.Forms.Timer _uiStateTimer = new() { Interval = 800 };

    public NativeMainForm(string root, FileLog log)
    {
        _root = root; _log = log; _api = new NativeApi(log);
        _updates = new UpdateCoordinator(this, root, log, UpdateBusyAsync, CloseForUpdate);
        _restored = NativeUiStateStore.Load(root);
        PanMotion.Enabled = _restored?.Animations ?? true;
        PanMotion.Sound = _restored?.CompletionSound ?? true;
        // Auto-describe (2.2.0): the window owns the choice; the
        // backend reads its app-data copy at job time, so write it
        // at launch from the restored state -- the two can then
        // never disagree after an update or a restored backup.
        _autoDescribe = _restored?.AutoDescribe ?? true;
        try { AutoDescribeStore.Save(root, _autoDescribe); } catch { }
        // Start with an empty prompt (2.2.5): default off, so a
        // restored prompt behaves exactly as it always has until
        // the choice is made in Settings.
        _startWithEmptyPrompt = _restored?.StartWithEmptyPrompt ?? false;
        // Show explanations (2.2.7): default on, so the panel's
        // Technical Detail block and Advanced notes read exactly
        // as they always have until the choice is made in Settings.
        _showExplanations = _restored?.ShowExplanations ?? true;
        // No state is a fresh install: the backend default needs no
        // migration.  A 1.0 state has no marker and starts false.
        _trainingPromptDefaultMigrated =
            _restored?.TrainingPromptDefaultMigrated ?? true;
        // Start with an empty prompt (2.2.5): with the choice on,
        // the closed session's words are not even loaded into the
        // per-task slots -- this launch simply has no prompts to
        // restore.  The ui-state file keeps them until the next
        // save; nothing else reads them.
        if (_restored != null && !_startWithEmptyPrompt)
            foreach (var (task, prompt) in _restored.Prompts) _taskPrompts[task] = prompt;
        Theme.Style(this);
        Text = Logic.AppName;   // version is small subtext under PanGen, not the headline
        Ui.Window(this, 1420, 930, 920, 600);
        RestoreWindow();
        AllowDrop = true;
        KeyPreview = true;

        // ---- header -----------------------------------------------------
        _title = NativeUi.Text(Logic.AppName, 15f, bold: true);
        _subtitle = NativeUi.Text(Logic.Version, 8f, muted: true);
        _header.Controls.AddRange(new Control[] { _mark, _title, _subtitle });
        var headerButtons = NativeUi.Row(alignRight: true);
        _headerButtons = headerButtons;
        _favorites = PanFavorites.Load(_root);
        _leftScroll.UseCustomBar();
        _resultsScroll.UseCustomBar();
        _resultsScroll.Scrolled += (_, _) => MaybeMaterializeRestored();
        _complete.ViewClicked += () =>
        {
            if (_completeCard is not { IsDisposed: false } card) return;
            if (!card.Visible) _favoritesOnly.On = false;   // never view a hidden tile
            LayoutRight();
            _resultsScroll.ScrollTo(Math.Max(0, card.Top - D(12)));
            _selectedCard = card;
            ShowFullSize(card);
        };
        _complete.Dismissed += () => HideComplete();
        _completeTimer.Tick += (_, _) =>
        {
            _completeTimer.Stop();
            if (PanMotion.Enabled) _completeFade.Start(); else HideComplete();
        };
        _completeFade.Tick += (_, _) =>
        {
            _complete.Fade -= 0.09;
            if (_complete.Fade <= 0) HideComplete(); else _complete.Invalidate();
        };
        _dragOverlay = NativeUi.Text("Drop it anywhere", 16f, bold: true);
        _dragOverlay.Visible=false; _dragOverlay.TextAlign=ContentAlignment.MiddleCenter; _dragOverlay.BackColor=Theme.AccentSoft;
        var history = new PanPlayButton("History", "");
        history.Click += (_, _) =>
        {
            using var d = TakeWarm(ref _warmHistory) ?? BuildHistoryDialog();
            d.ShowDialog(this);
            // Only now, with History gone: applying behind a modal
            // dialog (and opening the photo picker under it) is how a
            // working rerun still looked like nothing happening.
            if (_rerunToApply is { } accepted)
            {
                _rerunToApply = null;
                _ = ApplyRerun(accepted.Rerun, accepted.ClearBatch);
            }
        };
        history.MouseEnter += (_, _) => PreWarmDialog(() => _warmHistory ??= BuildHistoryDialog());
        var presets = new PanPlayButton("Saved prompts", "");
        _openPresets = () =>
        {
            using var d = new NativePresetsDialog(_api,
                () => (_prompt!.Text, CaptureConcreteSettings()),
                (_, prompt) => { _pendingRerun = null; ApplyPresetPrompt(prompt); Status("Saved prompt applied."); },
                MutationBlock);
            d.ShowDialog(this);
        };
        presets.Click += (_, _) => _openPresets();
        var models = new PanPlayButton("Models", "");
        models.Click += (_, _) =>
        {
            // A warm Models is only as good as the download job it
            // was built around; if that moved on, build fresh.
            if (_warmModels != null && _warmModelsJob != _downloadJob)
            {
                _warmModels.Dispose();
                _warmModels = null;
            }
            using var d = TakeWarm(ref _warmModels) ?? BuildModelsDialog();
            _warmModelsJob = null;
            d.ShowDialog(this);
        };
        models.MouseEnter += (_, _) => PreWarmDialog(() =>
        {
            if (_warmModels == null || _warmModelsJob != _downloadJob)
            {
                _warmModels?.Dispose();
                _warmModelsJob = _downloadJob;
                _warmModels = BuildModelsDialog();
            }
            return _warmModels;
        });
        var limits = new PanPlayButton("Help & limits", "");
        _openLimits = () => NativeLimits.Show(this, _info.ProfileNote, _root, _outputFolder, _updates);
        limits.Click += (_, _) => _openLimits();
        _settingsButton = new PanPlayButton("Settings", "");
        _settingsButton.Click += (_, _) => ShowSettings();
        _settingsButton.MouseEnter += (_, _) => PreWarmDialog(() =>
        {
            _warmSettings ??= BuildSettingsDialog();
            return _warmSettings;
        });
        // E1 toolbar, right side: Output folder FIRST and obvious
        // (amber outline, the mockup's folder glyph), then History,
        // Models, Settings, Help & limits -- plain text, no overflow
        // menu, no icons.  Saved prompts live on the prompt card.
        _outputFolderButton = new PanPlayButton("Output folder", "folder") { AmberOutline = true };
        _outputFolderButton.Click += (_, _) => ShowOutputFolderDialog();
        _toolbarButtons.AddRange(new[] { _outputFolderButton, history, models, _settingsButton, limits });
        foreach (var b in _toolbarButtons) _header.Controls.Add(b);
        _overflowButton.Visible = false;
        headerButtons.Visible = false;
        _header.Controls.Add(headerButtons);

        _health = NativeUi.Text("Starting PanGen…", 8.5f, muted: true);
        Ui.LogicalPadding(_health, new Padding(20, 0, 12, 0));

        // ---- composer ---------------------------------------------------
        _imageLabel = Section("Your image");
        _drop = new DropPanel { AllowDrop = true, Cursor = Cursors.Hand };
        _drop.Click += (_, _) =>
        {
            if (_drop.ConsumeDragMoved()) return;   // that was a window drag, not a pick
            if (!_running) PickPhotos(_batch.Count > 0);
        };
        WireDrop(_drop);
        WireDrop(this);

        _dropButtons = NativeUi.Row();
        var pick = NativeUi.Button("Pick photos"); _pickButton = pick;
        pick.Click += (_, _) => PickPhotos(_batch.Count > 0);
        var folder = NativeUi.Button("Choose folder"); _folderButton = folder;
        folder.Click += (_, _) => PickFolder(_batch.Count > 0);
        var paste = NativeUi.Button("Paste image"); _pasteButton = paste;
        paste.Click += async (_, _) => await PasteAsync();
        _clearInput = NativeUi.Button("Clear image");
        _clearInput.Click += (_, _) => { if (_running) return; if (_batch.Count > 0) ConfirmClearBatch(); else ClearInput(); };
        _dropButtons.Controls.AddRange(new Control[] { pick, folder, paste, _clearInput });

        _promptLabel = Section("Background prompt");
        _prompt = NativeUi.Box(multiline: true);
        _prompt.Text = NativeTasks.BackgroundPrompt;
        _prompt.TextChanged += (_, _) => Changed();
        _promptHost = new PanPromptHost(_prompt);
        _useBackgroundPrompt = NativeUi.Button("Default prompt");
        _useBackgroundPrompt.Click += async (_, _) =>
        {
            _prompt.Text = NativeTasks.BackgroundPrompt;
            await RefreshRouteAsync();
        };

        // Four jobs, and only the chosen job's controls below them.
        // Wallpaper is extend, Edit contains whole/logo/paint/
        // background, and Auto lives quietly in More options.
        _actionLabel = Section("What do you want to do?");
        foreach (var (key, text, detail, icon) in new[]
        {
            ("wallpaper", "Wallpaper", "Extend a photo", "wallpaper"),
            ("edit", "Edit", "Change a photo", "edit"),
            ("create", "Create", "From words", "create"),
            ("upscale", "Upscale", "Make it bigger", "upscale"),
        })
        {
            var button = new PanTaskButton(key, text, detail, icon);
            button.Click += async (_, _) => await SelectTaskAsync(button.Key);
            _taskButtons.Add(button);
        }
        // 2x2, in NativeTasks.EditModes order: Cut out a logo beside
        // Whole image on the top row, because a pinball screenshot
        // is the job it exists for and it should not be the fourth
        // thing a dad has to read.
        foreach (var (key, text, detail) in new[]
        {
            ("whole", "Change something", "Original size"),
            ("logo", "Cut out a logo", "Transparent PNG, one go"),
            ("mask_edit", "Paint an area", "One image"),
            ("background", "Remove background", "Transparent PNG"),
        })
        {
            var button = new PanChoiceButton(key, text, detail);
            button.Click += async (_, _) =>
            {
                _modelGuidanceEngaged = true;
                RememberPrompt();
                _action = "edit";
                _tool = button.Key == "whole" ? null : button.Key;
                RestorePrompt("edit", button.Key);
                _moreSizesOpen = false;
                FillOutputs(SelectedKey(_output!) ?? "auto");
                UpdateToolUi(); ScheduleBatchSave();
                await RefreshRouteAsync();
                // No Fill model: leave the route note saying so in
                // front of him instead of opening the painter over
                // it.  Paint area… still opens it by hand.
                if (_tool == "mask_edit" && _input?.Bitmap != null && _mask == null
                    && CurrentMissingModel() == null)
                    PaintMask();
            };
            _editModeButtons.Add(button);
        }
        foreach (var (key, text, detail) in new[]
        {
            ("iphone", "iPhone", "1320 × 2860"),
            ("ipad", "iPad", "1320 × 1760"),
            ("ultrawide", "Ultrawide", "3754 × 1056"),
            ("mac", "Mac", "3024 × 1964"),
            ("square", "Square", "1 : 1"),
            ("landscape", "Landscape", "16 : 9"),
            ("portrait", "Portrait", "2 : 3"),
            ("3840", "3840 × 2160", ""),
            ("2560", "2560 × 1440", ""),
            ("1920", "1920 × 1080", ""),
            ("auto", "Auto", ""),
            ("original", "Original", ""),
        })
        {
            var button = new PanChoiceButton(key, text, detail);
            button.Click += async (_, _) =>
            {
                _moreSizesOpen = false;
                FillOutputs(button.Key);
                UpdateToolUi(); ScheduleBatchSave();
                await RefreshRouteAsync();
            };
            _sizeButtons.Add(button);
        }
        _moreSizes = NativeUi.Button("More sizes");
        _moreSizes.Click += (_, _) => { _moreSizesOpen = !_moreSizesOpen; LayoutComposer(); };
        _autoButton = NativeUi.Button("Auto — work it out from my prompt");
        _autoButton.Click += async (_, _) =>
        {
            _modelGuidanceEngaged = true;
            RememberPrompt();
            _action = "auto"; _tool = null; _moreSizesOpen = true;
            RestorePrompt("auto");
            FillOutputs(SelectedKey(_output!) ?? "auto");
            UpdateToolUi(); ScheduleBatchSave();
            await RefreshRouteAsync();
        };
        _routeDetail = NativeUi.Text("", 9f, muted: true);
        _routeDetail.TextAlign = ContentAlignment.TopLeft;

        // Tool panels
        _maskState = NativeUi.Text("", 9.5f, muted: true);
        var paint = NativeUi.Button("Paint area…", primary: true);
        paint.Click += (_, _) => PaintMask();
        var clearMask = NativeUi.Button("Clear mask");
        clearMask.Click += async (_, _) =>
        {
            _mask?.Dispose(); _mask = null; UpdateToolUi();
            await RefreshRouteAsync();
        };
        _maskPanel.Controls.AddRange(new Control[] { paint, clearMask, _maskState });
        _maskPanel.Tag = (paint, clearMask);

        // Pills, not full-width dropdowns (2026-12-16): a 2x choice
        // does not need a metre of combo box.  The keys are the same
        // settings values the combos carried.
        foreach (var (key, text, detail) in new[]
        {
            ("2", "2x", ""),
            ("4", "4x", "Full native pass"),
            (NativeUpscale.Ultrawide7680, "7680 wide", "7680 × 2160 exact"),
            ("custom", "Custom width", ""),
        })
        {
            var button = new PanChoiceButton(key, text, detail);
            button.Click += (_, _) =>
            {
                // panhead2016's own pick settles this input: no relayout
                // or route refresh may put the automatic default back.
                _upscaleScale = button.Key;
                if (!_applying) _upscaleChoice.MarkExplicit(UpscaleContext());
                UpdateToolUi(); Changed();
            };
            _upscaleScaleButtons.Add(button);
        }
        _upscaleWidth = NativeUi.Box();
        _upscaleWidth.PlaceholderText = "7680";
        _upscaleWidthLabel = NativeUi.Text("Target width (px)", 9f, muted: true);
        _upscaleModelLabel = Section("Upscale model");
        foreach (var (key, text, detail) in new[]
        {
            ("realesrgan", "RealESRGAN x4plus", ""),
            ("remacri", "Remacri 4x", "Non-commercial"),
        })
        {
            var button = new PanChoiceButton(key, text, detail);
            button.Click += (_, _) =>
            {
                _upscaleModel = button.Key;
                UpdateToolUi(); Changed();
            };
            _upscaleModelButtons.Add(button);
        }
        _upscalePanel.Controls.AddRange(new Control[]
        {
            Caption("Target size"), _upscaleWidthLabel, _upscaleWidth,
            _upscaleModelLabel,
        });
        foreach (var b in _upscaleScaleButtons) _upscalePanel.Controls.Add(b);
        foreach (var b in _upscaleModelButtons) _upscalePanel.Controls.Add(b);

        foreach (var (key, text, detail) in new[]
        {
            ("ai", "AI cutout", "Photos and hair"),
            ("solid", "Solid colour", "Best for logos"),
        })
        {
            var button = new PanChoiceButton(key, text, detail);
            button.Click += (_, _) =>
            {
                _backgroundMethod = button.Key;
                UpdateToolUi(); Changed();
            };
            _backgroundButtons.Add(button);
        }
        _backgroundPanel.Controls.Add(
            Caption("Transparent PNG at the original size. For a logo on one flat colour, choose Solid colour."));
        foreach (var b in _backgroundButtons) _backgroundPanel.Controls.Add(b);
        // Cut out a logo's one tick and its one honest sentence, in
        // the main flow: the caveat belongs before Generate, not in
        // More options where a one-press job would never meet it.
        _trimLogo = NativeUi.Check("Trim empty transparent margins");
        _trimLogo.Checked = true;
        _logoCaption = Caption("The picked model isolates the logo, then PanGen removes the background.");
        _logoPanel.Controls.AddRange(new Control[] { _trimLogo, _logoCaption });
        _trimLogo.CheckedChanged += (_, _) =>
        {
            if (_applying) return;
            // The route sentence and the size line both name the
            // trim, and the backend note may too.
            RenderRouteNote(); UpdateSizeDetail(); Changed();
        };
        _upscaleWidth.TextChanged += (_, _) => Changed();

        _outputLabel = Section("Size");
        _output = NativeUi.Combo();
        FillOutputs("iphone");
        _output.SelectedIndexChanged += async (_, _) =>
        {
            if (_applying) return;
            ScheduleBatchSave();
            await RefreshRouteAsync();
        };
        _routeNote = NativeUi.Text("", 9.5f, muted: true);
        _routeNote.TextAlign = ContentAlignment.TopLeft;
        _sizeDetail = NativeUi.Text("", 9.5f, muted: true);
        _sizeDetail.TextAlign = ContentAlignment.TopLeft;

        // A permanent strip at the top of the results side: where the
        // images go is not an advanced setting, and the composer is
        // already full at the authored size, so buttons there would
        // sit below the scroll fold.
        _resultsTitle = Section("Results");
        _outputLink = NativeUi.Text("Output folder  ›", 9.5f, muted: true);
        _outputLink.Cursor = Cursors.Hand;
        _outputLink.Click += (_, _) => { _outputExpanded = !_outputExpanded; LayoutRight(); };
        _outputFolderLabel = Section("Output folder");
        _outputFolder = Path.Combine(_root, "output");
        _outputFolderPath = NativeUi.Text(NativeOutputFolder.Shorten(_outputFolder), 9.5f);
        _outputFolderPath.TextAlign = ContentAlignment.TopLeft;
        _toolTip.SetToolTip(_outputFolderPath, _outputFolder);
        _outputFolderNote = NativeUi.Text(NativeOutputFolder.Note(true, null), 8.5f, muted: true);
        _outputFolderNote.TextAlign = ContentAlignment.TopLeft;
        _outputFolderButtons = NativeUi.Row();
        _outputFolderChange = NativeUi.Button("Change…");
        _outputFolderChange.Click += async (_, _) => await ChangeOutputFolderAsync();
        var openFolder = NativeUi.Button("Open");
        openFolder.Click += async (_, _) => await OpenOutputAsync();
        _outputFolderReset = NativeUi.Button("Reset to default");
        _outputFolderReset.Visible = false;
        _outputFolderReset.Click += async (_, _) => await SetOutputFolderAsync(new JsonObject { ["reset"] = true });
        _outputFolderButtons.Controls.AddRange(new Control[] { _outputFolderChange, openFolder, _outputFolderReset });

        _advancedToggle = NativeUi.Button("More options  +");
        _advancedToggle.TextAlign = ContentAlignment.MiddleLeft;
        _advancedToggle.Click += (_, _) =>
        {
            _advancedOpen = !_advancedOpen;
            _advancedToggle.Text = _advancedOpen ? "More options  −" : "More options  +";
            LayoutComposer();
            // Opening Advanced shows Advanced, not a taller
            // scrollbar with the new controls below the fold.
            if (_advancedOpen) _leftScroll.ScrollTo(Math.Max(0, _advancedToggle.Top - S(12)));
        };

        _resolution = NativeUi.Combo();
        _resolution.Items.AddRange(new object[]
        {
            new Choice("standard", "Standard"),
            new Choice("safe", "Safe — smaller native generation"),
        });
        _resolution.SelectedIndex = 0;
        _attempts = NativeUi.Number(1, 6, 1);
        // The model is main-screen, never Advanced (panhead2016, 2026-12-14:
        // a 9-minute ETA turned out to be FLUX he could not see coming).
        // Same combo and same settings key as before; LayoutComposer
        // shows the picker for Extend/Paint area and names the fixed
        // model for everything else.
        _modelLabel = Section("Model");
        _model = NativeUi.Combo();
        _modelNote = NativeUi.Text("", 9f, muted: true);
        _modelNote.TextAlign = ContentAlignment.TopLeft;
        _modelFixed = NativeUi.Text("", 9.5f, muted: true);
        _modelFixed.TextAlign = ContentAlignment.TopLeft;
        // Edit's model is main-screen too, after the edit modes and
        // before the prompt -- one combo serving Whole image, Just
        // the logo, Create and an Auto edit/create, each with its
        // own remembered pick.  Missing Qwen stays selectable (no
        // bounce like the wallpaper picker): the backend refusal
        // names the pack, and nothing swaps it quietly.
        _editModelLabel = Section("Model");
        _editModel = NativeUi.Combo();
        _editModelNote = NativeUi.Text("", 9f, muted: true);
        _editModelNote.TextAlign = ContentAlignment.TopLeft;
        _editModel.SelectedIndexChanged += (_, _) =>
        {
            if (_applying || _syncingEditModel) return;
            if (EditModelContext() is not { } context) return;
            _modelGuidanceEngaged = true;
            if (context == "logo") _logoModelPick = SelectedKey(_editModel);
            else if (context == "create") _createModelPick = SelectedKey(_editModel);
            else _editModelPick = SelectedKey(_editModel);
            SyncEditModelPicker();
            LayoutComposer();
            Changed();
        };
        _seed = NativeUi.Box(); _seed.PlaceholderText = "Random";
        _steps = NativeUi.Box(); _steps.PlaceholderText = "Auto";
        _guidance = NativeUi.Number(1, 60, 30);
        _transparent = NativeUi.Check("Also save a best-effort transparent version (Edit/Create only; flood fill from a plain solid background — the edit itself is opaque, original PNG always kept)");
        _ultra7680 = NativeUi.Check("Size an ultrawide Extend final file to 7680x2160 (Lanczos resize, NOT native 7680 generation; use the Upscale tool for a real AI upscale)");
        _fallback = NativeUi.Check("If Extend runs out of VRAM, retry once in Safe mode and label it");
        _fallback.Checked = true;
        foreach (var key in NativeCatalog.FixedOutputs)
            _alsoMake[key] = NativeUi.Check(NativeCatalog.OutputLabel(key).Split(' ')[0] == key
                ? NativeCatalog.OutputLabel(key) : NativeCatalog.OutputLabel(key));
        // Shorter also-make labels, like the old page.
        _alsoMake["iphone"].Text = "iPhone"; _alsoMake["ipad"].Text = "iPad";
        _alsoMake["ultrawide"].Text = "Ultrawide"; _alsoMake["mac"].Text = "Mac";
        BuildAdvanced();
        // The backend plan is per resolution mode now, so a change
        // re-asks the route instead of relabelling a stale plan.
        _resolution.SelectedIndexChanged += (_, _) => Changed();
        _attempts.ValueChanged += (_, _) => ScheduleBatchSave();
        _guidance.ValueChanged += (_, _) => ScheduleBatchSave();
        _model.SelectedIndexChanged += (_, _) =>
        {
            if (_applying) return;
            GuardModelSelection();
            ModelNote();
            // The route sentence, size line and any pending rerun
            // all name the model, so all three change together.
            RenderRouteNote();
            UpdateSizeDetail();
            RefreshPendingRerunBanner();
            ScheduleBatchSave();
        };
        _seed.TextChanged += (_, _) => ScheduleBatchSave();
        _steps.TextChanged += (_, _) => { UpdateSizeDetail(); ScheduleBatchSave(); };
        foreach (var check in new[] { _transparent, _ultra7680 })
            check.CheckedChanged += (_, _) => { UpdateSizeDetail(); ScheduleBatchSave(); };
        _fallback.CheckedChanged += (_, _) => ScheduleBatchSave();
        foreach (var check in _alsoMake.Values)
            check.CheckedChanged += (_, _) => { UpdateSizeDetail(); ScheduleBatchSave(); };

        // E1 prompt card: collapsed row (Default / Training prompt,
        // Saved, Edit…); Edit expands the real prompt box in place.
        _promptName = new PanLineLabel("Default");
        _promptSub = new PanLineLabel("Training prompt") { ForeColor = Theme.Muted };
        _promptSaved = NativeUi.Button("Saved");
        _promptSaved.Click += (_, _) => _openPresets?.Invoke();
        _promptEdit = NativeUi.Button("Edit…");
        // PanButton is AutoSize: under font metrics larger than
        // the design's, the pair grew downward from their placed
        // top and sat low against the card's text (panhead2016,
        // 2026-12-20).  Prompt() places their bounds exactly --
        // centred in the card -- so autosize has nothing to do
        // here (2.2.7).  The Painted area prompt card is this
        // same card, so its Saved/Done pair is covered too.
        _promptSaved.AutoSize = false;
        _promptEdit.AutoSize = false;
        _promptEdit.Click += (_, _) =>
        {
            _promptOpen = !_promptOpen;
            LayoutComposer();
            if (_promptOpen) _prompt.Focus();
        };
        _promptCard.BackColor = Theme.Surface;
        _promptCard.Controls.AddRange(new Control[] { _promptName, _promptSub, _promptSaved, _promptEdit });
        _promptCard.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            PanPaint.FillBackdrop(e.Graphics, _promptCard);
            PanPaint.Surface(e.Graphics, _promptCard.ClientRectangle,
                PanPaint.Scale(_promptCard, 7f), Theme.Surface, Theme.Line,
                Math.Max(1f, PanPaint.Scale(_promptCard, 1f)));
        };
        _otherSizesLabel = NativeUi.Text("Other sizes", muted: true);
        // Placement (2.0.4): how the photo sits in a vertical frame.
        // Whole photo is the original behaviour and stays the
        // default; Large subject scales the photo up to about 65%
        // of the frame height and trims the sides.  The section
        // only shows for vertical sizes (see PlacementApplies).
        _placementLabel = Section("Placement");
        _placementNote = NativeUi.Text("", 9f, muted: true);
        _placementNote.TextAlign = ContentAlignment.TopLeft;
        foreach (var (key, text, detail) in new[]
        {
            ("whole", "Whole photo", "Everything kept, gaps generated"),
            ("large", "Large subject", "Fills more of the frame"),
        })
        {
            var button = new PanChoiceButton(key, text, detail);
            button.Click += (_, _) =>
            {
                _placement = button.Key;
                SyncDropOverlay();
                UpdateToolUi(); Changed();
            };
            _placementButtons.Add(button);
        }
        // Engine (2.1.0): which generation family the Wallpaper
        // route uses.  Qwen is the default and unchanged; FLUX
        // Fill runs one inpaint pass over the whole canvas.  The
        // Model picker only ever shows the chosen engine's models
        // (see FillModels), so a Qwen prompt preset can never
        // label a Fill run or the reverse.
        _engineLabel = Section("Engine");
        foreach (var (key, text, detail) in new[]
        {
            ("qwen", "Qwen", "Staged whole-scene"),
            ("flux_fill", "FLUX Fill", "One pass, whole canvas"),
            ("klein9b", "FLUX.2 Klein 9B", "One pass, whole canvas"),
            ("krea2", "Krea 2", "One pass, whole canvas"),
            ("full_frame", "Full-frame", "Redraws the whole picture"),
            ("ideogram", "Ideogram 4.6", "Precise edit, one pass"),
            ("moss", "MOSS AnyPaint", "Known pixels held"),
        })
        {
            var button = new PanChoiceButton(key, text, detail);
            button.Click += (_, _) => SetEngine(button.Key);
            _engineButtons.Add(button);
        }
        _optionsLabel = Section("Options");
        _attemptsLabel = NativeUi.Text("Attempts", muted: true);
        _seedLabel = NativeUi.Text("Seed", muted: true);
        _resolutionLabel = NativeUi.Text("Resolution", muted: true);
        _hint = NativeUi.Text("", muted: true);
        _hint.TextAlign = ContentAlignment.MiddleCenter;
        _resultsSub = NativeUi.Text("Newest first · latest 60 restored · History has everything", muted: true);
        _deleteAll = NativeUi.Button("Delete all", danger: true);
        _deleteAll.Click += async (_, _) => await DeleteAllResultsAsync();
        _composer.Controls.AddRange(new Control[]
        {
            _promptCard, _otherSizesLabel, _optionsLabel, _attemptsLabel,
            _seedLabel, _resolutionLabel, _hint,
            _actionLabel, _imageLabel, _drop, _dropButtons, _promptLabel, _promptHost,
            _useBackgroundPrompt, _maskPanel, _upscalePanel,
            _backgroundPanel, _logoPanel, _outputLabel, _moreSizes, _output,
            _advancedToggle, _advanced,
        });
        foreach (var b in _taskButtons) _header.Controls.Add(b);
        foreach (var b in _editModeButtons) _composer.Controls.Add(b);
        foreach (var b in _sizeButtons) _composer.Controls.Add(b);
        foreach (var b in _placementButtons) _composer.Controls.Add(b);
        _composer.Controls.Add(_placementLabel);
        _composer.Controls.Add(_placementNote);
        foreach (var b in _engineButtons) _composer.Controls.Add(b);
        _composer.Controls.Add(_engineLabel);
        _drop.OffsetDragged += offset =>
        {
            // A drag on the preview moves the kept window only: no
            // relayout, just the new offset and a repaint.
            _placementOffset = offset;
            _drop.SetOverlayOffset(offset);
            ScheduleBatchSave();
        };
        _leftScroll.Controls.Add(_composer);

        // ---- actions ------------------------------------------------------
        _go = new PanPlayButton("Generate", "") { Primary = true };
        _go.Font = Theme.Font(12f, bold: true);
        _go.Padding = new Padding(38, 11, 38, 11);
        _go.Click += async (_, _) => await GenerateAsync(onlyFailed: false);
        _cancel = NativeUi.Button("Cancel generation", danger: true);
        _cancel.Visible = false;
        _cancel.Click += async (_, _) =>
        {
            _cancelCurrent = true;
            _cancel.Enabled = false;
            try { await CancelRunningAsync(); } finally { _cancel.Enabled = true; }
        };
        _pauseButton = NativeUi.Button("Pause after this photo");
        _pauseButton.Visible = false;
        _pauseButton.Click += (_, _) =>
        {
            _pauseAfterCurrent = true;
            _pauseButton.Enabled = false;
            Status("Pausing after the photo in progress — the queue stays saved.");
        };
        _cancelAllButton = NativeUi.Button("Cancel all", danger: true);
        _cancelAllButton.Visible = false;
        _cancelAllButton.Click += async (_, _) =>
        {
            _cancelAll = true; _cancelCurrent = true;
            _cancelAllButton.Enabled = false;
            try { await CancelRunningAsync(); } finally { _cancelAllButton.Enabled = true; }
        };
        // Generate sits directly under the controls; cancel/pause
        // join under it while a job runs.
        _composer.Controls.AddRange(new Control[] { _go, _cancel, _pauseButton, _cancelAllButton });
        _actions.Visible = false;
        foreach (var c in new Control[] { _go, _cancel, _pauseButton, _cancelAllButton })
        {
            c.TextChanged += (_, _) => LayoutAll();
            c.VisibleChanged += (_, _) => LayoutAll();
        }

        // ---- right side ---------------------------------------------------
        _banner = new Label
        {
            AutoSize = false, Font = Theme.Font(10f, bold: true), ForeColor = Theme.Text,
            BackColor = Color.FromArgb(30, 58, 50),
            TextAlign = ContentAlignment.TopLeft, Visible = false, Cursor = Cursors.Hand,
        };
        Ui.LogicalPadding(_banner, new Padding(12, 9, 12, 9));
        _banner.Click += (_, _) => { _banner.Visible = false; LayoutRight(); };

        _batchHeadline = NativeUi.Text("", 12f, bold: true);
        _batchDetail = NativeUi.Text("", 9f, muted: true);
        _batchDetail.TextAlign = ContentAlignment.TopLeft;
        _progressHeadline = NativeUi.Text("", 12f, bold: true);
        _progressDetail = NativeUi.Text("", 9f, muted: true);
        _progressDetail.TextAlign = ContentAlignment.TopLeft;
        _status = NativeUi.Text("", 9.5f);
        _status.TextAlign = ContentAlignment.TopLeft;
        _progressPanel.Controls.AddRange(new Control[]
            { _batchHeadline, _batchBar, _batchDetail, _progressHeadline, _progressBar, _progressDetail, _status });
        _progressPanel.Visible = false;

        _queueTitle = NativeUi.Text("Queue", 12f, bold: true);
        _queueNote = NativeUi.Text("", 8.5f, muted: true);
        _queueNote.TextAlign = ContentAlignment.TopLeft;
        _queue = BuildQueueGrid();
        _queueButtons = NativeUi.Row();
        _zipButton = NativeUi.Button("Download all ZIP");
        _zipButton.Click += async (_, _) => await SaveBatchZipAsync();
        BuildQueueButtons();
        _queuePanel.Controls.AddRange(new Control[] { _queueTitle, _queueButtons, _queueNote, _queue });
        _queuePanel.Visible = false;

        // Hand-stacked in LayoutRight with AutoScrollMinSize, like the
        // composer: an AutoSize flow panel here would fight the widths
        // LayoutRight gives the cards.
        _results = new BufferedPanel();
        _resultsEmpty = NativeUi.Text(
            "Make your first wallpaper\r\n\r\nDrop a photo in above. PanGen extends it to fit your screen — or pick Create in the toolbar to make one from words.",
            10f, muted: true);
        _resultsEmpty.TextAlign = ContentAlignment.TopLeft;
        _resultsEmpty.Margin = new Padding(0);
        _results.Controls.Add(_resultsEmpty);
        _resultsScroll.Controls.Add(_results);

        _right.Controls.AddRange(new Control[]
            { _resultsTitle, _resultsSub, _outputLink,
              _outputFolderLabel, _outputFolderPath, _outputFolderNote,
              _outputFolderButtons, _banner, _progressPanel, _queuePanel, _favoritesOnly, _deleteAll, _complete, _resultsScroll });
        _favoritesOnly.On = false;
        _favoritesOnly.OnChanged += (_, _) => ApplyResultFilter();

        _health.Visible = false;
        _statusBar.Paint += (_, e) => PaintStatusBar(e.Graphics);
        _header.Paint += (_, e) =>
        {
            using var line = new Pen(Theme.Line, Math.Max(1f, D(2)));
            e.Graphics.DrawLine(line, 0, _header.Height - 1, _header.Width, _header.Height - 1);
        };
        _right.Paint += (_, e) =>
        {
            using var line = new Pen(Theme.Line, Math.Max(1f, D(2)));
            e.Graphics.DrawLine(line, 0, 0, 0, _right.Height);
        };
        _gpuName = (Install.Str(Install.ReadJson(_root), "gpu_name") ?? "")
            .Replace("NVIDIA GeForce ", "").Replace("NVIDIA ", "").Trim();
        Controls.AddRange(new Control[] { _header, _leftScroll, _actions, _right, _health, _statusBar, _dragOverlay });
        _dragOverlay.BringToFront();
        // The wheel scrolls whichever side it is over, cards and all,
        // without a click and without taking the prompt's caret.
        WheelRouting.Attach(this);

        _notify = new NotifyIcon
        {
            Text = Logic.AppName,
            Icon = Icon == null ? SystemIcons.Application : (Icon)Icon.Clone(),
            Visible = false,
        };
        _notify.BalloonTipClicked += (_, _) => { Show(); WindowState = FormWindowState.Normal; Activate(); };

        _routeTimer.Tick += async (_, _) => { _routeTimer.Stop(); await RefreshRouteAsync(); };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); PersistBatch(); };
        _uiStateTimer.Tick += (_, _) => { _uiStateTimer.Stop(); SaveUiState(); };
        Resize += (_, _) => { LayoutAll(); ScheduleUiState(); };
        DpiChanged += (_, _) => BeginInvoke(LayoutAll);
        KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.F1)
            {
                e.Handled = true;
                NativeLimits.Show(this, _info.ProfileNote, _root, _outputFolder, _updates);
                return;
            }
            if (e.Control && e.KeyCode == Keys.Enter && _go.Enabled)
            {
                e.Handled = true; e.SuppressKeyPress = true;
                await GenerateAsync(onlyFailed: false);
                return;
            }
            if (e.Control && e.KeyCode == Keys.O && !_running)
            {
                e.Handled = true; e.SuppressKeyPress = true;
                PickPhotos(_batch.Count > 0);
                return;
            }
            if (e.KeyCode == Keys.Space && _selectedCard != null)
            {
                Control? f2 = this;
                while (f2 is ContainerControl cc && cc.ActiveControl != null) f2 = cc.ActiveControl;
                if (f2 is not (TextBoxBase or Button or ComboBox or CheckBox or NumericUpDown))
                { e.Handled=true; e.SuppressKeyPress=true; ShowFullSize(_selectedCard); return; }
            }
            if (e.Control && e.KeyCode == Keys.V && !_running)
            {
                // Text wins inside a text box: Ctrl+V in the prompt
                // must paste the prompt, even when the clipboard also
                // carries a picture (browsers put both there).
                Control? focused = this;
                while (focused is ContainerControl container && container.ActiveControl != null)
                    focused = container.ActiveControl;
                if (focused is TextBoxBase { ReadOnly: false } && Clipboard.ContainsText())
                    return;
                if (Clipboard.ContainsImage() || Clipboard.ContainsFileDropList())
                {
                    e.Handled = true; e.SuppressKeyPress = true;
                    await PasteAsync();
                }
            }
        };
        FormClosing += (_, e) =>
        {
            // Closing PanGen stops its own backend and ComfyUI (the
            // launcher does that the moment this window is gone), so
            // work still running gets one plain question first.  The
            // check is async because a model download can be running
            // behind its closed dialog; an idle close answers from
            // the local backend in milliseconds and asks nothing.
            if (_closeApproved || e.CloseReason == CloseReason.WindowsShutDown)
            {
                PersistBatch(); SaveUiState();
                _warmHistory?.Dispose(); _warmModels?.Dispose(); _warmSettings?.Dispose();
                return;
            }
            e.Cancel = true;
            if (_closeChecking) return;
            _closeChecking = true;
            _ = CloseWhenReadyAsync();
        };
        Shown += async (_, _) =>
        {
            LayoutAll();
            await InitialiseAsync();
            // Only now, with the window shown and usable, and never
            // awaited: one background GitHub check per launch (1.5).
            // Opening PanGen can never wait on the internet.
            _ = _updates.CheckOnStartupAsync();
        };
        // A hand-placed row whose child changed (Generate becomes
        // "Generate 12 photos", Cancel appears, Clear image appears)
        // asks for the layout pass that owns its bounds.
        _headerButtons.RelayoutRequested = LayoutAll;
        _dropButtons.RelayoutRequested = LayoutComposer;
        _queueButtons.RelayoutRequested = LayoutRight;
        if (_restored?.Settings is { } saved)
        {
            string? action = NativeJson.Str(saved, "action");
            string slot = NativeTasks.PromptKey(NativeTasks.TaskForAction(action),
                NativeTasks.EditModeForAction(action));
            // Restoring is not a choice panhead2016 just made, so it never
            // engages missing-model guidance: the other install's logo window opens
            // exactly as quiet as he left it, in the mode he left it in.
            ApplySettings(saved,
                _taskPrompts.TryGetValue(slot, out var prompt) ? prompt : null,
                engage: false);
        }
        // Start with an empty prompt (2.2.5): the restore above ran
        // as it always does (the wallpaper prefill included), but
        // the box itself opens empty, and the showing slot is
        // re-remembered empty so a task switch cannot bring the
        // closed session's words back.  Launch only: a History
        // rerun still lands its own prompt in the box untouched.
        if (_startWithEmptyPrompt)
        {
            _prompt.Text = "";
            RememberPrompt();
        }
        // No quality toggle to reapply: the restored Settings above
        // already hold the exact Model dropdown / per-task picks
        // that were effective when PanGen closed (see NativeUiState).
        _uiStateReady = true;
        UpdateToolUi();
        LayoutAll();
    }

    private static Label Section(string text)
    {
        var label = NativeUi.Text(text, 10f, bold: true);
        label.TextAlign = ContentAlignment.MiddleLeft;
        return label;
    }

    private static Label Caption(string text)
    {
        var label = NativeUi.Text(text, 9f, muted: true);
        label.TextAlign = ContentAlignment.TopLeft;
        label.Tag = "caption";
        return label;
    }

    private static void SetText(Label label, string text)
    {
        if (label.Text != text) label.Text = text;
    }

    /// One progress poll is one transaction: status, headline, detail,
    /// bar and batch line all update first, then the right side is
    /// relaid out at most once -- and only if its geometry changed.
    private void ProgressUpdate(Action update)
    {
        _progressUpdateDepth++;
        try { update(); }
        finally { _progressUpdateDepth--; }
        RelayoutRightIfGeometryChanged();
    }

    /// Everything on the right whose change can move another control:
    /// window size, DPI, which panels show, and the wrapped height of
    /// every progress label.  Text that changes without changing a
    /// height (a new sampler step, a ticking elapsed time) is not in
    /// here, so a normal poll touches only the changed labels and the
    /// bar -- no LayoutRight, no scroll reset, no card relayout, no
    /// invalidation beyond those controls.  panhead2016's 2026-12-14 video
    /// is what the old unconditional version looked like: the result
    /// picture erased to black once per poll.
    private string RightGeometry()
    {
        int width = _right.ClientSize.Width - S(32);
        if (width < S(180)) return $"small|{_right.ClientSize}|{DeviceDpi}";
        int H(Label label, bool present) =>
            present ? Ui.MeasureHeight(label, label.Text, width) : 0;
        bool panel = _progressPanel.Visible;
        bool batch = panel && _batchHeadline.Text != "";
        bool progress = panel && _progressHeadline.Text != "";
        bool status = panel && _status.Text != "";
        return string.Join("|", _right.ClientSize.Width, _right.ClientSize.Height,
            DeviceDpi, _banner.Visible, H(_banner, _banner.Visible), _complete.Visible, panel,
            batch, H(_batchHeadline, batch), H(_batchDetail, batch),
            progress, H(_progressHeadline, progress), H(_progressDetail, progress),
            status, H(_status, status), _queuePanel.Visible,
            H(_outputFolderPath, true), H(_outputFolderNote, true), _outputFolderReset.Visible);
    }

    private void RelayoutRightIfGeometryChanged()
    {
        if (_progressUpdateDepth > 0) return;   // the poll transaction decides once
        if (RightGeometry() != _rightGeometry) LayoutRight();
    }

    private void Status(string text)
    {
        SetText(_status, text);
        if (text != "") _progressPanel.Visible = true;
        RelayoutRightIfGeometryChanged();
    }

    private void ShowBanner(string text, NativeNoteKind kind = NativeNoteKind.Info)
    {
        _banner.BackColor = kind switch
        {
            NativeNoteKind.Error => Color.FromArgb(62, 34, 30),
            NativeNoteKind.Neutral => Theme.Surface,
            _ => Color.FromArgb(30, 58, 50),
        };
        _banner.Text = text + "   (click to dismiss)";
        _banner.Visible = true;
        LayoutRight();
    }

    /// One running-state gate for every dialog that could change
    /// the job underneath it: Use as input, a saved prompt, a
    /// model download or removal, Delete.  Looking stays allowed.
    private string? MutationBlock() => _running || _generateStarting
        ? "A job is running — let it finish or cancel it first. Nothing was changed."
        : null;

    private void ConfirmClearBatch()
    {
        if (_batch.Count == 0) return;
        var counts = NativeBatchCounts.For(_batch);
        if (MessageBox.Show(this,
                $"Clear this batch? That deletes the saved queue and its copied photos: "
                + $"{counts.Total} photos, {counts.Done} done"
                + (counts.Failed > 0 ? $", {counts.Failed} failed or partial" : "")
                + $", {counts.Waiting} waiting. "
                + "Finished PNGs stay in the output folder, and your originals are untouched.",
                Logic.DisplayName, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            ClearBatch();
    }

    private void RestoreWindow()
    {
        // Ui.Window applies the authored size on Load; this handler
        // is registered after it, so a remembered window is the
        // last word instead of being overwritten by the default.
        Load += (_, _) => RestoreWindowNow();
    }

    private void RestoreWindowNow()
    {
        if (_restored is not { Width: { } w, Height: { } h } state
            || w < 600 || h < 400) return;
        var bounds = new Rectangle(state.X ?? Left, state.Y ?? Top, w, h);
        // Only a window a real screen still shows a useful piece of:
        // an unplugged monitor must not hide PanGen forever.
        if (!Screen.AllScreens.Any(screen =>
                Rectangle.Intersect(screen.WorkingArea, bounds) is { Width: >= 300, Height: >= 200 }))
            return;
        StartPosition = FormStartPosition.Manual;
        Bounds = bounds;
        if (state.Maximized) WindowState = FormWindowState.Maximized;
    }

    private void ScheduleUiState()
    {
        if (!_uiStateReady) return;
        _uiStateTimer.Stop(); _uiStateTimer.Start();
    }

    private void SaveUiState()
    {
        if (!_uiStateReady || IsDisposed) return;
        RememberPrompt();
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        NativeUiStateStore.Save(_root, new NativeUiState
        {
            Settings = NativeUiStateStore.Seedless(CaptureSettings()),
            Prompts = new Dictionary<string, string>(_taskPrompts),
            X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height,
            Maximized = WindowState == FormWindowState.Maximized,
            TrainingPromptDefaultMigrated = _trainingPromptDefaultMigrated,
            Animations = PanMotion.Enabled,
            CompletionSound = PanMotion.Sound,
            AutoDescribe = _autoDescribe,
            StartWithEmptyPrompt = _startWithEmptyPrompt,
            ShowExplanations = _showExplanations,
        });
    }

    private void Changed()
    {
        if (_applying) return;
        _routeTimer.Stop(); _routeTimer.Start();
        ScheduleBatchSave();
        ScheduleUiState();
    }

    private void ScheduleBatchSave()
    {
        ScheduleUiState();
        if (_batch.Count == 0 || _applying) return;
        _saveTimer.Stop(); _saveTimer.Start();
    }

    // ---- layout -----------------------------------------------------------

    private bool _layingOut;
    private void LayoutAll()
    {
        if (_layingOut || ClientSize.Width <= 0 || _headerButtons == null) return;
        _layingOut = true;
        try { LayoutAllCore(); }
        finally { _layingOut = false; }
    }

    /// Every main-window font at its mockup pixel size, reapplied
    /// only when the design scale really changed (a resize drag must
    /// not churn fonts per pixel... it does, but only on change).
    private void ApplyE1Fonts()
    {
        if (Math.Abs(DesignScale - _fontsAt) < 0.0005) return;
        _fontsAt = DesignScale;
        _title.Font = DF(42, bold: true);
        _subtitle.Font = DF(24);
        foreach (var b in _taskButtons) b.Font = DF(30, semibold: true);
        foreach (var b in _toolbarButtons) b.Font = DF(29, semibold: true);
        foreach (var l in new[] { _imageLabel, _promptLabel, _outputLabel, _optionsLabel,
                     _upscaleModelLabel, _alsoMakeLabel, _advancedLabel, _technicalLabel })
        { if (l != null) { l.Font = DF(24, bold: true); l.ForeColor = E1.Faint; } }
        foreach (var l in new[] { _routeCaption, _sizeCaption, _modelCaption, _backendCaption })
        { if (l != null) { l.Font = DF(25, semibold: true); l.ForeColor = Theme.Text; } }
        _resultsTitle.Font = DF(40, bold: true); _resultsTitle.ForeColor = Theme.Text;
        _resultsSub.Font = DF(26);
        _favoritesOnly.Font = DF(28, semibold: true);
        _deleteAll.Font = DF(27, semibold: true);
        foreach (var b in new[] { _pickButton, _folderButton, _pasteButton, _clearInput })
            if (b != null) b.Font = DF(27, semibold: true);
        foreach (var b in _sizeButtons) b.Font = DF(30, semibold: true);
        foreach (var b in _editModeButtons) b.Font = DF(29, semibold: true);
        foreach (var b in _upscaleScaleButtons.Concat(_upscaleModelButtons).Concat(_backgroundButtons))
            b.Font = DF(28, semibold: true);
        _otherSizesLabel.Font = DF(25, semibold: true);
        _promptName.Font = DF(30, semibold: true);
        _promptSub.Font = DF(24);
        _promptSaved.Font = DF(26, semibold: true);
        _promptEdit.Font = DF(26, semibold: true);
        _prompt.Font = DF(27);
        foreach (var l in new[] { _attemptsLabel, _seedLabel, _resolutionLabel, _modelLabel, _editModelLabel })
        { l.Font = DF(25, semibold: true); l.ForeColor = Theme.Muted; }
        foreach (var c in new Control[] { _attempts, _seed, _resolution, _model, _editModel,
                     _steps, _guidance, _upscaleWidth, _output })
        { c.Font = DF(28, semibold: true); c.BackColor = Theme.Surface; c.ForeColor = Theme.Text; }
        _go.Font = DF(36, bold: true);
        _hint.Font = DF(25);
        foreach (var b in new[] { _cancel, _pauseButton, _cancelAllButton, _useBackgroundPrompt, _autoButton, _trioButton })
            b.Font = DF(27, semibold: true);
        foreach (var l in new[] { _routeNote, _routeDetail, _sizeDetail, _modelNote,
                     _modelFixed, _editModelNote, _logoCaption, _maskState, _advancedNote,
                     _alsoMakeNote, _upscaleWidthLabel, _resultsEmpty, _queueNote,
                     _progressDetail, _batchDetail, _status })
            if (l != null) l.Font = DF(25);
        foreach (var l in new[] { _progressHeadline, _batchHeadline, _queueTitle })
            l.Font = DF(30, semibold: true);
        _banner.Font = DF(26, semibold: true);
        foreach (var c in new[] { _trimLogo, _transparent, _ultra7680, _fallback }
                     .Concat(_alsoMake.Values))
            c.Font = DF(26);
        foreach (var (label, _, _, _) in _advancedFields)
        { label.Font = DF(25, semibold: true); label.ForeColor = Theme.Muted; }
        foreach (var panel in new[] { _maskPanel, _upscalePanel, _backgroundPanel, _logoPanel, _queuePanel })
            foreach (var c in panel.Controls.Cast<Control>())
            {
                if (c is Button b && b is not PanChoiceButton) b.Font = DF(27, semibold: true);
                else if (c is Label l && (string?)l.Tag == "caption") l.Font = DF(25);
            }
        _queue.Font = DF(24);
        _resultsLayoutKey = null;
    }

    private void PaintStatusBar(Graphics g)
    {
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        PanPaint.FillExact(g, _statusBar.ClientRectangle, E1.Toolbar);
        using (var line = new Pen(Theme.Line, Math.Max(1f, D(2))))
            g.DrawLine(line, 0, 0, _statusBar.Width, 0);
        bool ready = _health.Text.StartsWith("Ready");
        using (var dot = new SolidBrush(ready ? E1.Green : NativeUi.Bad))
            g.FillEllipse(dot, D(38), (_statusBar.Height - D(18)) / 2, D(18), D(18));
        using var semi = DF(26, semibold: true);
        using var plain = DF(26);
        string state = ready ? "Ready" : _health.Text;
        TextRenderer.DrawText(g, state, semi,
            new Rectangle(D(74), 0, Math.Max(1, _statusBar.Width - D(74)), _statusBar.Height),
            Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        if (!ready) return;
        int stateW = TextRenderer.MeasureText(g, state, semi).Width;
        string profile = _profile.Replace("gb", " GB", StringComparison.OrdinalIgnoreCase)
            + " profile" + (_gpuName == "" ? "" : " · " + _gpuName);
        int profileW = TextRenderer.MeasureText(g, profile, plain).Width;
        TextRenderer.DrawText(g, profile, plain,
            new Rectangle(_statusBar.Width - D(40) - profileW, 0, profileW + D(4), _statusBar.Height),
            Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);
        int outX = Math.Max(D(220), D(74) + stateW + D(40));
        TextRenderer.DrawText(g, "Output:  " + _outputFolder, plain,
            new Rectangle(outX, 0, Math.Max(1, _statusBar.Width - outX - profileW - D(80)), _statusBar.Height),
            Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    /// Output folder, from its toolbar button: one tidy dialog with
    /// the real path and Change / Open / Reset -- never a text dump
    /// into Results.
    private void ShowOutputFolderDialog()
    {
        using var d = new Form();
        Theme.Style(d);
        d.Text = "Output folder";
        d.StartPosition = FormStartPosition.CenterParent;
        d.ShowInTaskbar = false;
        d.ClientSize = new Size(D(1020), D(560));
        d.MinimumSize = new Size(D(700), D(420));
        var title = NativeUi.Text("Output folder"); title.Font = DF(40, bold: true);
        var path = NativeUi.Text(_outputFolder); path.Font = DF(30, semibold: true);
        var note = NativeUi.Text(NativeOutputFolder.Note(_outputFolderIsDefault, _outputFolderError), muted: true);
        note.Font = DF(26);
        if (_outputFolderError != null) note.ForeColor = NativeUi.Bad;
        var change = NativeUi.Button("Change…", primary: true);
        var open = NativeUi.Button("Open");
        var reset = NativeUi.Button("Reset to default");
        var close = NativeUi.Button("Done");
        foreach (var btn in new[] { change, open, reset, close }) btn.Font = DF(28, semibold: true);
        reset.Visible = !_outputFolderIsDefault;
        void Refresh()
        {
            path.Text = _outputFolder;
            note.Text = NativeOutputFolder.Note(_outputFolderIsDefault, _outputFolderError);
            note.ForeColor = _outputFolderError == null ? Theme.Muted : NativeUi.Bad;
            reset.Visible = !_outputFolderIsDefault;
            _statusBar.Invalidate();
            Layout();
        }
        change.Click += async (_, _) => { await ChangeOutputFolderAsync(); Refresh(); };
        open.Click += async (_, _) => await OpenOutputAsync();
        reset.Click += async (_, _) =>
        { await SetOutputFolderAsync(new JsonObject { ["reset"] = true }); Refresh(); };
        close.Click += (_, _) => d.Close();
        d.Controls.AddRange(new Control[] { title, path, note, change, open, reset, close });
        void Layout()
        {
            int m = D(52), w = Math.Max(D(400), d.ClientSize.Width - m * 2);
            int y = m;
            y += FitLabel(title, w, m, y) + D(24);
            y += FitLabel(path, w, m, y) + D(16);
            y += FitLabel(note, w, m, y) + D(44);
            int x = m;
            foreach (var btn in new[] { change, open, reset, close }.Where(v => v.Visible))
            {
                int bw = Ui.MeasureText(btn, btn.Text).Width + D(72);
                if (x > m && x + bw > m + w) { x = m; y += D(96); }
                btn.SetBounds(x, y, bw, D(80));
                x += bw + D(18);
            }
        }
        d.Resize += (_, _) => Layout();
        d.Shown += (_, _) => Layout();
        Layout();
        d.ShowDialog(this);
        _statusBar.Invalidate();
    }

    private void LayoutAllCore()
    {
        ApplyE1Fonts();
        // E1, at the mockup's measurements (render_concepts.py):
        // 132 toolbar, 900 fixed left panel, results right, 62 status
        // bar -- all design pixels through D(), so 3823x2128 is 1:1.
        int toolbar = D(132), status = D(62);
        int bottom = ClientSize.Height - status;
        _statusBar.SetBounds(0, bottom, ClientSize.Width, status);
        _health.SetBounds(0, 0, 1, 1);
        _header.SetBounds(0, 0, ClientSize.Width, toolbar);
        _header.BackColor = E1.Toolbar;
        _mark.SetBounds(D(36), D(34), D(64), D(64));
        _mark.BackColor = E1.Toolbar;
        Fixed(_title, D(124), D(20), D(202), D(54));
        Fixed(_subtitle, D(126), D(78), D(120), D(34));

        // Plain-text tabs, then the right-hand buttons.  Padding is
        // the mockup's; a window too narrow for it shrinks padding
        // together, never the words.
        var tabText = _taskButtons.Select(b => Ui.MeasureText(b, b.Text).Width).ToList();
        var rightText = _toolbarButtons.Select(b => Ui.MeasureText(b, b.Text).Width).ToList();
        double pad = 1.0;
        int Needed(double f) => D(330)
            + tabText.Sum(w => w + (int)(D(72) * f)) + D(18) * 3
            + D(36) + rightText.Select((w, i) => w + (int)(D(i == 0 ? 110 : 64) * f)).Sum()
            + D(16) * (_toolbarButtons.Count - 1) + D(36);
        while (pad > 0.30 && Needed(pad) > ClientSize.Width) pad -= 0.05;
        int tx = D(330);
        for (int i = 0; i < _taskButtons.Count; i++)
        {
            var b = _taskButtons[i];
            b.Active = b.Key == CurrentTask();
            int w = tabText[i] + (int)(D(72) * pad);
            b.SetBounds(tx, D(32), w, D(68));
            tx += w + D(18);
        }
        var rightWidths = rightText.Select((w, i) => w + (int)(D(i == 0 ? 110 : 64) * pad)).ToList();
        int rx = ClientSize.Width - D(36) - rightWidths.Sum() - D(16) * (_toolbarButtons.Count - 1);
        for (int i = 0; i < _toolbarButtons.Count; i++)
        {
            _toolbarButtons[i].SetBounds(rx, D(30), rightWidths[i], D(72));
            rx += rightWidths[i] + D(16);
        }
        _headerButtons.SetBounds(0, 0, 1, 1);

        int panel = Math.Min(D(900), Math.Max(D(620), ClientSize.Width * 55 / 100));
        _leftScroll.BackColor = Theme.Panel;
        _composer.BackColor = Theme.Panel;
        foreach (var sub in new[] { _advanced, _maskPanel, _upscalePanel, _backgroundPanel, _logoPanel })
            sub.BackColor = Theme.Panel;
        _right.BackColor = Theme.Bg;
        _leftScroll.SetBounds(0, toolbar, panel, Math.Max(D(200), bottom - toolbar));
        _right.SetBounds(panel, toolbar, Math.Max(D(300), ClientSize.Width - panel),
            Math.Max(D(200), bottom - toolbar));
        LayoutComposer();
        if (_dragOver)
        {
            _dragOverlay.Font = DF(32, bold: true);
            _dragOverlay.SetBounds(D(36), toolbar + D(24), ClientSize.Width - D(72), D(120));
            _dragOverlay.BringToFront();
        }
        LayoutRight();
        _statusBar.Invalidate();
        Ui.RepaintHosts(this, _header);
    }

    /// A label in exactly the slot the layout gave it (see
    /// ResponsiveLabel.HandSized): section and field labels must
    /// never grow over the control underneath.
    private static void Fixed(Label label, int x, int y, int width, int height)
    {
        if (label is ResponsiveLabel r) r.HandSized = true;
        label.SetBounds(x, y, width, height);
    }

    private static int FitLabel(Label label, int width, int x, int y)
    {
        label.Width = width;
        int height = Ui.MeasureHeight(label, label.Text, width);
        label.SetBounds(x, y, width, height);
        return height;
    }

    private string CurrentTask() => NativeTasks.TaskForAction(EffectiveAction());
    private string CurrentEditMode() => NativeTasks.EditModeForAction(EffectiveAction());

    /// The one immediate status, under Generate.  A working route
    /// gets its first line and a missing image the mockup's own
    /// words; a real problem (a missing model included) or a refused
    /// route is said whole here, wrapped -- removing the old route
    /// bar must never bury the reason Generate will not run below
    /// the scroll fold.
    private string GenerateHint()
    {
        if (_running) return "Working — progress is in Results";
        if (_routeKind == NativeNoteKind.Error && _routeText != "") return _routeText;
        string task = CurrentTask();
        if (task != "create" && task != "auto" && _input == null && _batch.Count == 0)
            return "Add an image to generate";
        if (_routeError != null && _routeText != "") return _routeText;
        return _routeText.Split('\r', '\n')[0] is { Length: > 0 } line
            ? line : "Ready when you are";
    }

    /// Technical detail, one fact per line: the middot chains the
    /// backend and the size logic hand over ("16gb profile · ComfyUI
    /// http://… · Klein model flux-…") read as words running together
    /// in a panel column, so the panel shows them stacked instead.
    /// Display only; the strings themselves are unchanged.
    private static string DetailLines(string text) =>
        string.Join("\r\n", text.Split('·').Select(p => p.Trim()).Where(p => p != ""));

    /// The prompt box has one slot per task and Edit mode
    /// (NativeTasks.PromptKey).  Every switch saves the words that
    /// are showing first and then shows the destination's own --
    /// blank when it has none, the background prefill for a blank
    /// wallpaper -- so the wallpaper prefill can never leak into
    /// Cut out a logo and typed logo instructions are still there
    /// after a trip to Whole image and back.
    private void RememberPrompt() =>
        _taskPrompts[NativeTasks.PromptKey(CurrentTask(), CurrentEditMode())] = _prompt.Text;

    private void RestorePrompt(string task, string? editMode = null)
    {
        string slot = NativeTasks.PromptKey(task, editMode);
        string text = _taskPrompts.TryGetValue(slot, out var remembered) ? remembered : "";
        // Start with an empty prompt (2.2.5) is a promise for the
        // whole session (2.2.7): for that user the wallpaper
        // prefill never fires in-session either, so a size or task
        // switch cannot refill a box he cleared -- or never
        // filled.  With the choice off, the prefill is exactly
        // the designed behaviour it always was.
        _prompt.Text = task == "wallpaper" && !_startWithEmptyPrompt
            ? NativeTasks.PrefillWallpaperPrompt(text) : text;
        _promptOpen = task != "wallpaper";
    }

    private async Task SelectTaskAsync(string task)
    {
        _modelGuidanceEngaged = true;
        string previous = CurrentTask();
        RememberPrompt();
        if (task != previous)
        {
            _tool = null;
            _action = task switch
            {
                "wallpaper" => "extend",
                "create" => "create",
                "upscale" => "edit",
                _ => "edit",
            };
            if (task == "upscale") { _tool = "upscale"; ApplyUpscaleDefault(); }
        }
        // Picking the task already showing keeps its mode: tapping
        // Edit image again is not a request to leave Cut out a logo.
        RestorePrompt(task, CurrentEditMode());
        _promptOpen = task != "wallpaper";
        _moreSizesOpen = false;
        string selected = SelectedKey(_output) ?? "auto";
        if (task != previous && task == "create" && selected is "auto" or "original")
            selected = "square";
        if (task != previous && task == "wallpaper" && selected is "auto" or "original"
            or "square" or "landscape" or "portrait")
            selected = "iphone";
        FillOutputs(selected);
        UpdateToolUi(); ScheduleBatchSave();
        await RefreshRouteAsync();
    }

    // Reentrancy-guarded like LayoutAll, and it must be: this pass
    // hides every task control and re-shows the chosen task's, and
    // WinForms propagates VisibleChanged to a row's buttons when the
    // row itself is shown -- so Place(_dropButtons) fired the row's
    // ChildChanged, which asked for LayoutComposer, which hid and
    // re-showed the row again, until the stack overflowed on Load
    // (proven 2026-12-14 with a captured stack: LayoutComposer ->
    // Place -> SetVisibleCore -> ButtonBase.OnVisibleChanged ->
    // RowPanel.ChildChanged -> LayoutComposer).  LayoutAll's own
    // guard could not stop it, because the row calls this method
    // directly.  A request that arrives mid-pass needs no second
    // pass: the running one is already reading current state.
    private int ComposerWidth() => Math.Max(D(420), _leftScroll.Width - D(96));

    /// Everything in the composer whose change can move another
    /// control, and nothing else.  A route refresh after a letter of
    /// prompt usually changes only words inside a note of the same
    /// height, so it must not relayout at all (panhead2016, 2026-12-14:
    /// "every letter, it would jump to the 'advanced' button" -- the
    /// unconditional relayout behind that is in LayoutComposerCore).
    /// The prompt text itself is in here only as the one bit that has
    /// geometry: whether "Default prompt" shows under it.
    /// Structural changes (a task, an image, Advanced, a resize) call
    /// LayoutComposer directly and never depend on this gate.
    private string ComposerGeometry()
    {
        int width = ComposerWidth();
        string task = CurrentTask();
        int H(Label label) => label.Text == "" ? 0 : Ui.MeasureHeight(label, label.Text, width);
        return string.Join("|", ClientSize.Width, ClientSize.Height,
            _leftScroll.Width, _leftScroll.Height, DeviceDpi, task, CurrentEditMode(),
            NativeJson.Str(_route, "route") ?? EffectiveAction(), _route == null,
            _promptOpen, DesignScale.ToString("0.0000"), SelectedKey(_output), SelectedKey(_model),
            _upscaleScale, _upscaleModel,
            _backgroundMethod, _trimLogo.Checked,
            _input != null, _batch.Count, _mask != null,
            H(_maskState), _clearInput.Visible, _clearInput.Text,
            task == "wallpaper" && _prompt.Text != NativeTasks.BackgroundPrompt,
            EditModelContext(), SelectedKey(_editModel), _routeErrorKind,
            _running, _routeError == null, _routeKind,
            Ui.MeasureHeight(_hint, GenerateHint(), width),
            H(_routeNote), H(_routeDetail), H(_sizeDetail), H(_modelNote),
            H(_modelFixed), H(_editModelNote), H(_logoCaption));
    }

    private void LayoutComposerIfGeometryChanged()
    {
        if (ComposerGeometry() != _composerGeometry) LayoutComposer();
    }

    private bool _layingOutComposer;
    private void LayoutComposer()
    {
        if (_layingOutComposer || _taskButtons.Count == 0) return;
        _layingOutComposer = true;
        try { LayoutComposerCore(); }
        finally { _layingOutComposer = false; }
    }

    private void LayoutComposerCore()
    {
        int scrollY = _leftScroll.ScrollY;
        // Who has the keyboard, and a text box's exact caret and
        // selection, so this pass can prove it gave them back.  Nothing
        // is hidden up front: the pass records what it placed and hides
        // only what it did not, at the end (the 2026-12-14 focus
        // cascade is why -- hiding the focused prompt handed focus on
        // and on until it stopped at a button).
        Control? focused = this;
        while (focused is ContainerControl container && container.ActiveControl != null)
            focused = container.ActiveControl;
        if (focused == this) focused = null;
        var caret = focused is TextBox box ? (box.SelectionStart, box.SelectionLength) : ((int, int)?)null;
        var placed = new HashSet<Control>();
        _leftScroll.ScrollTo(0);
        // E1 panel: 48 design px of air each side of a 900 panel, first
        // section 44 under the toolbar (176 in the mockup).  The
        // scrollbar lives inside the right margin, so the column keeps
        // the mockup's 804 width at 3823x2128.
        int x = D(48);
        int width = Math.Max(D(420), _leftScroll.Width - D(48) - Math.Max(D(48), SystemInformation.VerticalScrollBarWidth + D(10)));
        int y = D(44);
        string task = CurrentTask();
        string editMode = CurrentEditMode();
        string kind = NativeJson.Str(_route, "route") ?? EffectiveAction();

        void Put(Control c, int cx, int cy, int cw, int ch)
        { placed.Add(c); c.Visible = true; c.SetBounds(cx, cy, cw, ch); }
        void SectionRow(Label l)
        {
            l.Text = l.Text.ToUpperInvariant();
            placed.Add(l); l.Visible = true; Fixed(l, x, y, width, D(34));
            y += D(46);
        }
        int Wrapped(Label l, int gapDesign)
        {
            placed.Add(l); l.Visible = true;
            int h = FitLabel(l, width, x, y); y += h + D(gapDesign); return h;
        }

        foreach (var b in _taskButtons) b.Active = b.Key == task;
        foreach (var b in _editModeButtons) b.Active = b.Key == editMode;
        foreach (var b in _sizeButtons) b.Active = b.Key == SelectedKey(_output);
        var taskControls = new List<Control> { _imageLabel, _drop, _dropButtons, _promptLabel,
            _promptHost, _promptCard, _useBackgroundPrompt, _maskPanel, _upscalePanel,
            _backgroundPanel, _logoPanel, _outputLabel, _otherSizesLabel, _moreSizes, _output,
            _optionsLabel, _attemptsLabel, _seedLabel, _resolutionLabel, _modelLabel,
            _editModelLabel, _attempts, _seed, _resolution, _model, _editModel, _modelFixed,
            _advanced };
        taskControls.AddRange(_editModeButtons);
        taskControls.AddRange(_sizeButtons);
        taskControls.Add(_placementLabel);
        taskControls.Add(_placementNote);
        taskControls.AddRange(_placementButtons);
        // Every control this pass can place belongs in this list:
        // the sweep at the end hides whatever the pass did not
        // place, so a control missing here keeps the bounds and
        // visibility of the last pass that placed it.  The engine
        // label and tiles were missing until 2.2.6 -- they are only
        // placed on Wallpaper (and Auto-extend), so on every other
        // task they stayed visible at their Wallpaper position,
        // painted over the Options fields and the Generate button
        // (panhead2016's Edit > Paint an area screenshot, 2026-12-20:
        // the MOSS tile across Generate).  The image row's buttons
        // were missing the same way: Image() places them, Create
        // never calls Image().  PaintOverlap226Tests pins the whole
        // class: placed by this pass => in this list.
        taskControls.Add(_engineLabel);
        taskControls.AddRange(_engineButtons);
        taskControls.AddRange(new Control[]
            { _pickButton, _folderButton, _pasteButton, _clearInput });
        _actionLabel.Visible = false;
        _advancedToggle.Visible = false;
        _dropButtons.Visible = false;

        void Image()
        {
            _imageLabel.Text = _batch.Count > 0 ? $"Your images  ·  {_batch.Count} photos" : "Your image";
            SectionRow(_imageLabel);
            Put(_drop, x, y, width, D(238));
            y += D(238 + 18);
            int bw = (width - D(32)) / 3;
            var three = new[] { _pickButton, _folderButton, _pasteButton };
            for (int i = 0; i < 3; i++)
            {
                if (three[i].Parent != _composer) _composer.Controls.Add(three[i]);
                Put(three[i], x + i * (bw + D(16)), y, bw, D(68));
            }
            y += D(68);
            if (_input != null || _batch.Count > 0)
            {
                if (_clearInput.Parent != _composer) _composer.Controls.Add(_clearInput);
                y += D(14);
                Put(_clearInput, x, y, bw, D(58));
                y += D(58);
            }
            else _clearInput.Visible = false;
            y += D(42);
        }

        void Chips(IEnumerable<string> keys)
        {
            int cx = x;
            bool any = false;
            foreach (var key in keys)
            {
                var b = _sizeButtons.FirstOrDefault(v => v.Key == key);
                if (b == null) continue;
                b.Font = DF(26, semibold: true);
                b.Detail = "";
                int cw = Math.Min(width, Ui.MeasureText(b, b.Text).Width + D(48));
                if (cx > x && cx + cw > x + width) { cx = x; y += D(72); }
                Put(b, cx, y, cw, D(58));
                cx += cw + D(14);
                any = true;
            }
            if (any) y += D(58);
        }

        void Sizes()
        {
            _outputLabel.Text = "Size";
            SectionRow(_outputLabel);
            string[] cards = task == "create"
                ? new[] { "square", "landscape", "portrait", "iphone", "ipad", "ultrawide", "mac" }
                : new[] { "iphone", "ipad", "ultrawide", "mac" };
            int bw = (width - D(16)) / 2;
            for (int i = 0; i < cards.Length; i++)
            {
                var b = _sizeButtons.First(v => v.Key == cards[i]);
                b.Font = DF(30, semibold: true);
                b.Detail = cards[i] switch
                {
                    "iphone" => "1320 × 2860", "ipad" => "1320 × 1760",
                    "ultrawide" => "3754 × 1056", "mac" => "3024 × 1964",
                    "square" => "1 : 1", "landscape" => "16 : 9",
                    "portrait" => "2 : 3", _ => "",
                };
                Put(b, x + (i % 2) * (bw + D(16)), y + (i / 2) * D(112), bw, D(96));
            }
            y += ((cards.Length + 1) / 2) * D(112) + D(8);
            // Every other size this task really offers, as chips, all
            // visible -- no More sizes drawer.  Wallpaper's backend
            // refuses Original and the shapes, so they are not faked
            // here; Create and Auto show what they accept.
            placed.Add(_otherSizesLabel); _otherSizesLabel.Visible = true;
            Fixed(_otherSizesLabel, x, y, width, D(34));
            y += D(46);
            Chips(task == "auto"
                ? new[] { "3840", "2560", "1920", "original", "square", "landscape", "portrait", "auto" }
                : new[] { "3840", "2560", "1920", "auto" });
            y += D(42);
        }

        // Placement shows only where it can change anything: a
        // vertical primary size (iPhone/iPad), or a wallpaper run
        // whose Also make list includes one -- it then applies to
        // the vertical sizes in the run and leaves the rest alone.
        bool PlacementApplies()
        {
            if (task == "wallpaper")
                return NativePlacement.IsVertical(SelectedKey(_output))
                    || _alsoMake.Any(kv => kv.Value.Checked
                        && NativePlacement.IsVertical(kv.Key));
            return task == "auto" && kind == "extend"
                && NativePlacement.IsVertical(SelectedKey(_output));
        }

        void PlacementSection()
        {
            if (!PlacementApplies()) return;
            _placementLabel.Text = "Placement";
            SectionRow(_placementLabel);
            int bw = (width - D(16)) / 2;
            for (int i = 0; i < _placementButtons.Count; i++)
            {
                var b = _placementButtons[i];
                b.Active = b.Key == _placement;
                b.Font = DF(30, semibold: true);
                Put(b, x + (i % 2) * (bw + D(16)), y + (i / 2) * D(112), bw, D(96));
            }
            y += ((_placementButtons.Count + 1) / 2) * D(112) + D(8);
            _placementNote.Text = _placement == NativePlacement.Large
                ? "The photo is scaled up to fill about 65% of the frame height; "
                  + "what falls outside the sides is trimmed. Drag the photo in the "
                  + "preview sideways to choose the part that is kept. A photo too "
                  + "narrow to fill the width this way is placed whole instead."
                : "The whole photo stays in the frame and PanGen generates the "
                  + "space around it.";
            Wrapped(_placementNote, 42);
        }

        void Prompt()
        {
            _promptLabel.Text = task switch
            {
                "wallpaper" => "Background prompt",
                "create" => "Describe the image",
                "auto" => "What would you like?",
                _ when editMode == "mask_edit" => "Painted area prompt",
                _ when editMode == "logo" => "Extra instructions (optional)",
                _ => "What should change?",
            };
            _prompt.PlaceholderText = task switch
            {
                "create" => "A retro pinball logo, an empty dock at dusk, anything you can describe…",
                "edit" when editMode == "mask_edit" => "Clean wooden boards, matching the light…",
                "edit" when editMode == "logo" => "Leave blank, or add anything specific…",
                "edit" => "Remove the logo and keep everything else…",
                "auto" => "Describe an edit, a wallpaper, or a new image…",
                _ => "Describe the scene around your photo…",
            };
            SectionRow(_promptLabel);
            bool isDefault = task == "wallpaper" && _prompt.Text == NativeTasks.BackgroundPrompt;
            // An empty box is named for what happens next (2.2.5),
            // never that it is prompt-less: on Wallpaper with auto-
            // describe on, the captioner writes the prompt then.
            _promptName.Text = isDefault ? "Default"
                : string.IsNullOrWhiteSpace(_prompt.Text)
                    ? NativeTasks.EmptyPromptName(task == "wallpaper" && _autoDescribe)
                    : "Your prompt";
            // Open, the words are in the box below and nowhere else:
            // the card used to repeat the prompt right above itself.
            _promptSub.Text = _promptOpen ? "Editing below"
                : isDefault ? "Training prompt"
                : string.IsNullOrWhiteSpace(_prompt.Text) ? "Edit… to write one"
                : NativeText.ShortPrompt(_prompt.Text);
            _promptEdit.Text = _promptOpen ? "Done" : "Edit…";
            Put(_promptCard, x, y, width, D(96));
            _promptName.SetBounds(D(30), D(12), Math.Max(D(120), width - D(380)), D(40));
            _promptSub.SetBounds(D(30), D(52), Math.Max(D(120), width - D(380)), D(34));
            _promptSaved.SetBounds(width - D(330), D(18), D(134), D(60));
            _promptEdit.SetBounds(width - D(180), D(18), D(156), D(60));
            y += D(96);
            if (_promptOpen)
            {
                y += D(16);
                Put(_promptHost, x, y, width, D(task == "create" ? 250 : 230));
                y += D(task == "create" ? 250 : 230);
                if (task == "wallpaper" && !isDefault)
                {
                    y += D(14);
                    int bw = Math.Min(width, Ui.MeasureText(_useBackgroundPrompt, _useBackgroundPrompt.Text).Width + D(56));
                    Put(_useBackgroundPrompt, x, y, bw, D(60));
                    y += D(60);
                }
            }
            y += D(42);
        }

        int PillGrid(List<PanChoiceButton> pills, string activeKey, int py, int panelWidth)
        {
            int bw = (panelWidth - D(16)) / 2;
            for (int i = 0; i < pills.Count; i++)
            {
                pills[i].Active = pills[i].Key == activeKey;
                pills[i].Visible = true;
                pills[i].SetBounds((i % 2) * (bw + D(16)), py + (i / 2) * D(104), bw, D(88));
            }
            return py + ((pills.Count + 1) / 2) * D(104) - D(16);
        }

        void Mask()
        {
            if (_input == null) return;
            var (paint, clear) = ((Button, Button))_maskPanel.Tag!;
            int bw = (width - D(16)) / 2;
            paint.SetBounds(0, 0, bw, D(68));
            clear.SetBounds(bw + D(16), 0, bw, D(68));
            int py = D(82);
            py += FitLabel(_maskState, width, 0, py);
            Put(_maskPanel, x, y, width, py);
            y += py + D(36);
        }
        void Background()
        {
            var caption = _backgroundPanel.Controls.OfType<Label>().First(l => (string?)l.Tag == "caption");
            int py = FitLabel(caption, width, 0, 0) + D(18);
            py = PillGrid(_backgroundButtons, _backgroundMethod, py, width);
            Put(_backgroundPanel, x, y, width, py);
            y += py + D(36);
        }
        void Logo()
        {
            _trimLogo.Width = width;
            ((ResponsiveCheckBox)_trimLogo).FitHeight();
            _trimLogo.SetBounds(0, 0, width, _trimLogo.Height);
            string stage1 = NativeEditModel.Short(NativeEditModel.Effective(
                _logoModelPick, _editModels, "logo"));
            _logoCaption.Text = stage1 == "Qwen"
                ? "Qwen finds the logo in the photo first and isolates it there, then PanGen removes the background and keeps your photo's own pixels for the lettering — the result says when that was not possible; then proofread spelling and colours."
                : $"{stage1} isolates the logo, then PanGen removes the background. {stage1} redraws the whole frame, so proofread spelling and colours.";
            int py = _trimLogo.Height + D(14);
            py += FitLabel(_logoCaption, width, 0, py);
            Put(_logoPanel, x, y, width, py);
            y += py + D(36);
        }
        void Upscale()
        {
            int py = 0;
            var caption = _upscalePanel.Controls.OfType<Label>().First(l => (string?)l.Tag == "caption");
            caption.Text = "TARGET SIZE";
            caption.Font = DF(24, bold: true); caption.ForeColor = E1.Faint;
            Fixed(caption, 0, 0, width, D(34));
            py += D(46);
            py = PillGrid(_upscaleScaleButtons, _upscaleScale, py, width) + D(24);
            bool custom = _upscaleScale == "custom";
            _upscaleWidthLabel.Visible = custom; _upscaleWidth.Visible = custom;
            if (custom)
            {
                Fixed(_upscaleWidthLabel, 0, py, width, D(34));
                var widthHost = Hosted(_upscaleWidth);
                if (widthHost.Parent != _upscalePanel) _upscalePanel.Controls.Add(widthHost);
                widthHost.Visible = true;
                widthHost.SetBounds(0, py + D(40), (width - D(20)) / 2, D(68));
                py += D(132);
            }
            _upscaleModelLabel.Text = "UPSCALE MODEL";
            Fixed(_upscaleModelLabel, 0, py, width, D(34));
            py += D(46);
            py = PillGrid(_upscaleModelButtons, _upscaleModel, py, width);
            Put(_upscalePanel, x, y, width, py);
            y += py + D(36);
        }

        _modelFixed.Text = kind switch
        {
            "mask_edit" => _profile == "16gb" ? "FLUX.1 Fill — Qwen cannot do painted masks" : "FLUX.1 Fill",
            "upscale" => _upscaleModel == "remacri" ? "Remacri 4x · non-commercial" : "RealESRGAN x4plus",
            "background" => _backgroundMethod == "solid" ? "No model — solid flood fill" : "BiRefNet AI cutout",
            _ => "Depends on the route",
        };

        void Options()
        {
            bool generative = kind is "edit" or "create" or "extend" or "mask_edit" or "logo" || _route == null;
            if (!generative && task is "upscale") return;
            if (task == "edit" && editMode == "background") return;
            var fields = new List<(Label Label, Control Field)>();
            if (generative)
            {
                _attemptsLabel.Text = "Attempts";
                fields.Add((_attemptsLabel, _attempts));
                fields.Add((_seedLabel, _seed));
                fields.Add((_resolutionLabel, _resolution));
            }
            // The real model picker, in the open: wallpaper's combo,
            // Edit/Create's combo, or the fixed model named plainly.
            if (task == "wallpaper" || (task == "auto" && kind == "extend"))
            { _modelLabel.Text = "Model"; fields.Add((_modelLabel, _model)); }
            else if (EditModelContext() != null)
            { SyncEditModelPicker(); _editModelLabel.Text = "Model"; fields.Add((_editModelLabel, _editModel)); }
            else if (generative)
            { _modelLabel.Text = "Model"; fields.Add((_modelLabel, _modelFixed)); }
            if (fields.Count == 0) return;
            _optionsLabel.Text = "Options";
            SectionRow(_optionsLabel);
            if (task == "wallpaper" || (task == "auto" && kind == "extend"))
            {
                // The engine pills sit directly under Options,
                // above the Model field they filter (2.1.0).
                _engineLabel.Text = "Engine";
                _engineLabel.Font = DF(25, semibold: true);
                _engineLabel.ForeColor = Theme.Muted;
                placed.Add(_engineLabel); _engineLabel.Visible = true;
                Fixed(_engineLabel, x, y, width, D(34));
                y += D(40);
                int ebw = (width - D(16)) / 2;
                for (int i = 0; i < _engineButtons.Count; i++)
                {
                    var b = _engineButtons[i];
                    b.Active = b.Key == _engine;
                    b.Font = DF(30, semibold: true);
                    Put(b, x + (i % 2) * (ebw + D(16)), y + (i / 2) * D(112), ebw, D(96));
                }
                y += ((_engineButtons.Count + 1) / 2) * D(112) + D(8);
            }
            var columns = LayoutLogic.TwoColumns(width, D(20));
            for (int i = 0; i < fields.Count; i++)
            {
                var column = i % 2 == 0 ? columns.Left : columns.Right;
                int half = column.W, fx = x + column.X;
                int fy = y + (i / 2) * D(132);
                var fieldControl = Hosted(fields[i].Field);
                if (fieldControl.Parent != _composer) _composer.Controls.Add(fieldControl);
                if (fields[i].Label.Parent != _composer) _composer.Controls.Add(fields[i].Label);
                placed.Add(fields[i].Label); fields[i].Label.Visible = true;
                Fixed(fields[i].Label, fx, fy, half, D(34));
                if (fields[i].Field is Label fixedLabel)
                {
                    fixedLabel.Font = DF(25, semibold: true);
                    fixedLabel.ForeColor = Theme.Text;
                    Put(fixedLabel, fx, fy + D(40), half, D(68));
                }
                else Put(fieldControl, fx, fy + D(40), half, D(68));
            }
            y += ((fields.Count + 1) / 2) * D(132) - D(24);
            y += D(36);
        }

        switch (task)
        {
            case "wallpaper":
                Image(); Sizes(); PlacementSection(); Prompt(); Options();
                break;
            case "create":
                Prompt(); Sizes(); Options();
                if (_input != null || _batch.Count > 0)
                {
                    _imageLabel.Text = _batch.Count > 0
                        ? "Create does not use the queued images"
                        : "Create does not use the current image";
                    _imageLabel.Font = DF(25, semibold: true);
                    Wrapped(_imageLabel, 16);
                    _imageLabel.Font = DF(24, bold: true);
                    if (_clearInput.Parent != _composer) _composer.Controls.Add(_clearInput);
                    Put(_clearInput, x, y, (width - D(32)) / 3, D(58));
                    y += D(58 + 36);
                }
                break;
            case "upscale":
                Image(); Upscale();
                break;
            case "auto":
                Image(); Prompt(); Sizes(); PlacementSection(); Options();
                break;
            default: // Edit: modes as 2x2 cards in the same shell
                Image();
                int bw = (width - D(16)) / 2;
                for (int i = 0; i < _editModeButtons.Count; i++)
                    Put(_editModeButtons[i], x + (i % 2) * (bw + D(16)),
                        y + (i / 2) * D(112), bw, D(96));
                y += D(224 + 18);
                if (editMode == "mask_edit") { Mask(); Prompt(); }
                else if (editMode == "background") Background();
                else if (editMode == "logo") { Prompt(); Logo(); }
                else Prompt();
                Options();
                break;
        }

        // Big amber Generate directly under Options, small hint
        // under it -- the approved mockup's exact block, with no
        // card and no leftover gap.  The Model dropdown in Options
        // is the only model choice.  Cancel/pause join under
        // Generate while a job runs.
        Put(_go, x, y, width, D(104));
        y += D(104);
        _hint.Text = GenerateHint();
        _hint.ForeColor = !_running && _routeKind == NativeNoteKind.Error
            ? NativeUi.Bad : Theme.Muted;
        int hintHeight = Math.Max(D(36), Ui.MeasureHeight(_hint, _hint.Text, width));
        Put(_hint, x, y + D(10), width, hintHeight);
        y += D(10) + hintHeight + D(12);
        foreach (var b in new[] { _cancel, _pauseButton, _cancelAllButton })
            if (b.Visible) { Put(b, x, y, width, D(68)); y += D(84); }

        // Everything else, in the open below Generate -- ADVANCED
        // (steps, guidance, checks, also-make, Auto) and TECHNICAL
        // DETAIL (route, size, model, backend).  No drawer: the
        // panel simply scrolls to it.  It never starts in a sliver
        // at the bottom of the window, though: at the mockup's
        // 3823x2128 the Wallpaper panel ends cleanly under the hint,
        // and a section that cannot show its header and a first
        // readable block starts just below the fold instead of
        // leaving a half-clipped sentence there (E1 QA, 2026-12-16).
        // A short task with real room (Upscale) shows it in place.
        y += D(48);
        int viewport = _leftScroll.ClientSize.Height;
        if (viewport > 0 && y < viewport && viewport - y < D(420))
            y = viewport + D(48);
        int extra = LayoutAdvanced(width);
        if (extra > 0) { Put(_advanced, x, y, width, extra); y += extra; }

        foreach (var c in taskControls)
            if (!placed.Contains(c) && !(_fieldHosts.TryGetValue(c, out var h) && placed.Contains(h)))
            {
                c.Visible = false;
                if (_fieldHosts.TryGetValue(c, out var host)) host.Visible = false;
            }
            else c.Visible = true;
        _composer.SetBounds(0, 0, _leftScroll.Width - SystemInformation.VerticalScrollBarWidth, y + D(48));
        _leftScroll.SetContentHeight(y + D(48));
        _leftScroll.SyncScrollbars(scrollY);
        if (focused is { Visible: true, IsDisposed: false })
        {
            if (!focused.Focused) focused.Focus();
            if (focused is TextBox text && caret is { } c
                && (text.SelectionStart, text.SelectionLength) != c)
                text.Select(Math.Clamp(c.Item1, 0, text.TextLength),
                    Math.Clamp(c.Item2, 0, Math.Max(0, text.TextLength - c.Item1)));
            _leftScroll.ScrollTo(scrollY);
        }
        _composerGeometry = ComposerGeometry();
        // A control this pass just added to the composer joins the
        // running lock (or not) with the rest of the settings.
        ApplyRunningLock();
        Ui.RepaintHosts(_leftScroll, _composer, _maskPanel, _upscalePanel, _backgroundPanel, _logoPanel, _advanced);
    }

    private readonly List<(Label Label, Control Field, int Column, int Columns)> _advancedFields = new();
    private Label _advancedNote = null!;
    private Label _alsoMakeLabel = null!;
    private Label _alsoMakeNote = null!;
    private Button _trioButton = null!;
    private Label _advancedLabel = null!;
    private Label _technicalLabel = null!;
    private Label _routeCaption = null!;
    private Label _sizeCaption = null!;
    private Label _modelCaption = null!;
    private Label _backendCaption = null!;

    private void BuildAdvanced()
    {
        Label L(string text) => NativeUi.Text(text, 9f, muted: true);
        void Field(string label, Control field, int column, int columns)
        {
            var l = L(label);
            _advanced.Controls.AddRange(new Control[] { l, field });
            _advancedFields.Add((l, field, column, columns));
        }
        Field("Resolution", _resolution, 0, 2);
        Field("Candidates", _attempts, 1, 2);
        Field("Seed (blank = random)", _seed, 0, 3);
        Field("Steps (blank = auto)", _steps, 1, 3);
        Field("FLUX Fill guidance", _guidance, 2, 3);
        _advancedNote = Caption(
            "Auto steps: Qwen wallpaper 25 a stage, FLUX Fill 28, FLUX.2 Klein 9B 4 and Krea 2 8 (both distilled), Full-frame 25, Ideogram 4.6 12, MOSS AnyPaint 8.\r\n\r\n"
            + "Edit steps are fixed and a wallpaper override is ignored there: Qwen Edit 25, Qwen Cut out a logo 40, Klein 4 (distilled).\r\n\r\n"
            + "Guidance 30 is the official FLUX Fill value and does not apply to Qwen or Klein.\r\n\r\n"
            + "Edits have no strength, denoise, negative prompt, or CFG control: the official graphs do not support them meaningfully.");
        _alsoMakeLabel = Section("Also make for each photo");
        _trioButton = NativeUi.Button("iPhone + iPad + Ultrawide");
        _trioButton.Click += async (_, _) => await GenerateTrioAsync();
        _alsoMakeNote = Caption(
            "Extra fixed frames per photo, on top of the output size above.\r\n\r\n"
            + "Extend batches only — an Edit prompt and a background prompt are different things, so Edit batches stay original-size.\r\n\r\n"
            + "Candidates above means candidates per image (per frame, when also-make is on). A fixed seed is offset per photo so a batch does not reuse one seed for every photo.");
        _advancedLabel = Section("ADVANCED");
        _technicalLabel = Section("TECHNICAL DETAIL");
        _routeCaption = NativeUi.Text("Route");
        _sizeCaption = NativeUi.Text("Size and steps");
        _modelCaption = NativeUi.Text("Model");
        _backendCaption = NativeUi.Text("Backend");
        _advanced.Controls.AddRange(new Control[]
            { _modelLabel, _model, _editModelLabel, _editModel, _editModelNote,
              _autoButton, _routeNote, _routeDetail, _sizeDetail, _modelNote, _modelFixed,
              _advancedLabel, _technicalLabel, _routeCaption, _sizeCaption,
              _modelCaption, _backendCaption,
              _advancedNote, _transparent, _ultra7680, _fallback, _alsoMakeLabel, _alsoMakeNote,
              _trioButton });
        foreach (var check in _alsoMake.Values) _advanced.Controls.Add(check);
    }

    /// Below Generate, in the open: ADVANCED holds the controls that
    /// used to hide in a More options drawer (steps, guidance, checks,
    /// also-make, Auto), TECHNICAL DETAIL the route, size, model and
    /// backend words under their own captions, one fact per line.
    /// Same shell as the rest of the panel; the panel scrolls to them.
    private int LayoutAdvanced(int width)
    {
        int y = 0;
        string task = CurrentTask();
        string kind = NativeJson.Str(_route, "route") ?? EffectiveAction();
        bool generative = task != "upscale" && !(task == "edit" && CurrentEditMode() == "background")
            && (kind is "edit" or "create" or "extend" or "mask_edit" or "logo" || _route == null);

        void Header(Label label)
        {
            label.Visible = true;
            Fixed(label, 0, y, width, D(34));
            y += D(46);
        }
        // A caption and its wrapped words, with air after -- never a
        // bare paragraph run up against the next one.  Shown or not
        // is a local bool throughout this pass, never a Visible
        // getter: WinForms answers false for every child while the
        // form itself is still hidden at construction, which left
        // the whole section unplaced (and so hidden for good).
        void Block(Label caption, params (Label Text, bool Show)[] texts)
        {
            caption.Visible = texts.Any(t => t.Show);
            if (!texts.Any(t => t.Show)) return;
            Fixed(caption, 0, y, width, D(34));
            y += D(40);
            foreach (var (text, show) in texts)
                if (show) y += FitLabel(text, width, 0, y) + D(12);
            y += D(16);
        }

        // Steps and FLUX Fill guidance, same field grid as Options.
        var fields = _advancedFields.Where(f =>
            generative && (f.Field == _steps
                || (f.Field == _guidance && kind is "extend" or "mask_edit" or "auto"))).ToList();
        foreach (var (label, field, _, _) in _advancedFields)
            if (field == _steps || field == _guidance)
            {
                label.Visible = field.Visible = fields.Any(f => f.Field == field);
                if (!field.Visible) Hosted(field).Visible = false;
            }
            else label.Visible = false;   // Attempts/Seed/Resolution live in Options now
        var checks = new List<CheckBox>();
        if (kind is "edit" or "create") checks.Add(_transparent);
        if (task == "wallpaper" || kind == "extend") { checks.Add(_ultra7680); checks.Add(_fallback); }
        foreach (var check in new[] { _transparent, _ultra7680, _fallback })
            check.Visible = checks.Contains(check);
        // Also make (2.2.7): a batch OR the one loaded photo.
        // The section used to require a queue, which hid the
        // trio button from the one-photo-at-a-time flow -- the
        // flow it was wanted for.  The frames themselves are
        // owed by the same BatchOutputs list either way (see
        // the single-photo branch of GenerateCoreAsync).
        bool also = (_batch.Count > 0 || _input != null)
            && (task == "wallpaper" || kind == "extend");
        _advancedNote.Visible = generative && _showExplanations;
        // No prompt-routing Auto on Upscale: there is no prompt there
        // to work anything out from, and the backend default is the
        // same whether this button is drawn or not.
        bool showAuto = task is not ("auto" or "upscale");
        _autoButton.Visible = showAuto;

        bool showAdvanced = fields.Count > 0 || generative
            || checks.Count > 0 || also || showAuto;
        _advancedLabel.Visible = showAdvanced;
        if (showAdvanced)
        {
            Header(_advancedLabel);
            if (fields.Count > 0)
            {
                var columns = LayoutLogic.TwoColumns(width, D(20));
                for (int i = 0; i < fields.Count; i++)
                {
                    var column = i % 2 == 0 ? columns.Left : columns.Right;
                    int half = column.W, fx = column.X;
                    Fixed(fields[i].Label, fx, y, half, D(34));
                    var hosted = Hosted(fields[i].Field);
                    if (hosted.Parent != _advanced) _advanced.Controls.Add(hosted);
                    hosted.Visible = true;
                    hosted.SetBounds(fx, y + D(40), half, D(68));
                }
                y += D(132);
            }
            if (generative && _showExplanations)
                y += FitLabel(_advancedNote, width, 0, y) + D(28);
            foreach (var check in checks)
            {
                check.Width = width; ((ResponsiveCheckBox)check).FitHeight();
                check.SetBounds(0, y, width, check.Height);
                y += check.Height + D(18);
            }

            _alsoMakeLabel.Visible = _alsoMakeNote.Visible = also;
            _trioButton.Visible = also;
            foreach (var check in _alsoMake.Values) check.Visible = also;
            if (also)
            {
                y += D(18);
                _alsoMakeLabel.Text = _batch.Count > 0
                    ? "ALSO MAKE FOR EACH PHOTO" : "ALSO MAKE FOR THIS PHOTO";
                Fixed(_alsoMakeLabel, 0, y, width, D(34));
                y += D(50);
                _trioButton.SetBounds(0, y, width, D(68));
                y += D(68) + D(18);
                int cx = 0, rowHeight = 0;
                foreach (var check in _alsoMake.Values)
                {
                    int w = Math.Min(width, TextRenderer.MeasureText(check.Text, check.Font).Width + D(76));
                    if (cx > 0 && cx + w > width) { cx = 0; y += rowHeight + D(8); rowHeight = 0; }
                    check.Width = w; ((ResponsiveCheckBox)check).FitHeight();
                    check.SetBounds(cx, y, w, check.Height);
                    rowHeight = Math.Max(rowHeight, check.Height);
                    cx += w + D(16);
                }
                y += rowHeight + D(16);
                y += FitLabel(_alsoMakeNote, width, 0, y) + D(16);
            }

            if (showAuto)
            {
                y += D(14);
                _autoButton.SetBounds(0, y, width, D(68));
                y += D(68);
            }
        }
        else
        {
            _alsoMakeLabel.Visible = _alsoMakeNote.Visible = false;
            _trioButton.Visible = false;
            foreach (var check in _alsoMake.Values) check.Visible = false;
        }

        // A problem is said once, under Generate, so only a working
        // route is detailed here; the size, model and backend words
        // stay either way.  Nothing is deleted -- it is labelled.
        bool showRoute = _routeError == null
            && _routeKind != NativeNoteKind.Error && _routeNote.Text != "";
        bool showSize = _sizeDetail.Text != "";
        bool showModel = (task == "wallpaper" || kind == "extend") && _modelNote.Text != "";
        bool showEditModel = EditModelContext() != null && _editModelNote.Text != "";
        bool showBackend = _routeDetail.Text != "";
        // Show explanations off (2.2.7): the whole Technical
        // Detail block goes -- header, captions and every text
        // under them -- and the panel reflows over where it
        // stood.  The words themselves are untouched, so turning
        // the choice back on restores the block exactly.
        if (!_showExplanations)
            showRoute = showSize = showModel = showEditModel = showBackend = false;
        _routeNote.Visible = showRoute;
        _sizeDetail.Visible = showSize;
        _modelNote.Visible = showModel;
        _editModelNote.Visible = showEditModel;
        _routeDetail.Visible = showBackend;
        bool showTechnical = showRoute || showSize || showModel || showEditModel || showBackend;
        _technicalLabel.Visible = showTechnical;
        if (showTechnical)
        {
            if (y > 0) y += D(48);
            Header(_technicalLabel);
            Block(_routeCaption, (_routeNote, showRoute));
            Block(_sizeCaption, (_sizeDetail, showSize));
            Block(_modelCaption, (_modelNote, showModel), (_editModelNote, showEditModel));
            Block(_backendCaption, (_routeDetail, showBackend));
            y -= D(16);   // the last block's air is the panel's own bottom pad
        }
        else
            _routeCaption.Visible = _sizeCaption.Visible
                = _modelCaption.Visible = _backendCaption.Visible = false;
        return y;
    }

    private bool _layingOutRight;
    private void LayoutRight()
    {
        // Same reentrancy guard as LayoutComposer: the queue row
        // calls this directly when a child changes, and a visibility
        // toggle inside the pass must not start another pass.
        if (_layingOutRight) return;
        _layingOutRight = true;
        // Real geometry changes only (see RightGeometry): batch the
        // WinForms layout events, place everything once, and repaint
        // host backgrounds -- never the cards or pictures themselves.
        var hosts = new Control[] { _right, _progressPanel, _queuePanel, _resultsScroll, _results };
        _resultsScrollY = _resultsScroll.ScrollY;
        foreach (var host in hosts) host.SuspendLayout();
        try { LayoutRightCore(); }
        finally
        {
            foreach (var host in hosts.Reverse()) host.ResumeLayout(false);
            _layingOutRight = false;
            // ResumeLayout(false) performs no layout, so the scroll
            // area never learned its new content height: six cards,
            // no scrollbar, and a range stuck at whatever it had been
            // (rendered 2026-12-14; panhead2016: "You can't scroll on the
            // right side").  One explicit sync, at the position the
            // pass asked for -- the pass itself cannot set it, because
            // WinForms clamps AutoScrollPosition to the stale range.
            _resultsScroll.SyncScrollbars(_resultsScrollY);
            Ui.RepaintHosts(_resultsScroll, _results);
        }
        // A resize or a fresh restore can leave deferred slots
        // inside the viewport (2.2.4); fill them.  Guarded against
        // reentry, and a no-op while nothing is deferred.
        MaybeMaterializeRestored();
    }

    private void LayoutRightCore()
    {
        // E1 results: 56 design px in from the panel, header 50 under
        // the toolbar (182 in the mockup), big cards in a 36-gap grid.
        int x = D(56);
        int width = Math.Max(D(360), _right.ClientSize.Width - D(56) - Math.Max(D(56), SystemInformation.VerticalScrollBarWidth + D(12)));
        int y = D(50);
        if (_complete.Visible)
        {
            // Above Results, at the mockup's place.  The error/info
            // banner and progress below are separate controls, so a
            // terminal error after a finished image is never hidden
            // behind this one.
            y = D(36);
            _complete.SetBounds(x, y, width, D(86));
            y += D(86 + 30);
        }
        _resultsTitle.Text = "Results";
        Fixed(_resultsTitle, x, y - D(6), width - D(560), D(56));
        Fixed(_resultsSub, x, y + D(54), width - D(560), D(38));
        _deleteAll.SetBounds(x + width - D(260) - D(252), y + D(2), D(236), D(72));
        _favoritesOnly.SetBounds(x + width - D(260), y + D(2), D(260), D(72));
        y += D(122);
        _outputLink.Visible = false;
        _outputFolderLabel.Visible = _outputFolderPath.Visible =
            _outputFolderNote.Visible = _outputFolderButtons.Visible = false;
        if (_banner.Visible)
        {
            _banner.Padding = new Padding(D(24), D(16), D(24), D(16));
            y += FitLabel(_banner, width, x, y) + D(24);
        }

        if (_progressPanel.Visible)
        {
            int py = 0;
            bool batch = _batchHeadline.Text != "";
            _batchHeadline.Visible = _batchBar.Visible = _batchDetail.Visible = batch;
            if (batch)
            {
                py += FitLabel(_batchHeadline, width, 0, py) + D(8);
                _batchBar.SetBounds(0, py, width, D(14)); py += D(24);
                py += FitLabel(_batchDetail, width, 0, py) + D(16);
            }
            bool progress = _progressHeadline.Text != "";
            _progressHeadline.Visible = _progressBar.Visible = _progressDetail.Visible = progress;
            if (progress)
            {
                py += FitLabel(_progressHeadline, width, 0, py) + D(8);
                _progressBar.SetBounds(0, py, width, D(14)); py += D(24);
                py += FitLabel(_progressDetail, width, 0, py) + D(12);
            }
            _status.Visible = _status.Text != "";
            if (_status.Visible) py += FitLabel(_status, width, 0, py) + D(8);
            _progressPanel.BackColor = Theme.Bg;
            _progressPanel.SetBounds(x, y, width, py);
            y += py + D(20);
        }

        if (_queuePanel.Visible)
        {
            int height = Math.Clamp(_right.ClientSize.Height * 38 / 100, D(420), D(760));
            _queuePanel.BackColor = Theme.Bg;
            _queuePanel.SetBounds(x, y, width, height);
            int qy = FitLabel(_queueTitle, width, 0, 0) + D(8);
            int buttons = _queueButtons.LayoutAt(width);
            _queueButtons.SetBounds(0, qy, width, buttons); qy += buttons + D(8);
            qy += FitLabel(_queueNote, width, 0, qy) + D(8);
            _queue.RowTemplate.Height = D(96);
            foreach (DataGridViewRow row in _queue.Rows) row.Height = D(96);
            if (_queue.Columns.Count > 0) _queue.Columns[0].Width = D(140);
            _queue.SetBounds(0, qy, width, Math.Max(D(120), height - qy));
            y += height + D(24);
        }

        // The scrollbar lives in the right margin, like the panel's.
        _resultsScroll.BackColor = Theme.Bg;
        _results.BackColor = Theme.Bg;
        _resultsScroll.SetBounds(x, y, _right.ClientSize.Width - x, Math.Max(D(160), _right.ClientSize.Height - y));
        int content = width;
        // Deferred restored cards hold real slots below the built
        // ones (2.2.4); under the favorites filter only the
        // favorite ones would ever show, so only they hold slots.
        int pendingSlots = _favoritesOnly.On
            ? _pendingRestored.Count(p => p.Favorite)
            : _pendingRestored.Count;
        string resultsKey = $"{content}|{DesignScale:0.0000}|{_results.Controls.Count}|{_resultsEmpty.Visible}|{string.Join(",", _results.Controls.Cast<Control>().Select(c => c.Visible ? 1 : 0))}|p{pendingSlots}";
        if (resultsKey != _resultsLayoutKey)
        {
            int scrollY = _resultsScroll.ScrollY;
            _resultsScroll.ScrollTo(0);
            int ry = 0;
            int cols = Math.Clamp((int)Math.Round(content / (double)D(940)), 1, 5);
            int gap = D(36);
            int tileW = (content - (cols - 1) * gap) / cols;
            int col = 0, rowH = 0, rowY = 0;
            void FlushRow() { if (col > 0) { ry = rowY + rowH + gap; col = 0; rowH = 0; } }
            foreach (Control card in _results.Controls)
            {
                if (!card.Visible) continue;
                if (card is NativeCard or PanProgressTile)
                {
                    card.Width = tileW;
                    if (card is NativeCard nc) LayoutCard(nc); else card.Height = D(797);
                    if (col == 0) rowY = ry;
                    card.SetBounds(col * (tileW + gap), rowY, tileW, card.Height);
                    rowH = Math.Max(rowH, card.Height);
                    if (++col >= cols) FlushRow();
                }
                else
                {
                    FlushRow();
                    card.Width = content;
                    if (card is Label l)
                    {
                        l.Font = DF(25);
                        if (card is ResponsiveLabel r) r.FitHeight();
                        else l.Height = Ui.MeasureHeight(l, l.Text, content);
                    }
                    card.SetBounds(0, ry, content, card.Height);
                    ry += card.Height + D(24);
                }
            }
            // The deferred slots step through the same grid
            // (2.2.4), so the pane's height -- and its scrollbar --
            // is the full restored length from the first frame,
            // before those cards exist.
            for (int p = 0; p < pendingSlots; p++)
            {
                if (col == 0) rowY = ry;
                rowH = Math.Max(rowH, D(797));
                if (++col >= cols) FlushRow();
            }
            FlushRow();
            ry += D(40);
            _results.SetBounds(0, 0, content, ry);
            _resultsScroll.SetContentHeight(ry);
            _resultsScrollY = LayoutLogic.ClampScroll(scrollY, ry, _resultsScroll.ClientSize.Height);
            _resultsLayoutKey = resultsKey;
        }
        else
            _resultsScrollY = LayoutLogic.ClampScroll(
                _resultsScroll.ScrollY, _results.Height, _resultsScroll.ClientSize.Height);
        _rightGeometry = RightGeometry();
        Ui.RepaintHosts(_right, _progressPanel, _queuePanel, _resultsScroll, _results);
    }

    /// F1b result tile, 797 design px tall: picture well, title,
    /// dimensions, then the five main buttons and ··· in two rows --
    /// Upscale / Before/after / Open folder, then Save a copy / Use
    /// as next input / ···.  A tile with no before picture simply has
    /// five buttons and the rows reflow (Upscale / Open folder / Save
    /// a copy, then Use as next input / ···): no dead grey button, no
    /// gap.  ··· is the mockup's narrow 0.45-weight button.
    private void LayoutCard(Control card)
    {
        if (card is not NativeCard nc) return;
        nc.Height = D(797);
        nc.Padding = Padding.Empty;
        int pad = D(20);
        int ih = nc.Height - D(300);
        var buttons = new List<Control>();
        foreach (Control c in nc.Controls)
        {
            switch (c.Name)
            {
                case "e1-picture":
                    c.Visible = true;
                    c.BackColor = E1.PictureWell;
                    if (c is NativeImagePreview pic) { pic.IsNew = nc.IsNew; pic.Favorite = nc.Favorite; }
                    c.SetBounds(pad, pad, Math.Max(1, nc.Width - pad * 2), ih);
                    break;
                case "e1-title":
                    c.Visible = true; c.Font = DF(29, semibold: true); c.ForeColor = Theme.Text;
                    c.SetBounds(D(28), pad + ih + D(18), Math.Max(1, nc.Width - D(56)), D(42));
                    break;
                case "e1-meta":
                    c.Visible = true; c.Font = DF(25); c.ForeColor = Theme.Muted;
                    c.SetBounds(D(28), pad + ih + D(62), Math.Max(1, nc.Width - D(56)), D(38));
                    break;
                default:
                    if (c.Name.StartsWith("tile-")) buttons.Add(c);
                    else c.Visible = false;
                    break;
            }
        }
        buttons.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        int y = pad + ih + D(22 + 102);
        for (int start = 0; start < buttons.Count; start += 3)
        {
            var row = buttons.Skip(start).Take(3).ToList();
            int gap = D(14);
            double total = row.Sum(b => b.Text == "···" ? 0.45 : 1.0);
            int avail = nc.Width - D(56) - gap * (row.Count - 1);
            int bx = D(28);
            foreach (var b in row)
            {
                int bw = (int)Math.Round(avail * (b.Text == "···" ? 0.45 : 1.0) / total);
                b.Visible = true;
                b.Font = DF(25, semibold: true);
                b.SetBounds(bx, y, bw, D(62));
                bx += bw + gap;
            }
            y += D(62 + 14);
        }
    }

    // ---- backend state ----------------------------------------------------

    private async Task InitialiseAsync()
    {
        try
        {
            var health = await _api.GetAsync("/health");
            _backendFailed = false;
            ApplyOutputFolder(await _api.GetOptionalAsync("/output-folder"));
            _profile = NativeJson.Str(health, "profile") ?? "16gb";
            _models = NativeJson.Arr(health, "wallpaper_models") ?? new JsonArray();
            _editModels = NativeEditModel.Rows(health);
            // Preset/create-plan sizes from /ui-info; mirrored constants
            // only if an older backend is still running (see NativeUiInfo).
            _info = NativeUiInfo.FromJson(await _api.GetOptionalAsync("/ui-info"))
                ?? NativeUiInfo.Mirrored(_profile);
            _info.Profile = _profile;
            if (_editModels.Count == 0)
                _editModels = _info.EditModels;
            string? rememberedModel = NativeJson.Str(_restored?.Settings, "model");
            string? initialModel = NativeModels.InitialPreferred(
                _models.OfType<JsonObject>(), rememberedModel,
                NativeJson.Str(health, "default_wallpaper_model"),
                _trainingPromptDefaultMigrated,
                out _trainingPromptDefaultMigrated);
            FillModels(initialModel,
                NativeJson.Str(health, "default_wallpaper_model"));
            SaveUiState();   // the one-time marker lands with the pick
            var modes = NativeJson.Obj(health, "installed_modes");
            _health.Text = "Ready"; _statusBar.Invalidate();
            _healthDetail = "Profile: "
                + _profile.Replace("gb", " GB", StringComparison.OrdinalIgnoreCase)
                + $"\r\nComfyUI: {NativeJson.Str(health, "comfyui")}"
                + $"\r\nKlein model: {NativeJson.Str(health, "klein_model")}"
                + (_info.FromServer ? "" : "\r\nSize labels: built in");
            // No startup banner about missing models, ever: a model
            // the other user deliberately did not install is not news, and the
            // banner followed him into Upscale (2026-12-14).  The
            // structured state is kept here and the route note names
            // a missing model only for the job that needs it, once
            // that job is picked or attempted (NativeModelGuidance).
            // _info.Warnings stays parsed for the backend contract
            // and is deliberately not displayed.
            _kleinInstalled = NativeModelGuidance.KleinInstalled(
                await _api.GetOptionalAsync("/models"),
                NativeJson.Bool(modes, "logo_general"));
        }
        catch (Exception e)
        {
            _backendFailed = true;
            _log.Write("Health failed: " + e);
            _health.Text = "PanGen backend not answering — " + e.Message;
            ShowBanner("Could not reach the local backend. Close PanGen and start it again; Stop PanGen.bat is the rescue if that does not clear it. " + e.Message);
        }
        await RefreshRouteAsync();
        OfferResume();
        // Only now, and never awaited (1.6.2): the backend was
        // started by the launcher and health above already answered
        // for it, the window is usable and the saved-queue question
        // is out of the way, so putting History back in the results
        // pane can take its time without holding launch up.  A
        // backend that never answered keeps its banner instead --
        // the same one-answer startup as everything else here.
        if (!_backendFailed) _ = RestoreResultsAsync();
    }

    private async Task RefreshModelsAsync()
    {
        try
        {
            var health = await _api.GetAsync("/health");
            _models = NativeJson.Arr(health, "wallpaper_models") ?? _models;
            // A pack just downloaded updates a dynamic default here;
            // an explicit pick is a string in its own field and stays.
            if (NativeEditModel.Rows(health) is { Count: > 0 } editRows)
                _editModels = editRows;
            SyncEditModelPicker();
            _kleinInstalled = NativeModelGuidance.KleinInstalled(
                await _api.GetOptionalAsync("/models"),
                NativeJson.Bool(NativeJson.Obj(health, "installed_modes"), "logo_general"));
            FillModels(SelectedKey(_model), NativeJson.Str(health, "default_wallpaper_model"));
            // A model just downloaded or removed clears or earns its
            // route-note guidance now, not on the next launch.
            await RefreshRouteAsync();
        }
        catch (Exception e) { _log.Write("Model refresh failed: " + e.Message); }
    }

    private void FillModels(string? preferred, string? backendDefault = null)
    {
        _applying = true;
        try
        {
            _model.Items.Clear();
            // The picker shows only the chosen engine's models
            // (2.1.0): Qwen's staged routes under Qwen, the FLUX.1
            // Fill quants under FLUX Fill.
            var rows = NativeModels.ForEngine(_models.OfType<JsonObject>(), _engine);
            var usable = rows
                .Where(m => NativeJson.Bool(m, "installed") != false).ToList();
            if (usable.Count == 0)
                _model.Items.Add(new Choice("", "No wallpaper model installed — open Models"));
            foreach (var m in rows)
                _model.Items.Add(new Choice(NativeJson.Str(m, "key") ?? "",
                    NativeModels.ShortLabel(m)
                    + (NativeJson.Bool(m, "installed") == false ? "  ·  not installed" : "")));
            var wanted = NativeModels.PickKey(rows,
                preferred, backendDefault) ?? "";
            SelectKey(_model, wanted);
            if (_model.SelectedIndex < 0 && _model.Items.Count > 0) _model.SelectedIndex = 0;
        }
        finally { _applying = false; }
        ModelNote();
    }

    /// Switching engine swaps the Model picker to that engine's
    /// models and selects its default; a model the engine needs
    /// but that is not installed shows the standard missing-model
    /// state (the picker's "not installed" row + GuardModelSelection),
    /// exactly like any other missing model.
    private void SetEngine(string key)
    {
        if (key == _engine) { UpdateToolUi(); return; }
        _engine = key;
        FillModels(null);
        UpdateToolUi();
        Changed();
    }

    private string? _lastUsableModel;

    private void GuardModelSelection()
    {
        // WinForms cannot disable one combo item, so a not-installed model
        // bounces back to the last usable one with the reason on screen.
        var key = SelectedKey(_model);
        var model = _models.OfType<JsonObject>().FirstOrDefault(m => NativeJson.Str(m, "key") == key);
        if (model != null && NativeJson.Bool(model, "installed") == false)
        {
            Status($"\"{NativeJson.Str(model, "installer_toggle")}\" is not installed — download it in Models first. Switching between installed models downloads nothing.");
            _applying = true;
            try { SelectKey(_model, _lastUsableModel ?? ""); }
            finally { _applying = false; }
        }
        else if (!string.IsNullOrEmpty(key)) _lastUsableModel = key;
    }

    private void ModelNote()
    {
        var key = SelectedKey(_model);
        var model = _models.OfType<JsonObject>().FirstOrDefault(m => NativeJson.Str(m, "key") == key);
        if (model != null && NativeJson.Bool(model, "installed") != false) _lastUsableModel = key;
        _modelNote.Text = model != null
            ? NativeJson.Str(model, "note") + " Switching between installed models downloads nothing."
            : _profile == "16gb"
                    ? "Wallpaper needs \"Qwen 2.1 Outpaint\" or a \"FLUX.1 Fill Q6_K/Q8_0/Q3_K_S\" model from Models. Edit and Create have their own Model picker in Options."
                    : "Wallpaper needs a \"FLUX.1 Fill Q3_K_S\" model from Models. Edit and Create have their own Model picker in Options.";
        _modelNote.ForeColor = model == null || key == "q8_0" ? NativeUi.Bad : Theme.Muted;
        LayoutComposer();
    }

    /// Which pick the one visible combo is serving, if any: Whole
    /// image and Cut out a logo by their own modes, Create by its
    /// task, Auto only when the backend routed it to Edit or Create
    /// -- its plain refusal included, so missing Qwen never hides
    /// the control that would let the user pick Klein instead.
    private string? EditModelContext()
    {
        string task = CurrentTask();
        if (task == "create") return "create";
        if (task == "edit")
            return CurrentEditMode() switch
            {
                "logo" => "logo",
                "mask_edit" or "background" => null,
                _ => "edit",
            };
        if (task == "auto")
        {
            string? kind = NativeJson.Str(_route, "route") ?? _routeErrorKind;
            if (kind is "edit" or "create") return kind;
        }
        return null;
    }

    private void SyncEditModelPicker()
    {
        if (EditModelContext() is not { } context) return;
        if (NativeEditModel.PendingPicker(_editModels.Count, _backendFailed)
                is { } pending)
        {
            _syncingEditModel = true;
            try
            {
                _editModel.Items.Clear();
                _editModel.Items.Add(new Choice("", pending.Label));
                _editModel.SelectedIndex = 0;
                _editModel.Enabled = false;
            }
            finally { _syncingEditModel = false; }
            _editModelNote.Text = pending.Note;
            _editModelNote.ForeColor = Theme.Muted;
            return;
        }
        _editModel.Enabled = true;
        string effective = NativeEditModel.Effective(
            context switch
            {
                "logo" => _logoModelPick,
                "create" => _createModelPick,
                _ => _editModelPick,
            },
            _editModels, context);
        var choices = _editModels.Select(row => new Choice(
            NativeJson.Str(row, "key") ?? "",
            (NativeJson.Str(row, "label") ?? "")
            + (NativeJson.Bool(row, "installed") == false
                ? "  ·  not installed" : ""))).ToList();
        if (choices.All(c => c.Key != effective))
            // A rerun or queue from a bigger card: visible and
            // refused plainly by the backend, never swapped.
            choices.Insert(0, new Choice(effective,
                NativeEditModel.Short(effective)
                + $"  ·  not available on {_profile}"));
        _syncingEditModel = true;
        try
        {
            if (!_editModel.Items.OfType<Choice>()
                    .Select(c => c.Key + "\0" + c.Label)
                    .SequenceEqual(choices.Select(c => c.Key + "\0" + c.Label)))
            {
                _editModel.Items.Clear();
                _editModel.Items.AddRange(choices.Cast<object>().ToArray());
            }
            SelectKey(_editModel, effective);
        }
        finally { _syncingEditModel = false; }
        var row = NativeEditModel.Row(_editModels, effective);
        // Create reads the row's create_note; Edit and Just the
        // logo keep the row's note.  A pick with no row on this
        // profile stays visible and named, never swapped.
        _editModelNote.Text = row != null
            ? NativeJson.Str(row, context == "create" ? "create_note" : "note") ?? ""
            : (context == "create" ? "Qwen Create" : "Qwen Edit")
              + " is not offered on the 8GB profile: its text encoder alone is 9.35 GB. Pick Klein (fast), or use a 12GB or 16GB install.";
        _editModelNote.ForeColor = row == null
            || NativeJson.Bool(row, "installed") == false
            ? NativeUi.Bad : Theme.Muted;
    }

    // ---- settings -----------------------------------------------------------

    private static string? SelectedKey(ComboBox combo) => (combo.SelectedItem as Choice)?.Key;

    /// A restored pill key, or the pill row's own default when the
    /// saved value is not one of its choices any more.
    private static string ValidPill(List<PanChoiceButton> pills, string? key, string fallback) =>
        key != null && pills.Any(b => b.Key == key) ? key : fallback;

    private static void SelectKey(ComboBox combo, string? key)
    {
        for (int i = 0; i < combo.Items.Count; i++)
            if (combo.Items[i] is Choice c && c.Key == key) { combo.SelectedIndex = i; return; }
    }

    private string EffectiveAction() => _tool ?? _action;

    private NativeSettings CaptureSettings() => new()
    {
        Action = EffectiveAction(),
        Output = SelectedKey(_output) ?? "auto",
        Resolution = SelectedKey(_resolution) ?? "standard",
        Model = string.IsNullOrEmpty(SelectedKey(_model)) ? null : SelectedKey(_model),
        Attempts = (int)_attempts.Value,
        Seed = long.TryParse(_seed.Text.Trim(), out var seed) ? seed : null,
        Steps = int.TryParse(_steps.Text.Trim(), out var steps) ? steps : null,
        Guidance = (double)_guidance.Value,
        Transparent = _transparent.Checked,
        Ultrawide7680 = _ultra7680.Checked,
        AutoFallback = _fallback.Checked,
        AlsoMake = _alsoMake.Where(kv => kv.Value.Checked).Select(kv => kv.Key).ToList(),
        MaskFeather = _maskFeather,
        UpscaleScale = _upscaleScale,
        UpscaleWidth = int.TryParse(_upscaleWidth.Text.Trim(), out var w) ? w : null,
        UpscaleModel = _upscaleModel,
        BackgroundMethod = _backgroundMethod,
        TrimLogo = _trimLogo.Checked,
        EditModel = _editModelPick,
        LogoModel = _logoModelPick,
        CreateModel = _createModelPick,
        Placement = _placement,
        PlacementOffset = _placementOffset,
        Engine = _engine,
    };

    /// What a job, saved prompt or queue snapshot writes down: only
    /// the relevant dynamic default made concrete (the refreshed
    /// route's exact key when it named one), so removing a pack
    /// later cannot change that work, and unrelated work freezes
    /// nothing.
    private NativeSettings CaptureConcreteSettings() =>
        NativeEditModel.Concrete(CaptureSettings(), _editModels,
            NativeJson.Str(_route, "route") ?? _routeErrorKind,
            NativeJson.Str(_route, "edit_model_key"),
            NativeJson.Str(_route, "create_model_key"));

    /// A saved prompt brings back its words and nothing else
    /// (2.0.1): the record still stores the settings it was saved
    /// with, but applying one must not move the model, the size or
    /// any other setting — the words land in the prompt box exactly
    /// as ApplySettings would land them, and that is all.  History
    /// Rerun is the feature that restores settings; it still does.
    private void ApplyPresetPrompt(string prompt)
    {
        RememberPrompt();
        _prompt.Text = prompt;
        if (CurrentTask() == "wallpaper")
            _prompt.Text = NativeTasks.PrefillWallpaperPrompt(_prompt.Text);
        RememberPrompt();
        // The prompt card's name and preview are computed in the
        // layout pass, and nothing else on this path runs one --
        // the applied words landed in the box but the card kept
        // showing the old prompt until an Edit…/Done cycle laid
        // the panel out again (reported 2026-12-21, fixed 2.2.8).
        // Every other writer of _prompt.Text reaches a layout
        // through UpdateToolUi or the geometry gate; this one now
        // asks for its own.
        LayoutComposer();
    }

    private void ApplySettings(JsonObject? json, string? prompt, bool engage = true,
        bool legacy = false)
    {
        if (engage) _modelGuidanceEngaged = true;   // a saved prompt, history tweak or resumed queue is a choice
        // The words showing belong to the task showing; a preset or
        // rerun landing somewhere else must not take them with it.
        // Not on the quiet launch restore, where the box still holds
        // the fresh-window prefill and the remembered slots are the
        // real words.
        if (engage) RememberPrompt();
        var s = CaptureSettings().With(json);
        if (legacy) s = NativeEditModel.Legacy(json, s);
        _editModelPick = s.EditModel;
        _logoModelPick = s.LogoModel;
        _createModelPick = s.CreateModel;
        _applying = true;
        try
        {
            if (s.Action is "auto" or "edit" or "create" or "extend")
            { _action = s.Action; _tool = null; }
            else if (NativeCatalog.ToolActions.Contains(s.Action))
            { _action = "edit"; _tool = s.Action; }
            if (prompt != null) _prompt.Text = prompt;
            else RestorePrompt(CurrentTask(), CurrentEditMode());
            // The same session-long promise as RestorePrompt's
            // (2.2.7): a settings apply never refills an
            // empty-prompt user's box either.  Words a rerun or a
            // resumed queue carries land above exactly as
            // recorded, either way -- only the empty-box prefill
            // is gated.
            if (CurrentTask() == "wallpaper" && !_startWithEmptyPrompt)
                _prompt.Text = NativeTasks.PrefillWallpaperPrompt(_prompt.Text);
            // This slot now holds what was applied, blank logo
            // instructions included.
            RememberPrompt();
            _moreSizesOpen = CurrentTask() == "auto";
            if (CurrentTask() == "auto" && s.Output == "original"
                && _input == null && _batch.Count == 0) s.Output = "auto";
            FillOutputs(s.Output);
            SelectKey(_resolution, s.Resolution);
            // The engine follows the applied settings; a restored
            // model names its own engine, so a History rerun of a
            // Fill result lands on FLUX Fill even if the saved
            // engine field is older than the setting itself.
            _engine = s.Engine;
            if (s.Model != null && _models.OfType<JsonObject>()
                    .FirstOrDefault(m => NativeJson.Str(m, "key") == s.Model) is { } srow)
                _engine = NativeModels.EngineOf(srow);
            FillModels(s.Model);
            if (s.Model != null && _models.OfType<JsonObject>().Any(m =>
                    NativeJson.Str(m, "key") == s.Model && NativeJson.Bool(m, "installed") != false))
                SelectKey(_model, s.Model);
            _upscaleScale = ValidPill(_upscaleScaleButtons, s.UpscaleScale, "2");
            _upscaleModel = ValidPill(_upscaleModelButtons, s.UpscaleModel, "realesrgan");
            _backgroundMethod = ValidPill(_backgroundButtons, s.BackgroundMethod, "ai");
            _placement = ValidPill(_placementButtons, s.Placement, "whole");
            _placementOffset = Math.Clamp(s.PlacementOffset, 0.0, 1.0);
            if (s.UpscaleWidth is { } w) _upscaleWidth.Text = w.ToString(CultureInfo.InvariantCulture);
            _maskFeather = s.MaskFeather;
            _attempts.Value = Math.Clamp(s.Attempts, 1, 6);
            _seed.Text = s.Seed?.ToString(CultureInfo.InvariantCulture) ?? "";
            _steps.Text = s.Steps?.ToString(CultureInfo.InvariantCulture) ?? "";
            _guidance.Value = (decimal)Math.Clamp(s.Guidance, 1, 60);
            _transparent.Checked = s.Transparent;
            _trimLogo.Checked = s.TrimLogo;
            _ultra7680.Checked = s.Ultrawide7680;
            _fallback.Checked = s.AutoFallback;
            foreach (var (key, check) in _alsoMake) check.Checked = s.AlsoMake.Contains(key);
        }
        finally { _applying = false; }
        // A preset/history/queue choice is explicit; merely
        // remembering last launch is not, or an old 2x would stop
        // the next ultrawide getting its exact 7680x2160 default.
        if (engage && json?.ContainsKey("upscale_scale") == true)
            _upscaleChoice.MarkExplicit(UpscaleContext());
        SyncEditModelPicker();
        UpdateToolUi();
        ModelNote();
        _ = RefreshRouteAsync();
    }

    private void FillOutputs(string selected)
    {
        bool was = _applying;
        _applying = true;
        try
        {
            string task = CurrentTask();
            selected = NativeTasks.OutputFor(task, selected);
            var keys = NativeTasks.SizesFor(task).ToList();
            if (!keys.Contains(selected)) keys.Add(selected); // hidden source of truth for Edit/Upscale
            _output.Items.Clear();
            foreach (var key in keys)
            {
                string label = NativeCatalog.OutputLabel(key);
                var text = key switch
                {
                    "auto" => task == "wallpaper" ? "Auto  ·  from the prompt, otherwise iPhone"
                        : task == "create" ? "Auto  ·  Square" : "Auto",
                    "original" => _batch.Count > 0 ? "Original size (each image exact)"
                        : _input?.Size is { } d ? $"Original size {d.W}x{d.H} (exact)"
                        : "Original size (exact)",
                    "square" => "Square",
                    "landscape" => "Landscape",
                    "portrait" => "Portrait",
                    _ => label.Replace("x", " × "),
                };
                _output.Items.Add(new Choice(key, text));
            }
            SelectKey(_output, selected);
            if (_output.SelectedIndex < 0 && _output.Items.Count > 0) _output.SelectedIndex = 0;
        }
        finally { _applying = was; }
    }

    private string UpscaleContext() => _batch.Count > 0 ? $"batch:{_batchSeq}"
        : _input != null ? $"single:{_inputSeq}" : "none";

    /// Offer the automatic upscale target once per new input or batch:
    /// exact 7680x2160 for one 32:9 frame (Extend result or dropped
    /// file alike), 2x otherwise.  UpscaleChoiceState returns nothing
    /// once panhead2016, a preset, history or a restored queue has spoken.
    private void ApplyUpscaleDefault()
    {
        if (_upscaleChoice.DefaultFor(UpscaleContext(),
                _batch.Count > 0 ? null : _input?.Size, _batch.Count) is not { } scale)
            return;
        bool was = _applying;
        _applying = true;
        try { _upscaleScale = ValidPill(_upscaleScaleButtons, scale, "2"); }
        finally { _applying = was; }
    }

    /// The preview's Large-subject overlay follows the placement
    /// choice, the primary size and the current single image: it is
    /// live only when a drag on the preview would mean something.
    private void SyncDropOverlay()
    {
        string task = CurrentTask();
        var frame = NativePlacement.FrameSize(SelectedKey(_output));
        bool active = _placement == NativePlacement.Large
            && frame != null && NativePlacement.IsVertical(SelectedKey(_output))
            && (task == "wallpaper" || task == "auto")
            && _input?.Bitmap != null && _batch.Count == 0;
        _drop.SetOverlay(active, frame ?? (0, 0), _placementOffset);
    }

    private void UpdateToolUi()
    {
        SyncDropOverlay();
        _maskState.Text = _input?.Bitmap == null && _input != null
            ? "This image could not be previewed, so there is nothing to paint on. " + (_input.PreviewError ?? "")
            : _mask != null
                ? $"Area painted  ·  feather {_maskFeather}px"
                : "Nothing painted yet";
        _clearInput.Text = _batch.Count > 0 ? "Clear batch" : "Clear image";
        _clearInput.Visible = _input != null || _batch.Count > 0;
        LayoutComposer();
        // The Generate group is attached under the controls, so a
        // task/mode switch that changes the controls' height must
        // move it too -- otherwise it floats where the last task
        // left it, far below shorter controls (Create, 2026-12-16).
        LayoutAll();
    }

    private void PaintMask()
    {
        _modelGuidanceEngaged = true;
        if (_input?.Bitmap == null)
        {
            Status(_input == null ? "Add one image first."
                : "This image could not be previewed, so there is nothing to paint on. " + (_input.PreviewError ?? ""));
            return;
        }
        using var dialog = new NativeMaskDialog(_input.Bitmap, _mask, _maskFeather);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _mask?.Dispose();
        _mask = dialog.Mask;
        _maskFeather = dialog.Feather;
        UpdateToolUi();
        UpdateSizeDetail();  // feather now, not when /route answers
        if (_mask != null && _pendingRerun is { Rerun.NeedsMask: true } pending)
            ShowBanner(NativeRerun.BannerText("Area painted — press Generate.",
                pending.Rerun, pending.Summary, pending.Note));
        _ = RefreshRouteAsync();
    }

    private string? ExportMask()
    {
        if (_mask == null) return null;
        // White on black, white = edit.  Exactly what prepare_mask reads.
        using var flat = new Bitmap(_mask.Width, _mask.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(flat))
        {
            g.Clear(Color.Black);
            g.DrawImage(_mask, 0, 0);
        }
        return Convert.ToBase64String(NativeImages.PngBytes(flat));
    }

    private NativeMissingModel? CurrentMissingModel()
    {
        string kind = NativeJson.Str(_route, "route") ?? _routeErrorKind
            ?? EffectiveAction();
        return NativeModelGuidance.For(
            NativeJson.Str(_route, "route") ?? _routeErrorKind,
            EffectiveAction(), _modelGuidanceEngaged, _kleinInstalled,
            _models, _editModels,
            NativeEditModel.Effective(
                kind switch
                {
                    "logo" => _logoModelPick,
                    "create" => _createModelPick,
                    _ => _editModelPick,
                },
                _editModels,
                kind is "logo" or "create" ? kind : "edit"));
    }

    // ---- closing ------------------------------------------------------------
    // panhead2016, 2026-12-14: "Can the Stop PanGen.bat just process when I
    // close the program? Annoying to do it every time."  Yes: the
    // launcher stops PanGen's own backend and ComfyUI as soon as this
    // window is gone, with no console window and no toggle.  This half
    // only asks the one question that matters -- is work running that
    // closing would stop? -- and saves the queue either way.

    private async Task<(JsonObject? Data, bool TimedOut)> QuickGetAsync(string path)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
        try { return (await _api.GetAsync(path, limit.Token), false); }
        catch (OperationCanceledException) { return (null, true); }
        catch { return (null, false); }   // a dead backend is not work running
    }

    /// What is running right now, in plain lines, or null when idle.
    /// One judge for two questions -- may PanGen close, and may an
    /// update start -- so the updater can never be told "idle" by a
    /// check that forgot a model download.  `closing` only changes
    /// what the lines promise about the work.
    private async Task<string?> RunningWorkAsync(bool closing)
    {
        bool download = false, timedOut = false;
        if (_downloadJob != null)
        {
            var (data, slow) = await QuickGetAsync("/models/download/" + _downloadJob);
            timedOut = slow;
            var job = NativeJson.Obj(data, "job");
            download = NativeJson.Str(job, "status") == "running";
            if (!download && !slow) _downloadJob = null;
        }
        // Work this window does not know about (a download from an
        // earlier dialog, a job left by a crash) still counts: the
        // backend reports active_jobs in /health.  A timeout is
        // not idle: a busy backend can be slow to answer, and
        // closing over it without asking is the bug.
        int active = 0;
        if (!_running && !download)
        {
            var (health, slow) = await QuickGetAsync("/health");
            timedOut |= slow;
            active = NativeJson.Int(health, "active_jobs") ?? 0;
        }
        if (!_running && !download && active <= 0 && !timedOut) return null;
        var lines = new List<string>();
        if (_batchRunning)
            lines.Add("A batch is running. The queue is saved and finished photos are kept"
                + (closing ? "; the photo in progress will run again when you resume." : "."));
        else if (_running)
            lines.Add("A generation is running."
                + (closing ? " Finished files are kept, but this generation will not finish." : ""));
        if (download)
            lines.Add("A model download is running. Partial files are kept "
                + "and it resumes in Models.");
        if (lines.Count == 0 && timedOut && active <= 0)
            lines.Add("PanGen's backend did not answer in time, so it may still be "
                + "working. Saved queues, finished files and partial downloads all resume.");
        if (lines.Count == 0)
            lines.Add("PanGen's backend says work is still running "
                + "(a generation or a model download). Saved queues, finished files "
                + "and partial downloads all resume.");
        return string.Join("\n\n", lines);
    }

    private async Task<string?> ClosePromptAsync() =>
        await RunningWorkAsync(closing: true) is { } work
            ? work + "\n\nClose PanGen and stop it? Closing also stops PanGen's backend "
              + "and ComfyUI, so the next launch starts them again."
            : null;

    /// The updater's busy judge (1.5): a generation starting counts
    /// too, before _running exists to say so.
    private async Task<string?> UpdateBusyAsync() =>
        _generateStarting ? "A generation is starting."
            : await RunningWorkAsync(closing: false);

    /// The verified Setup is running and waiting for this process:
    /// save everything, start nothing new, and close.  The launcher
    /// then stops PanGen's backend and ComfyUI and releases the
    /// single-instance mutex, which is what Setup is waiting for.
    private void CloseForUpdate()
    {
        _cancelAll = true;
        _cancelCurrent = true;
        PersistBatch();
        SaveUiState();
        _closeApproved = true;
        Close();
    }

    private async Task CloseWhenReadyAsync()
    {
        try
        {
            PersistBatch();
            SaveUiState();
            if (await ClosePromptAsync() is { } prompt
                && MessageBox.Show(this, prompt, Logic.AppName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                _closeChecking = false;
                return;
            }
            // No queue step may start another job between the answer
            // and the window going; the saved queue keeps its state.
            _cancelAll = true;
            _cancelCurrent = true;
            PersistBatch();
            _closeApproved = true;
            Close();
        }
        catch (Exception e)
        {
            // The check itself must never trap panhead2016 in the window.
            _log.Write("Close check failed, closing anyway: " + e.Message);
            _closeApproved = true;
            Close();
        }
    }

    // ---- route note ---------------------------------------------------------
    // The server decides the route; the note shows exactly what will run,
    // and Generate re-asks before starting so displayed = executed.

    private string GenerateText()
    {
        if (_batch.Count == 0) return "Generate";
        if (_route == null) return $"Generate {_batch.Count} photos";
        var outputs = NativePayload.BatchOutputs(
            NativeJson.Str(_route, "route") ?? "", NativeJson.Str(_route, "preset"),
            CaptureConcreteSettings());
        int remaining = _batch.Count(i => NativeBatchStore.Todo(i, outputs).Count > 0);
        return remaining == 0 ? "All photos done"
            : remaining == _batch.Count ? $"Generate {_batch.Count} photos"
            : $"Generate {remaining} of {_batch.Count} photos";
    }

    private void RenderRouteNote(bool answered = true)
    {
        var missing = answered ? CurrentMissingModel() : null;
        _routeText = NativeModelGuidance.Append(
            _routeError != null ? PlainRouteError(_routeError) : RouteSummary(), missing);
        _routeKind = NativeNotes.ForRoute(_routeError, missing != null);
        _routeNote.Text = DetailLines(_routeText);
        _go.Text = GenerateText();
        _go.Enabled = _routeError == null && !_running && !_generateStarting;
    }

    /// A/B in one move: History Rerun fills the job, then changing
    /// only the visible Model picker rewrites the banner around the
    /// new model with the same seed still in it.
    private void RefreshPendingRerunBanner()
    {
        if (_pendingRerun is not { Rerun.Route: "extend" } pending) return;
        string? selected = SelectedKey(_model);
        string summary = NativeRerun.Summary(pending.Rerun, WallpaperModelLabel(selected));
        const string changed =
            "Model changed for this test; prompt, size and seed are unchanged.";
        string? note = selected != pending.Rerun.Settings.Model ? changed
            : pending.Note == changed ? null : pending.Note;
        _pendingRerun = (pending.Rerun, summary, note);
        ShowBanner(NativeRerun.BannerText(
            _input != null
                ? "Rerun ready — press Generate, or change only the Model to compare."
                : "Rerun ready — add the original photo again, or change only the Model to compare.",
            pending.Rerun, summary, note));
    }

    private async Task RefreshRouteAsync()
    {
        var seq = ++_routeSeq;
        bool answered = true;
        var settings = CaptureSettings();
        try
        {
            var r = await _api.PostAsync("/route", NativePayload.RouteBody(
                settings, _prompt.Text,
                hasImage: _input != null || _batch.Count > 0,
                hasMask: _mask != null,
                batch: _batch.Count > 0,
                inputSize: _batch.Count == 0 ? _input?.Size : null,
                sourceResultId: _batch.Count == 0 ? _input?.ResultId : null));
            if (seq != _routeSeq) return;
            _backendFailed = false;
            // The route answer carries fresh backend rows, so files
            // changed externally update picker, guidance and the
            // concrete pick together (the routed key still wins).
            if (NativeEditModel.Rows(r) is { Count: > 0 } freshRows)
                _editModels = freshRows;
            if (NativeJson.Bool(r, "ok") == true && _batch.Count > 0
                && NativeJson.Str(r, "route") == "create")
            {
                _route = null; _routeErrorKind = null;
                _routeError = $"Create ignores images, so there is no batch to run. Pick Make wallpaper, Edit image, or Upscale for these {_batch.Count} photos, or clear the batch.";
            }
            else if (NativeJson.Bool(r, "ok") == true)
            { _route = r; _routeError = null; _routeErrorKind = null; }
            else
            {
                _route = null;
                _routeErrorKind = NativeJson.Str(r, "route");
                _routeError = NativeJson.Str(r, "error") ?? "The local backend refused that route.";
            }
        }
        catch (Exception e)
        {
            if (seq != _routeSeq) return;
            _backendFailed = true;
            answered = false;
            _route = null; _routeErrorKind = null;
            _routeError = "Could not reach the local backend to work out the route. " + e.Message;
        }
        SyncEditModelPicker();
        RenderRouteNote(answered);
        UpdateSizeDetail();
    }

    private static string PlainRouteError(string error) => error
        .Replace("Extend needs one", "Wallpaper needs one")
        .Replace("Edit needs one", "Edit image needs one")
        .Replace("Paint area needs one", "Paint an area needs one")
        .Replace("the Create chip", "Create")
        .Replace("pick Edit for the original size, a fixed size to Extend, or Create image to ignore the image",
            "pick Edit image, a wallpaper size, or Create image")
        .Replace("Extend needs a fixed output size", "Wallpaper needs a fixed size");

    /// One short sentence before Generate, derived from the backend's
    /// own route answer.  The full backend note, native size, steps and
    /// licence/model detail stay in More options.
    private string RouteSummary()
    {
        string kind = NativeJson.Str(_route, "route") ?? EffectiveAction();
        string output = NativeJson.Str(_route, "output") ?? SelectedKey(_output) ?? "auto";
        string Size(string key) => key switch
        {
            "iphone" => "iPhone 1320 × 2860",
            "ipad" => "iPad 1320 × 1760",
            "ultrawide" => _ultra7680.Checked ? "Ultrawide 7680 × 2160 resize" : "Ultrawide 3754 × 1056",
            "mac" => "Mac 3024 × 1964",
            "3840" => "3840 × 2160",
            "2560" => "2560 × 1440",
            "1920" => "1920 × 1080",
            "square" => "Square",
            "landscape" => "Landscape",
            "portrait" => "Portrait",
            _ => NativeCatalog.OutputLabel(key).Replace("x", " × "),
        };
        string Original() => _batch.Count > 0 ? "each original size"
            : _input?.Size is { } d ? $"original size {d.W} × {d.H}" : "original size";
        var chosen = _models.OfType<JsonObject>()
            .FirstOrDefault(m => NativeJson.Str(m, "key") == SelectedKey(_model));
        string model = chosen == null ? "wallpaper model" : NativeModels.ShortLabel(chosen);
        string summary = kind switch
        {
            "extend" => $"Make wallpaper  ·  {Size(NativeJson.Str(_route, "preset") ?? output)}  ·  {model}\r\nYour photo stays whole and uncropped.",
            "mask_edit" => $"Paint an area  ·  {Original()}  ·  FLUX.1 Fill\r\nOnly the painted area changes.",
            "background" => $"Remove background  ·  transparent PNG  ·  {Original()}",
            "logo" => "Cut out a logo  ·  transparent PNG  ·  "
                + (NativeJson.Str(_route, "edit_model_label") ?? "Klein (fast)")
                + " + background removal\r\n"
                + (_trimLogo.Checked
                    ? "Empty transparent margins trimmed."
                    : "Original frame kept, margins and all."),
            "upscale" => UpscaleSummary(),
            "create" => $"Create image  ·  {Size(output)}  ·  "
                + (NativeJson.Str(_route, "create_model_label")
                   ?? NativeEditModel.Label(_editModels, NativeEditModel.Effective(
                        _createModelPick, _editModels, "create"))),
            _ => $"Edit image  ·  {Original()}  ·  "
                + (NativeJson.Str(_route, "edit_model_label") ?? "Klein (fast)"),
        };
        if (CurrentTask() == "auto") summary = "Auto chose:  " + summary;
        return _batch.Count > 0 ? $"{_batch.Count} photos  ·  " + summary : summary;
    }

    private string UpscaleSummary()
    {
        string scale = _upscaleScale;
        string target = scale == NativeUpscale.Ultrawide7680 ? "7680 × 2160 exact"
            : scale == "4" ? "full 4x"
            : scale == "custom" ? $"custom width {_upscaleWidth.Text.Trim()}px" : "2x";
        if (_batch.Count == 0 && NativeUpscale.PlanFinal(_route) is { } final
            && scale != NativeUpscale.Ultrawide7680)
            target += $"  ·  {final.W} × {final.H}";
        string model = _upscaleModel == "remacri" ? "Remacri 4x" : "RealESRGAN x4plus";
        return $"Upscale  ·  {target}  ·  {model}\r\n"
            + NativeUpscale.MethodLabel(_route, _batch.Count > 0) + ".";
    }

    private void UpdateSizeDetail()
    {
        _sizeDetail.Text = DetailLines(NativeText.SizeDetail(_route, CaptureSettings(), _info, _models,
            _batch.Count == 0 ? _input?.Size : null, _batch.Count));
        _routeDetail.Text = string.Join("\r\n\r\n", new[]
        {
            DetailLines(NativeJson.Str(_route, "note") ?? ""),
            _healthDetail,
        }.Where(t => t != ""));
        // Words, not geometry, most of the time: a letter of prompt
        // or a steps digit relayouts only if something really moved.
        LayoutComposerIfGeometryChanged();
    }

    // ---- input ----------------------------------------------------------------

    private void WireDrop(Control control)
    {
        control.DragEnter += (_, e) =>
        {
            bool ok = !_running && e.Data?.GetDataPresent(DataFormats.FileDrop) == true;
            e.Effect = ok ? DragDropEffects.Copy : DragDropEffects.None;
            _drop.Dragging = ok;
            _dragOver = ok;
            _dragOverlay.Text = "Drop it anywhere\r\n" + CurrentTask() + "  ·  " + (SelectedKey(_output) ?? "auto");
            _dragOverlay.Visible = ok;
            if (ok) LayoutAll();
        };
        control.DragLeave += (_, _) => { _drop.Dragging = false; _dragOver=false; _dragOverlay.Visible=false; };
        control.DragDrop += async (_, e) =>
        {
            _drop.Dragging = false; _dragOver=false; _dragOverlay.Visible=false;
            if (_running || e.Data?.GetData(DataFormats.FileDrop) is not string[] paths) return;
            await AddPathsAsync(paths, append: _batch.Count > 0);
        };
    }

    private void PickPhotos(bool append, bool single = false)
    {
        if (_running) return;
        using var dialog = new OpenFileDialog
        {
            // A rerun is one result, so its picker takes one photo:
            // a multi-pick would turn it into a batch nobody asked for.
            Multiselect = !single,
            Title = single ? "Add the original photo again" : "Pick photos",
            Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.tif;*.tiff|All files|*.*",
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            _ = AddPathsAsync(dialog.FileNames, append);
    }

    private void PickFolder(bool append)
    {
        if (_running) return;
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose a folder of photos (subfolders included)",
            UseDescriptionForTitle = true,
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            _ = AddPathsAsync(new[] { dialog.SelectedPath }, append);
    }

    private static List<(string Path, string Rel)> Expand(IEnumerable<string> paths)
    {
        var entries = new List<(string, string)>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                var rootName = new DirectoryInfo(path).Name;
                // Walk by hand: one inaccessible subfolder must skip
                // that subfolder, not lose the other 2,000 photos
                // (Directory.GetFiles AllDirectories throws whole).
                var pending = new Stack<string>();
                pending.Push(path);
                while (pending.Count > 0)
                {
                    string dir = pending.Pop();
                    string[] files;
                    try { files = Directory.GetFiles(dir); }
                    catch { continue; }
                    foreach (var file in files.Where(NativeCatalog.IsImageFile))
                        entries.Add((file, rootName + "/" +
                            Path.GetRelativePath(path, file).Replace('\\', '/')));
                    try
                    {
                        foreach (var sub in Directory.GetDirectories(dir)) pending.Push(sub);
                    }
                    catch { /* this folder's children are not ours to read */ }
                }
            }
            else if (File.Exists(path) && NativeCatalog.IsImageFile(path))
                entries.Add((path, Path.GetFileName(path)));
        }
        entries.Sort((a, b) => NativeCatalog.NaturalCompare(a.Item2, b.Item2));
        return entries;
    }

    private async Task AddPathsAsync(string[] paths, bool append)
    {
        if (_running) return;
        var entries = await Task.Run(() => Expand(paths));
        if (entries.Count == 0) { Status("No image files found there."); return; }
        if (!append && entries.Count == 1)
        {
            try { await SetInputAsync(await File.ReadAllBytesAsync(entries[0].Path), Path.GetFileName(entries[0].Path)); }
            catch (Exception e) { Status("Could not read that photo: " + e.Message); }
            return;
        }
        await AddBatchAsync(entries, append && _batch.Count > 0);
    }

    private async Task PasteAsync()
    {
        if (Clipboard.ContainsFileDropList())
        {
            var paths = Clipboard.GetFileDropList().Cast<string>().ToArray();
            await AddPathsAsync(paths, _batch.Count > 0);
        }
        else if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
        {
            using var bitmap = new Bitmap(image);
            if (_batch.Count > 0)
            {
                // A pasted photo joins the queue through the same copy-in path.
                var temp = Path.Combine(Path.GetTempPath(),
                    "pangen-paste-" + Guid.NewGuid().ToString("N") + ".png");
                await File.WriteAllBytesAsync(temp, NativeImages.PngBytes(bitmap));
                try { await AddBatchAsync(new List<(string, string)> { (temp, "Pasted image.png") }, append: true); }
                finally { try { File.Delete(temp); } catch { } }
            }
            else await SetInputAsync(NativeImages.PngBytes(bitmap), "Pasted image.png");
        }
        else Status("Nothing to paste — copy an image or photo files first.");
    }

    /// Any source the window can show: GDI+ first, then the backend's
    /// Pillow for WebP.  Exact size without bounds (mask, before/after);
    /// a scaled thumbnail with them.
    private async Task<Bitmap?> DecodeAnyAsync(byte[] bytes,
        int? maxWidth = null, int? maxHeight = null)
    {
        var local = await Task.Run(() => NativeImages.Decode(bytes));
        if (local != null)
        {
            if (maxWidth == null || maxHeight == null) return local;
            using (local) return NativeImages.Scaled(local, maxWidth.Value, maxHeight.Value);
        }
        return NativeWebP.IsWebP(bytes)
            ? (await _api.DecodeWebPAsync(bytes, maxWidth, maxHeight)).Bitmap
            : null;
    }

    private async Task SetInputAsync(byte[] bytes, string name, string? outputFile = null,
        string? resultId = null)
    {
        _modelGuidanceEngaged = true;
        ClearBatch(refresh: false, deleteSaved: true);
        var seq = ++_inputSeq;
        _input?.Bitmap?.Dispose(); _input = null;
        _mask?.Dispose(); _mask = null;
        var bitmap = await Task.Run(() => NativeImages.Decode(bytes));
        (int W, int H)? size = bitmap != null ? (bitmap.Width, bitmap.Height) : null;
        string? previewError = null;
        if (bitmap == null && NativeWebP.IsWebP(bytes))
        {
            // GDI+ has no WebP codec; Pillow in the backend returns the
            // exact oriented picture (alpha kept, first frame if animated).
            // Bytes below stay the original WebP, so generation is still
            // full resolution and no preview ever stands in for it.
            Status("Decoding the WebP preview\u2026");
            var decoded = await _api.DecodeWebPAsync(bytes);
            bitmap = decoded.Bitmap;
            size = decoded.Size;
            previewError = decoded.Error;
        }
        if (bitmap == null)
            previewError ??= "That file could not be decoded — it may be corrupt or incomplete.";
        if (seq != _inputSeq || IsDisposed) { bitmap?.Dispose(); return; }
        _input = new InputImage
        {
            Bytes = bytes, Name = name, Bitmap = bitmap,
            Size = size ?? NativeImages.Dimensions(bytes),
            PreviewError = previewError,
            OutputFile = outputFile,
        };
        _drop.Show(_input.Bitmap,
            name + (_input.Size is { } d ? $"  \u00b7  {d.W}x{d.H}"
                : "  \u00b7  preview unavailable"),
            _input.Bitmap == null ? previewError : null);
        Status(previewError ?? "");
        FillOutputs(SelectedKey(_output) ?? "auto");
        // A pending rerun survives the photo arriving -- that arrival
        // is the whole point of it.  Only a task panhead2016 changed in
        // the meantime drops it, and a restored upscale size is his
        // explicit choice, so this input's automatic default (exact
        // 7680 for a 32:9 frame) never talks over it.
        if (_pendingRerun is { } stale && EffectiveAction() != stale.Rerun.Route)
            _pendingRerun = null;
        if (_pendingRerun is { Rerun.Route: "upscale" })
            _upscaleChoice.MarkExplicit(UpscaleContext());
        ApplyUpscaleDefault();
        UpdateToolUi();
        if (_pendingRerun is { Rerun.NeedsImage: true } pending)
            ShowBanner(NativeRerun.BannerText(
                $"Photo added ({name}) — "
                    + (pending.Rerun.NeedsMask
                        ? "paint the area again, then Generate."
                        : "press Generate."),
                pending.Rerun, pending.Summary, pending.Note));
        // 1.6.1: identify after the preview, sequence-guarded -- any
        // format, because a lossless BMP/WebP copy has the exact
        // pixels too and the route must say state before Generate.
        // A manual replacement identifies fresh -- a stale parent ID
        // never sticks -- and the worker reverifies the pixel hash.
        {
            try
            {
                var body = new JsonObject
                    { ["image_base64"] = Convert.ToBase64String(bytes) };
                if (resultId != null) body["source_result_id"] = resultId;
                var found = await _api.PostAsync("/upscale-identify", body);
                if (seq != _inputSeq || _input == null) return;
                _input.ResultId = NativeJson.Str(found, "result_id");
                _input.GenerationId = NativeJson.Str(found, "generation_id");
                _input.UpscaleNote = NativeJson.Str(found, "note");
            }
            catch { /* plain route wording still tells the truth */ }
        }
        _ = RefreshRouteAsync();
    }

    private void ClearInput()
    {
        _inputSeq++;
        _input?.Bitmap?.Dispose();
        _input = null;
        _mask?.Dispose(); _mask = null;
        if (_tool == "mask_edit")
        {
            RememberPrompt();
            _tool = null;
            RestorePrompt("edit", "whole");
        }
        _drop.Show(null, null, null);
        var output = SelectedKey(_output) == "original" ? "auto" : SelectedKey(_output) ?? "auto";
        FillOutputs(output);
        UpdateToolUi();
        _ = RefreshRouteAsync();
    }

    private async Task UseAsInputAsync(string file, string? resultId = null)
    {
        if (MutationBlock() is { } blocked) { Status(blocked); return; }
        if (_batch.Count > 0 && MessageBox.Show(this,
                "Use this result as the next input? That clears the current batch queue and its saved copy (finished PNGs stay in the output folder).",
                Logic.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        // A known result loads from its own recorded folder, never a
        // same-named file elsewhere; unrecorded old rows keep /output.
        byte[]? bytes = null;
        if (NativeUpscale.IsResultId(resultId)
            && await _api.GetOptionalAsync("/result-data/" + resultId) != null)
            bytes = await _api.BytesAsync("/result-data/" + resultId + "/png");
        else bytes = await _api.OutputAsync(file);
        if (bytes == null) { Status("That output file could not be loaded."); return; }
        _pendingRerun = null;   // a fresh input and a fresh prompt, not the rerun
        RememberPrompt();
        if (CurrentTask() is "create" or "auto") { _action = "edit"; _tool = null; }
        _prompt.Text = CurrentTask() == "wallpaper" ? NativeTasks.BackgroundPrompt : "";
        RememberPrompt();
        await SetInputAsync(bytes, file, outputFile: file, resultId: resultId);
        FillOutputs(SelectedKey(_output) ?? "auto");
        UpdateToolUi();
        await RefreshRouteAsync();
        if (_prompt.Visible) _prompt.Focus();
    }

    /// A finished logo straight into Upscale: the result becomes
    /// the input (transparency and all) and the task switches, but
    /// the instructions typed for the mode he was in are his, not
    /// the fresh prompt Use as next input would leave behind.
    private async Task UpscaleResultAsync(string file, string? resultId = null)
    {
        string slot = NativeTasks.PromptKey(CurrentTask(), CurrentEditMode());
        string text = _prompt.Text;
        await UseAsInputAsync(file, resultId);
        if (_input?.OutputFile != file) return;   // cancelled, or a job is running
        _taskPrompts[slot] = text;
        if (NativeTasks.PromptKey(CurrentTask(), CurrentEditMode()) == slot)
            _prompt.Text = text;
        await SelectTaskAsync("upscale");
        Status("Ready to upscale this logo — press Generate.");
    }

    /// History's Rerun / tweak, first half: decide, change nothing.
    /// panhead2016, 2026-12-15: "Rerun just doesnt work."  Proven in Wine
    /// the same night: a current Qwen entry did apply, but the only
    /// feedback was a small status line at the top right, the seed
    /// was hidden in Advanced, Generate stayed disabled for want of
    /// the photo history never copied, and in the same-state case
    /// the route body before and after was identical.  So a rerun is
    /// now normalised whole (NativeRerun), refused plainly while a
    /// job runs or an entry cannot be read back, and never dropped
    /// silently onto a batch queue.  Null accepts it; the dialog
    /// closes and ApplyRerun does the visible half.
    private string? TweakFromHistory(Form owner, JsonObject entry)
    {
        if (_running)
            return "A job is running — let it finish or cancel it first, then Rerun. Nothing was changed.";
        var result = NativeRerun.Normalize(entry);
        if (result.Rerun is not { } rerun) return result.Error;
        bool clearBatch = false;
        if (_batch.Count > 0)
        {
            if (MessageBox.Show(owner,
                    NativeRerun.BatchWarning(_batch.Count,
                        _batch.Count(i => i.Status != "done"),
                        _batch.Count(i => i.Status == "done")),
                    Logic.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question)
                != DialogResult.Yes)
                return "Rerun cancelled — your batch is left exactly as it is.";
            clearBatch = true;
        }
        _rerunToApply = (rerun, clearBatch);
        return null;
    }

    private string WallpaperModelLabel(string? key) =>
        _models.OfType<JsonObject>()
            .FirstOrDefault(m => NativeJson.Str(m, "key") == key) is { } model
            ? NativeModels.ShortLabel(model)
            : key ?? "";

    /// The model that will actually run this rerun, and the plain
    /// note when that is not the one history recorded.  The picker
    /// already refuses an uninstalled model by staying where it was;
    /// staying silent about the substitution is the part that ends.
    private (string Label, string? Note) RerunModel(NativeHistoryRerun rerun)
    {
        var wanted = rerun.Settings.Model;
        var known = _models.OfType<JsonObject>()
            .FirstOrDefault(m => NativeJson.Str(m, "key") == wanted);
        string Missing() => known == null ? "is not available on this PC" : "is not installed";
        switch (rerun.Route)
        {
            case "create" or "edit" or "logo":
            {
                // Exact or plainly refused: a missing or wrong-profile
                // Qwen rerun is never a Klein rerun in disguise.  A
                // create entry's exact pick is already pinned in its
                // settings (Klein for an entry from before the pick
                // existed), and ApplySettings restores it as-is.
                string key = rerun.Route switch
                {
                    "logo" => rerun.Settings.LogoModel ?? NativeEditModel.Klein,
                    "create" => rerun.Settings.CreateModel ?? NativeEditModel.Klein,
                    _ => rerun.Settings.EditModel ?? NativeEditModel.Klein,
                };
                var row = NativeEditModel.Row(_editModels, key);
                string label = NativeEditModel.Label(_editModels, key)
                    + (rerun.Route == "logo" ? " + background removal" : "");
                if (_editModels.Count > 0 && row == null)
                    return (label,
                        (rerun.Route == "create" ? "Qwen Create" : "Qwen Edit")
                        + $" is not offered on the {_profile} profile, so this rerun cannot run here. Nothing was substituted.");
                if (row != null && NativeJson.Bool(row, "installed") == false)
                    return (label,
                        $"\"{NativeJson.Str(row, "pack_label")}\" is not installed, so this rerun cannot run yet — download it in Models. Nothing was substituted.");
                return (label, null);
            }
            case "upscale":
                return (rerun.Settings.UpscaleModel == "remacri"
                    ? "Remacri 4x" : "RealESRGAN x4plus", null);
            case "background":
                return (rerun.Settings.BackgroundMethod == "solid"
                    ? "solid colour" : "AI cutout", null);
            case "mask_edit":
            {
                var flux = _models.OfType<JsonObject>()
                    .Where(m => NativeJson.Str(m, "engine") != "qwen").ToList();
                if (flux.Count > 0 && flux.All(m => NativeJson.Bool(m, "installed") == false))
                    return ("FLUX.1 Fill",
                        "No FLUX.1 Fill model is installed, so Paint an area cannot run yet — download one in Models.");
                return ("FLUX.1 Fill",
                    !string.IsNullOrEmpty(wanted)
                        && (known == null || NativeJson.Bool(known, "installed") == false)
                        ? $"The saved model ({WallpaperModelLabel(wanted)}) {Missing()}, so an installed FLUX.1 Fill will run instead."
                        : null);
            }
            default:   // extend: whatever the picker really settled on
            {
                var selected = SelectedKey(_model);
                if (!string.IsNullOrEmpty(wanted) && wanted != selected)
                    return (string.IsNullOrEmpty(selected)
                            ? "no wallpaper model installed" : WallpaperModelLabel(selected),
                        $"The saved model ({WallpaperModelLabel(wanted)}) {Missing()}, so "
                        + (string.IsNullOrEmpty(selected)
                            ? "no wallpaper model is selected — download one in Models."
                            : WallpaperModelLabel(selected) + " is selected instead."));
                return (string.IsNullOrEmpty(selected)
                        ? "no wallpaper model installed" : WallpaperModelLabel(selected),
                    string.IsNullOrEmpty(selected)
                        ? "No wallpaper model is installed yet — download one in Models." : null);
            }
        }
    }

    /// The visible half, with History already closed: the whole
    /// rerun on screen, the composer back at the top, one prominent
    /// banner naming the job and the next step, and -- when the job
    /// needs a photo and there is none -- the photo picker itself,
    /// so the next step happens instead of being described from the
    /// far corner.  Cancelling the picker leaves the banner and
    /// every setting exactly as they are.
    private async Task ApplyRerun(NativeHistoryRerun rerun, bool clearBatch)
    {
        if (clearBatch) ClearBatch(refresh: false);
        if (rerun.NeedsMask) { _mask?.Dispose(); _mask = null; }
        ApplySettings(rerun.Settings.ToJson(), rerun.Prompt);
        _leftScroll.ScrollTo(0);
        var (label, note) = RerunModel(rerun);
        string summary = NativeRerun.Summary(rerun, label);
        _pendingRerun = (rerun, summary, note);
        string source = rerun.SourceName == null ? "" : $" ({rerun.SourceName})";
        string next = !rerun.NeedsImage
            ? "Rerun ready — press Generate, or tweak anything first."
            : _input != null
                ? $"Rerun ready — using the current image ({_input.Name}). "
                    + (rerun.NeedsMask
                        ? "Paint the area again (history never copied the mask), then Generate."
                        : "Press Generate, or tweak anything first.")
                : $"Rerun ready — add the original photo again{source}"
                    + (rerun.NeedsMask
                        ? ", then paint the area again (history copied neither)."
                        : ". No stored original is available for this result.");
        // 1.6.1: a rerun with a KNOWN input replaces whatever is
        // loaded, and if that input is gone no other image is kept in
        // its place.  Edit/logo and old entries have no stored input
        // and keep the current-image/picker semantics above.
        if (NativeRerun.StoredInput(rerun) is { } storedKind)
        {
            bool loaded = false;
            try
            {
                if (storedKind == "parent" && rerun.ParentResultId is { } parent)
                {
                    var row = await _api.GetAsync("/result-data/" + parent);
                    if (NativeJson.Str(row, "file") is { } parentFile
                        && await _api.BytesAsync("/result-data/" + parent + "/png") is { } parentBytes)
                    {
                        await SetInputAsync(parentBytes, parentFile,
                            outputFile: parentFile, resultId: parent);
                        loaded = _input != null;
                        next = _input?.GenerationId != null
                            ? "Rerun ready — the parent wallpaper was loaded with its full-resolution data, replacing any image that was loaded. Press Generate, or tweak anything first."
                            : "Rerun ready — the parent PNG was loaded, but its pixels or full-resolution data no longer match, so Upscale will use the finished pixels only. Press Generate, or tweak anything first.";
                    }
                }
                else if (rerun.ResultId is { } rid)
                {
                    var stored = await _api.GetAsync("/result-data/" + rid + "/original");
                    if (NativeJson.Str(stored, "image_base64") is { } b64)
                    {
                        await SetInputAsync(Convert.FromBase64String(b64),
                            NativeJson.Str(stored, "source_name") ?? rerun.SourceName ?? "Original photo");
                        loaded = _input != null;
                        next = "Rerun ready — your stored original photo was loaded back, replacing any image that was loaded. Press Generate, or tweak anything first.";
                    }
                }
            }
            catch { /* handled below: never keep a different image */ }
            if (!loaded)
            {
                if (_input != null) ClearInput();
                next = storedKind == "parent"
                    ? "Rerun ready — the parent PNG is no longer in its recorded folder, so no other image was kept in its place. Add the parent again."
                    : $"Rerun ready — the stored original could not be loaded, so no other image was kept in its place. Add the original photo again{source}.";
            }
        }
        Status("");
        ShowBanner(NativeRerun.BannerText(next, rerun, summary, note));
        if (rerun.NeedsImage && _input == null) PickPhotos(append: false, single: true);
    }

    // ---- batch queue ----------------------------------------------------------
    // Copies of the sources plus state.json under app-data\native-batch.
    // Thumbnails are small and decoded one at a time in the background;
    // exactly one photo is read/encoded when its turn comes, so 50+
    // photos never decode at once.

    private DataGridView BuildQueueGrid()
    {
        var grid = new DataGridView
        {
            BackgroundColor = Theme.Panel, BorderStyle = BorderStyle.None,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, ReadOnly = true,
            RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            ColumnHeadersVisible = false, GridColor = NativeUi.Line,
            EnableHeadersVisualStyles = false,
        };
        grid.DefaultCellStyle.BackColor = Theme.Panel;
        grid.DefaultCellStyle.ForeColor = Theme.Text;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(61, 42, 23);
        grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
        grid.DefaultCellStyle.Font = Theme.Font(9.5f);
        grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        grid.RowTemplate.Height = 54;
        grid.Columns.Add(new DataGridViewImageColumn
        {
            Name = "thumb", Width = 82, AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            ImageLayout = DataGridViewImageCellLayout.Zoom,
            DefaultCellStyle = new DataGridViewCellStyle { NullValue = null },
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "photo", FillWeight = 42 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "state", FillWeight = 58 });
        return grid;
    }

    private void BuildQueueButtons()
    {
        Button Make(string text, Func<Task> work)
        {
            var b = NativeUi.Button(text);
            b.Click += async (_, _) => { if (!_batchRunning) await work(); };
            _queueButtons.Controls.Add(b);
            return b;
        }
        Make("Add photos", () => { PickPhotos(append: true); return Task.CompletedTask; });
        Make("Add folder", () => { PickFolder(append: true); return Task.CompletedTask; });
        Make("↑", () => { MoveSelected(-1); return Task.CompletedTask; });
        Make("↓", () => { MoveSelected(1); return Task.CompletedTask; });
        Make("Remove", () => { RemoveSelected(); return Task.CompletedTask; });
        Make("Retry failed", () => GenerateAsync(onlyFailed: true));
        Make("Reset queue", () => { ResetBatch(); return Task.CompletedTask; });
        _queueButtons.Controls.Add(_zipButton);
        var open = NativeUi.Button("Open output folder");
        open.Click += async (_, _) => await OpenOutputAsync();
        _queueButtons.Controls.Add(open);
        Make("Clear batch", () => { ConfirmClearBatch(); return Task.CompletedTask; });
    }

    private int SelectedQueueIndex() =>
        _queue.CurrentRow?.Index is { } i && i >= 0 && i < _batch.Count ? i : -1;

    private void MoveSelected(int delta)
    {
        int at = SelectedQueueIndex(), to = at + delta;
        if (at < 0 || to < 0 || to >= _batch.Count) return;
        (_batch[at], _batch[to]) = (_batch[to], _batch[at]);
        RenderQueue();
        _queue.CurrentCell = _queue.Rows[to].Cells[1];
        PersistBatch();
    }

    private void RemoveSelected()
    {
        int at = SelectedQueueIndex();
        if (at < 0) return;
        var item = _batch[at];
        _batch.RemoveAt(at);
        try { File.Delete(Path.Combine(NativeBatchStore.Dir(_root), item.StoredFile)); } catch { }
        if (_thumbs.Remove(item.Id, out var thumb)) thumb.Dispose();
        if (_batch.Count == 0) { ClearBatch(); return; }
        ShowBatch();
        PersistBatch();
    }

    private void ResetBatch()
    {
        if (_batch.Count == 0 || MessageBox.Show(this,
                "Mark every photo queued again? Finished PNGs stay in the output folder; running again makes new files.",
                Logic.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        foreach (var item in _batch)
        {
            item.CompletedOutputs.Clear(); item.ResultFiles.Clear();
            item.OutputResults.Clear(); item.Errors.Clear();
            item.OutputsDone = 0; item.Status = "queued"; item.Detail = "Queued";
            item.CurrentJobId = null; item.CurrentOutput = null;
        }
        RenderQueue();
        PersistBatch();
        Status("Queue reset: every photo will run again. Old outputs are untouched.");
    }

    private async Task AddBatchAsync(List<(string Path, string Rel)> entries, bool append)
    {
        if (append && _batch.Count == 0) _batchSeq++;
        if (!append)
        {
            if (_savedBatchKept && MessageBox.Show(this,
                    "A saved batch queue is still on disk from last time. Starting this new batch replaces it (finished PNGs stay in the output folder). Replace it?",
                    Logic.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            _savedBatchKept = false;
            ClearBatch(refresh: false, deleteSaved: true);
            _input?.Bitmap?.Dispose(); _input = null;
            _mask?.Dispose(); _mask = null;
        }
        Status("Copying the queue in for resume, one photo at a time…");
        var dir = NativeBatchStore.Dir(_root);
        var added = new List<NativeBatchItem>();
        var failures = new List<string>();
        await Task.Run(() =>
        {
            Directory.CreateDirectory(Path.Combine(dir, "files"));
            foreach (var (path, rel) in entries)
            {
                var item = new NativeBatchItem
                {
                    Rel = rel,
                    Name = rel == "Pasted image.png" ? rel : Path.GetFileName(path),
                };
                item.StoredFile = Path.Combine("files",
                    item.Id + Path.GetExtension(path).ToLowerInvariant());
                try
                {
                    File.Copy(path, Path.Combine(dir, item.StoredFile), overwrite: false);
                    added.Add(item);
                }
                catch (Exception e) { failures.Add(rel + ": " + e.Message); }
            }
        });
        if (added.Count == 0)
        {
            Status("None of those photos could be copied in. " + string.Join(" · ", failures));
            return;
        }
        _modelGuidanceEngaged = true;
        _pendingRerun = null;   // a queue is not the one result being rerun
        _batch.AddRange(added);
        if (_tool == "mask_edit")   // a painted area is one image only
        {
            RememberPrompt();
            _tool = null;
            RestorePrompt("edit", "whole");
        }
        ApplyUpscaleDefault();   // a new queue defaults to 2x, never forced 7680
        ShowBatch();
        PersistBatch();
        Status(failures.Count > 0
            ? $"{added.Count} photos queued; {failures.Count} could not be copied ({string.Join(" · ", failures)})."
            : $"{_batch.Count} photos in the batch. Same job for every photo, one at a time — keep this window open while it works.");
        await RefreshRouteAsync();
    }

    private void ShowBatch()
    {
        _queuePanel.Visible = _batch.Count > 0;
        _queueTitle.Text = NativeBatchCounts.For(_batch).Title;
        _queueNote.Text = "Saved automatically. Finished photos are skipped if you come back later; keep this window open while it runs.";
        _drop.Show(null, $"{_batch.Count} photos in the batch",
            "Same job for every photo, one at a time.");
        FillOutputs(SelectedKey(_output) ?? "auto");
        UpdateToolUi();
        RenderQueue();
        LayoutAll();
    }

    private void ClearBatch(bool refresh = true, bool deleteSaved = true)
    {
        _batch = new List<NativeBatchItem>();
        _batchSeq++;
        _thumbSeq++;
        _inputSeq++;
        foreach (var thumb in _thumbs.Values) thumb.Dispose();
        _thumbs.Clear();
        if (deleteSaved) NativeBatchStore.Clear(_root);
        _queuePanel.Visible = false;
        _batchHeadline.Text = ""; _batchDetail.Text = "";
        if (_input == null) _drop.Show(null, null, null);
        UpdateToolUi();
        if (refresh)
        {
            FillOutputs(SelectedKey(_output) == "original" && _input == null
                ? "auto" : SelectedKey(_output) ?? "auto");
            LayoutAll();
            _ = RefreshRouteAsync();
        }
    }

    private void RenderQueue()
    {
        _queue.Rows.Clear();
        for (int i = 0; i < _batch.Count; i++)
        {
            var item = _batch[i];
            int row = _queue.Rows.Add(
                _thumbs.TryGetValue(item.Id, out var thumb) ? thumb : null,
                $"{i + 1}. {item.Rel}", item.Detail);
            _queue.Rows[row].Height = S(58);
            _queue.Rows[row].Cells[1].ToolTipText = item.Rel;
            _queue.Rows[row].Cells[2].ToolTipText = item.Detail;
            StyleQueueRow(row, item);
        }
        _queueTitle.Text = NativeBatchCounts.For(_batch).Title;
        var files = _batch.SelectMany(i => i.ResultFiles).Distinct().Count();
        _zipButton.Enabled = files > 0;
        _zipButton.Text = files > 0 ? $"Download all ZIP ({files} files)" : "Download all ZIP";
        _ = LoadThumbsAsync();
    }

    private void StyleQueueRow(int row, NativeBatchItem item)
    {
        if (row < 0 || row >= _queue.Rows.Count) return;
        _queue.Rows[row].Cells[2].Style.ForeColor = item.Status switch
        {
            "done" => NativeUi.Good,
            "failed" or "partial" => NativeUi.Bad,
            "running" => NativeUi.Accent2,
            _ => Theme.Muted,
        };
    }

    private void SetItemStatus(NativeBatchItem item, string status, string? detail = null)
    {
        item.Status = status;
        if (detail != null) item.Detail = detail;
        int row = _batch.IndexOf(item);
        if (row >= 0 && row < _queue.Rows.Count)
        {
            _queue.Rows[row].Cells[2].Value = item.Detail;
            _queue.Rows[row].Cells[2].ToolTipText = item.Detail;
            StyleQueueRow(row, item);
            if (status == "running" && _queue.RowCount > 0)
                _queue.FirstDisplayedScrollingRowIndex = Math.Max(0, row - 1);
        }
        PersistBatch();
    }

    private async Task LoadThumbsAsync()
    {
        var seq = ++_thumbSeq;
        foreach (var item in _batch.ToList())
        {
            if (seq != _thumbSeq || IsDisposed) return;
            if (_thumbs.ContainsKey(item.Id)) continue;
            var path = Path.Combine(NativeBatchStore.Dir(_root), item.StoredFile);
            // One photo at a time; a WebP thumbnail comes back small from
            // the backend instead of crossing at full size.
            Bitmap? thumb = null;
            try { thumb = await DecodeAnyAsync(await File.ReadAllBytesAsync(path), 128, 96); }
            catch { }
            if (thumb == null || seq != _thumbSeq || IsDisposed) { thumb?.Dispose(); continue; }
            // A grid cell cannot paint behind its image, so a really
            // transparent thumbnail carries its checkerboard with it.
            thumb = await Task.Run(() => NativeImages.CheckerboardIfTransparent(thumb));
            if (seq != _thumbSeq || IsDisposed) { thumb.Dispose(); continue; }
            _thumbs[item.Id] = thumb;
            int row = _batch.IndexOf(item);
            if (row >= 0 && row < _queue.Rows.Count) _queue.Rows[row].Cells[0].Value = thumb;
        }
    }

    private void PersistBatch()
    {
        if (_batch.Count == 0) return;
        try
        {
            var snapshot = CaptureConcreteSettings();
            // Pin the queue's own pick live as well: a pack removed
            // later must not rewrite this queue on its next save.
            if (snapshot.Action == "logo") _logoModelPick = snapshot.LogoModel;
            else if (snapshot.Action == "create")
                _createModelPick = snapshot.CreateModel;
            else if (snapshot.Action is "edit" or "auto")
            {
                _editModelPick = snapshot.EditModel;
                _createModelPick = snapshot.CreateModel;
            }
            NativeBatchStore.Save(_root, new NativeBatchState
            {
                Prompt = _prompt.Text,
                Settings = snapshot.ToJson(),
                Items = _batch,
            });
        }
        catch (Exception e)
        {
            _log.Write("Batch state save failed: " + e);
            _queueNote.Text = $"This queue could NOT be saved for resume ({e.Message}). It still works now, but keep this window open — closing it loses the queue.";
        }
    }

    private void OfferResume()
    {
        var state = NativeBatchStore.Load(_root);
        if (state == null) return;
        int done = state.Items.Count(i => i.Status == "done");
        int failed = state.Items.Count(i => i.Status is "failed" or "partial");
        using var form = new Form();
        NativeUi.StyleDialog(form, "Saved batch queue", 580, 250);
        var text = NativeUi.Text(
            $"A saved batch queue is on disk: {state.Items.Count} photos, {done} already done"
            + (failed > 0 ? $", {failed} failed or partial" : "")
            + ". Resume it? Finished photos are skipped, Retry failed reruns only the failures, and the prompt and settings come back with it.",
            10.5f);
        text.Dock = DockStyle.Top; Ui.LogicalPadding(text, new Padding(18, 16, 18, 0));
        text.TextAlign = ContentAlignment.TopLeft;
        var row = NativeUi.Row(DockStyle.Bottom, new Padding(16, 8, 16, 14));
        string choice = "later";
        Button Make(string label, string value, bool primary = false)
        {
            var b = NativeUi.Button(label, primary);
            b.Click += (_, _) => { choice = value; form.Close(); };
            row.Controls.Add(b);
            return b;
        }
        Make("Resume queue", "resume", primary: true);
        Make("Not now", "later");
        Make("Discard saved queue", "discard");
        form.Controls.Add(row);
        form.Controls.Add(text);
        form.ShowDialog(this);

        if (choice == "discard") { NativeBatchStore.Clear(_root); return; }
        if (choice != "resume") { _savedBatchKept = true; return; }

        _batch = state.Items;
        _batchSeq++;
        foreach (var item in _batch)
            if (item.Status == "running")
            {
                item.Status = "queued";
                item.Detail = item.CurrentJobId != null
                    ? "Interrupted — its recorded job will be picked up first, so a finished result is not generated again"
                    : "Interrupted when the window closed — will run again";
            }
        FillOutputs("auto");
        ApplySettings(state.Settings, state.Prompt, legacy: true);
        ShowBatch();
        Status($"Restored the saved batch queue: {_batch.Count} photos, {done} already done (skipped on Generate)"
            + (failed > 0 ? $", {failed} failed or partial (Retry failed)" : "")
            + ". Prompt and settings came back with it.");
        _ = RefreshRouteAsync();
    }

    // ---- results ---------------------------------------------------------------

    private void AddFailure(string title, string message)
    {
        _resultsEmpty.Visible = false;
        var label = new ResponsiveLabel
        {
            AutoSize = false, Font = Theme.Font(9.5f), ForeColor = NativeUi.Bad,
            BackColor = Color.FromArgb(56, 32, 28), Padding = Ui.Scale(this, new Padding(12, 9, 12, 9)),
            Text = title + " failed — skipped, the batch carried on.\r\n" + message,
            TextAlign = ContentAlignment.TopLeft, Margin = new Padding(0, 0, 0, S(10)),
        };
        label.Width = Math.Max(S(180), _results.Width - S(4));
        label.Tag = "failure";
        _results.Controls.Add(label);
        // Top of the list, where the newest card stands: a failure
        // the user has to scroll down to find is one they never see,
        // and nothing may scroll the view away from the top.
        _results.Controls.SetChildIndex(label,
            _results.Controls.GetChildIndex(_resultsEmpty) + 1);
        // Failures are capped like cards: a bad 2,000-photo night
        // must not leave 2,000 live labels either.  Newest first, so
        // the oldest are at the end.  The queue and its saved errors
        // remain the full record.
        var failures = _results.Controls.Cast<Control>()
            .Where(c => (string?)c.Tag == "failure").ToList();
        foreach (var old in failures.TakeLast(NativeResultCard.CardsToTrim(failures.Count)))
        {
            _results.Controls.Remove(old);
            old.Dispose();
        }
        _resultsLayoutKey = null;
        LayoutRight();
        _resultsScroll.SyncScrollbars(0);
    }

    /// One built card and the parts its thumbnail still has to fill.
    private sealed record ResultCardParts(
        NativeCard Card, NativeImagePreview Picture, Label Meta, string File);

    /// One restored result whose card is not built yet (2.2.4):
    /// everything the one card builder needs, kept from the
    /// restore selection so the deferred build is the same build.
    private sealed record PendingRestored(JsonObject Card, BeforeSource? Before,
        string RouteKind, string? MetaLine, bool Favorite);

    /// The one result-card builder, session and restored alike
    /// (1.6.2): a card put back from History gets the same picture
    /// well, checkerboard, buttons and per-record output folder as
    /// the card the job made, because it is the same code -- only
    /// the date/prompt line a run heading would have carried, and
    /// a stored original in place of in-window bytes, differ.  The
    /// caller places the card and loads its thumbnail, so launch
    /// can build a whole block and lay it out once.
    private ResultCardParts BuildResultCard(JsonObject result, BeforeSource? before,
        string routeKind, string? metaLine = null, bool restored = false)
    {
        var file = NativeJson.Str(result, "file") ?? "";
        var card = new NativeCard
        {
            Width = Math.Max(S(180), _results.Width - S(4)),
            Margin = new Padding(0, 0, 0, S(12)),
            Tag = file,   // how a History delete finds this card again
            ImageSize = NativeJson.Size(result["final_file_resolution"]),
            Identity = NativeHistoryRestore.IdentityKeys(result),
            Restored = restored,
        };
        // What the backend says it made outranks the route this
        // window asked for, for the one kind with a card of its own.
        string kind = NativeJson.Str(result, "kind") == "logo" ? "logo" : routeKind;
        string final = NativeJson.SizeText(result["final_file_resolution"]).Replace("x", " × ");
        string cardTitle = kind switch
        {
            "extend" => "Wallpaper", "mask_edit" => "Painted edit",
            "background" => "Transparent PNG", "upscale" => "Upscaled",
            "logo" => "Cut out a logo  ·  transparent PNG",
            "create" => "Created image", "result" => "Result", _ => "Edited image",
        } + (final != "" ? "  ·  " + final : "");
        var title = new PanLineLabel(cardTitle);
        title.Name = "e1-title";
        string fullMeta = file
            + (string.IsNullOrWhiteSpace(metaLine) ? "" : "\r\n" + metaLine)
            + "\r\n" + NativeText.ResultMeta(result);
        var meta = new PanLineLabel { ForeColor = Theme.Muted };
        meta.Name = "e1-meta";
        // Any really transparent result gets the checkerboard, not
        // only a background cutout: an upscaled transparent logo is
        // the case that showed glitch bars (panhead2016, 2026-12-14).
        var picture = new NativeImagePreview
        {
            Name = "e1-picture",
            BackColor = E1.PictureWell, Cursor = Cursors.Hand,
        };
        var actions = NativeUi.Row(DockStyle.Bottom);

        Button Make(string text, Func<Task> work, bool danger = false)
        {
            var b = NativeUi.Button(text, danger: danger);
            b.Click += async (_, _) =>
            {
                try { await work(); }
                catch (Exception e) { Status(e.Message); }
            };
            actions.Controls.Add(b);
            // recorded after card exists below via Tag list on actions
            var list = actions.Tag as List<(string, Func<Task>, bool)> ?? new();
            list.Add((text, work, danger)); actions.Tag = list;
            return b;
        }
        // An empty-string id is no id: it must not block the record id.
        string? resultId = NativeJson.Str(result, "result_id") is { Length: > 0 } rid
            ? rid : NativeJson.Str(result, "history_id");
        Make("Use as next input", () => UseAsInputAsync(file, resultId));
        Make("Upscale", () => UpscaleChoiceAsync(file, resultId, NativeJson.Size(result["final_file_resolution"])));
        if (before != null && kind != "create")
        {
            Make("Before / after", () => CompareAsync(result, before));
        }
        Make("Set as wallpaper", () => SetWallpaperAsync(file));
        Make("Open output folder", () => OpenOutputAsync(NativeJson.Str(result, "output_dir")));
        Make("Save a copy…", () => SaveCopyAsync(file));
        // The opaque stage-1 picture, kept as the fallback when the
        // cutout ate an edge.  Named for what it is, never as
        // another transparent version -- the card's own PNG is that.
        if (kind == "logo" && NativeJson.Str(result, "intermediate_file") is { Length: > 0 } intermediate)
            Make(NativeEditModel.IntermediateLabel(result) + "…", () => SaveCopyAsync(intermediate));
        else if (NativeJson.Str(result, "transparent_file") is { Length: > 0 } transparent)
            Make("Transparent (best-effort)…", () => SaveCopyAsync(transparent));
        // Quiet, last, and red only in its text: history entry and
        // the actual PNG, one confirmation (panhead2016, 2026-12-14).
        if (file != "")
            Make("Delete", async () => await DeleteResultAsync(
                this, file, NativeJson.Str(result, "history_id"),
                kind == "logo"
                    && NativeJson.Str(result, "intermediate_file") is { Length: > 0 }),
                danger: true);

        if (actions.Tag is List<(string, Func<Task>, bool)> recorded) card.Actions = recorded;
        card.TitleText = cardTitle; card.MetaText = fullMeta; card.FileName = file;
        // E1 card words: "Ultrawide wallpaper" over "3754 × 1056 · Qwen".
        // The full record stays in TitleText/MetaText for the full-size view.
        string outputKey = NativeJson.Str(result, "output") ?? NativeJson.Str(result, "preset") ?? "";
        title.Text = kind == "extend" ? outputKey switch
        {
            "iphone" => "iPhone wallpaper", "ipad" => "iPad wallpaper",
            "ultrawide" => "Ultrawide wallpaper", "mac" => "Mac wallpaper",
            "3840" => "3840 × 2160 wallpaper", "2560" => "2560 × 1440 wallpaper",
            "1920" => "1920 × 1080 wallpaper", _ => "Wallpaper",
        } : cardTitle.Split('·')[0].Trim();
        string model = NativeJson.Str(result, "model") ?? "";
        string shortModel = model.Contains("Qwen") ? "Qwen"
            : model.Contains("Klein") ? "Klein"
            : model.Contains("FLUX") ? "FLUX Fill"
            : model.Contains("RealESRGAN") ? "RealESRGAN"
            : model.Contains("Remacri") ? "Remacri"
            : model.Contains("BiRefNet") ? "BiRefNet" : model;
        meta.Text = string.Join(" · ", new[] { final, shortModel }.Where(v => v != ""));
        card.DisplayTitle = title.Text;
        card.Kind = kind; card.Result = result; card.Before = before; card.Picture = picture;
        card.Favorite = _favorites.Contains(file) || (resultId != null && _favorites.Contains(resultId));
        // F1b: five main buttons on the tile, plus ···.  Every one is
        // the same recorded work the old inspector and right-click
        // menu ran; Before/after is simply not built when there is no
        // before picture, and LayoutCard reflows the two rows.
        var tile = new List<(string Label, Func<Task>? Work)>();
        Func<Task>? Recorded(string text) =>
            card.Actions.FirstOrDefault(a => a.Text == text).Work;
        tile.Add(("Upscale", Recorded("Upscale")));
        if (Recorded("Before / after") is { } compare) tile.Add(("Before/after", compare));
        tile.Add(("Open folder", Recorded("Open output folder")));
        tile.Add(("Save a copy", Recorded("Save a copy…")));
        tile.Add(("Use as next input", Recorded("Use as next input")));
        tile.Add(("···", null));
        for (int i = 0; i < tile.Count; i++)
        {
            var (label, work) = tile[i];
            var b = NativeUi.Button(label);
            b.AutoSize = false;   // or WinForms snaps the row height back and rows overlap
            b.Name = $"tile-{i}";
            if (label == "Upscale") b.BackColor = Theme.Surface2;
            if (work == null)
                b.Click += (_, _) => { _selectedCard = card; ShowTileMenu(card, b); };
            else
                b.Click += async (_, _) =>
                {
                    _selectedCard = card;
                    try { await work(); }
                    catch (Exception e) { Status(e.Message); }
                };
            card.Controls.Add(b);
        }
        card.Controls.Add(picture);
        card.Controls.Add(actions);
        card.Controls.Add(meta);
        card.Controls.Add(title);
        // The picture is the View button.  No inspector, no right-click
        // menu: right-clicking a tile does nothing at all.
        picture.Click += (_, _) => { _selectedCard = card; ShowFullSize(card); };
        card.Click += (_, _) => _selectedCard = card;
        title.Click += (_, _) => _selectedCard = card;
        meta.Click += (_, _) => _selectedCard = card;
        return new ResultCardParts(card, picture, meta, file);
    }

    private void AddResult(JsonObject result, BeforeSource? before, string routeKind)
    {
        _resultsEmpty.Visible = false;
        // One result, one card: a file handed back again -- a
        // resumed job returning what launch already restored, a
        // poll racing the restore -- replaces the card it finds
        // instead of doubling it, so the fresh card (with this
        // session's before picture) stands under its own run.
        var keys = NativeHistoryRestore.IdentityKeys(result);
        if (keys.Length > 0)
        {
            foreach (var same in _results.Controls.OfType<NativeCard>()
                         .Where(c => NativeHistoryRestore.SameResult(c.Identity, keys)).ToList())
            {
                _results.Controls.Remove(same);
                same.Dispose();
            }
            // A deferred twin goes too (2.2.4): the fresh card
            // stands under its own run, and the restore record
            // must not build a second one when its slot nears.
            _pendingRestored.RemoveAll(p =>
                NativeHistoryRestore.SameResult(
                    NativeHistoryRestore.IdentityKeys(p.Card), keys));
        }
        var parts = BuildResultCard(result, before, routeKind);
        parts.Card.IsNew = true;
        _selectedCard = parts.Card;
        _results.Controls.Add(parts.Card);
        _results.Controls.SetChildIndex(parts.Card, _results.Controls.GetChildIndex(_resultsEmpty) + 1);
        RemoveProgressTile();
        ShowComplete(parts.Card);
        TrimResultCards();
        // Add-one/trim-one leaves the control count unchanged, so
        // the geometry key alone would wrongly skip restacking and
        // leave the newest card unplaced.
        _resultsLayoutKey = null;
        LayoutRight();
        _resultsScroll.SyncScrollbars(0);
        _ = LoadCardThumbAsync(parts, fullFallback: true);
    }

    /// The latest 60 cards stay on screen; every PNG and every
    /// history entry stays regardless.  A 2,000-photo batch must
    /// not become 2,000 live picture controls.
    private void TrimResultCards()
    {
        // Deferred records are the pane's oldest (2.2.4): they are
        // trimmed first, before any built card is touched.
        int excess = NativeResultCard.CardsToTrim(
            _results.Controls.OfType<NativeCard>().Count() + _pendingRestored.Count);
        if (excess > 0 && _pendingRestored.Count > 0)
        {
            int drop = Math.Min(excess, _pendingRestored.Count);
            _pendingRestored.RemoveRange(_pendingRestored.Count - drop, drop);
            excess -= drop;
        }
        // Newest first, so the oldest cards are at the end.
        foreach (var old in _results.Controls.OfType<NativeCard>()
                     .TakeLast(NativeResultCard.CardsToTrim(
                         _results.Controls.OfType<NativeCard>().Count())).ToList())
        {
            _results.Controls.Remove(old);
            old.Dispose();
        }
        PruneRestoredHeading();
    }

    /// The Earlier results heading stands only while an earlier
    /// result does: trimmed or deleted away, it must not be left
    /// titling this session's own work.
    private void PruneRestoredHeading()
    {
        // Deferred records are restored results too (2.2.4): the
        // heading stands while any of them is still to come.
        if (_pendingRestored.Count > 0) return;
        if (_results.Controls.OfType<NativeCard>().Any(c => c.Restored)) return;
        foreach (var heading in _results.Controls.Cast<Control>()
                     .Where(c => (string?)c.Tag == "restored-title").ToList())
        {
            _results.Controls.Remove(heading);
            heading.Dispose();
        }
    }

    /// One card's preview, decoded and judged for real transparency
    /// off the UI thread.  A session card may fall back to the
    /// full-size file; a restored block never does -- 60 full-size
    /// PNGs because a thumbnail failed is the hang launch must not
    /// have.  No preview is said on the card itself, never left as
    /// a silent blank well.
    private async Task LoadCardThumbAsync(ResultCardParts parts, bool fullFallback)
    {
        var bytes = await _api.ThumbAsync(parts.File)
            ?? (fullFallback ? await _api.OutputAsync(parts.File) : null);
        var shown = bytes == null ? (Bitmap: (Bitmap?)null, Transparent: false)
            : await Task.Run(() =>
            {
                var bitmap = NativeImages.Decode(bytes);
                return (Bitmap: bitmap,
                    Transparent: bitmap != null && NativeImages.HasTransparency(bitmap));
            });
        if (IsDisposed || !IsHandleCreated) { shown.Bitmap?.Dispose(); return; }
        BeginInvoke(() =>
        {
            if (parts.Picture.IsDisposed) { shown.Bitmap?.Dispose(); return; }
            if (shown.Bitmap != null)
            {
                parts.Picture.SetImage(shown.Bitmap, shown.Transparent);
                return;
            }
            parts.Meta.Text += "  ·  Preview could not be loaded — the file may be corrupt or gone.";
            _resultsLayoutKey = null;   // the card grew a line; restack once
            LayoutRight();
        });
    }

    /// History back into the pane at launch (1.6.2), off the launch
    /// path: one /history read (bounded retries for a backend still
    /// settling, then a plain line and the empty pane History itself
    /// can still fill), the selection judged off the UI thread, and
    /// the whole block built and laid out in one pass -- never a
    /// card, a relayout and a repaint per record.  Thumbnails follow
    /// behind, newest first and three at a time, so the cards on
    /// screen fill first and a cold thumbnail cache is not 60
    /// full-size decodes at once.
    private async Task RestoreResultsAsync()
    {
        if (_restoreStarted) return;
        _restoreStarted = true;
        // Fetch, parse and selection all off the UI thread: 5,000
        // records are megabytes of JSON, and parsing them where the
        // window paints is a launch hang however few cards follow.
        var (plan, failure) = await Task.Run(async () =>
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    var data = await _api.GetAsync("/history");
                    return (Plan: (NativeRestorePlan?)NativeHistoryRestore.Select(
                        (NativeJson.Arr(data, "history") ?? new JsonArray())
                            .OfType<JsonObject>()), Failure: (string?)null);
                }
                catch (Exception e)
                {
                    _log.Write("History restore failed: " + e.Message);
                    if (attempt >= 3) return (Plan: null, Failure: e.Message);
                    await Task.Delay(750 * attempt);
                }
            }
        });
        if (IsDisposed) return;
        if (plan == null)
        {
            if (!_results.Controls.OfType<NativeCard>().Any())
                Status("Earlier results could not be put back in this pane — History still has them. "
                    + failure);
            return;
        }
        if (plan.Cards.Count == 0) return;

        // The selection's survivors, decided on records alone
        // (2.2.4): the session-twin and removed checks used to run
        // against built cards; a record's identity keys are the
        // same values its built card carries, so the decision is
        // the same decision, made before anything is constructed.
        var existing = _results.Controls.OfType<NativeCard>().ToList();
        var picked = _historyCleared ? new List<JsonObject>()
            : plan.Cards.Where(card =>
            {
                var keys = NativeHistoryRestore.IdentityKeys(card);
                return !existing.Any(e => NativeHistoryRestore.SameResult(e.Identity, keys))
                    && !keys.Any(_removedResults.Contains);
            }).ToList();
        int room = NativeResultCard.MaxCards - existing.Count;
        if (room > 0 && picked.Count > room) picked = picked.Take(room).ToList();   // newest kept
        else if (room <= 0) picked.Clear();
        if (picked.Count == 0) return;

        // Only the launch window is built now (2.2.4): the rows
        // the viewport shows plus one of lookahead.  The rest wait
        // as records; the layout reserves their grid slots, so the
        // pane stands at its full restored height from the first
        // frame and scrolling builds them as their slots approach.
        int cols = Math.Clamp((int)Math.Round(Math.Max(1, _resultsScroll.ClientSize.Width
            - D(56) - Math.Max(D(56), SystemInformation.VerticalScrollBarWidth + D(12)))
            / (double)D(940)), 1, 5);
        int window = NativeResultCard.RestoreWindowCards(
            _resultsScroll.ClientSize.Height, D(797) + D(36), cols);
        var first = picked.Take(window).ToList();
        _pendingRestored.AddRange(picked.Skip(window).Select(card => new PendingRestored(
            card,
            NativeHistoryRestore.StoredOriginalId(card) is { } storedId
                ? new BeforeSource { StoredResultId = storedId } : null,
            NativeJson.Str(card, "kind") ?? "result",
            NativeHistoryRestore.MetaLine(card),
            _favorites.Contains(NativeJson.Str(card, "file") ?? "")
                || _favorites.Contains(NativeJson.Str(card, "result_id") ?? "")
                || _favorites.Contains(NativeJson.Str(card, "history_id") ?? ""))));

        // Built a few at a time with the window breathing between
        // chunks, and none of them on screen yet: the cards are
        // hundreds of controls, and launch must stay usable while
        // they are made, then see them land in one layout pass.
        var built = new List<(JsonObject Card, ResultCardParts Parts)>();
        int seen = 0;
        foreach (var card in first)
        {
            try
            {
                built.Add((card, BuildResultCard(card,
                    NativeHistoryRestore.StoredOriginalId(card) is { } stored
                        ? new BeforeSource { StoredResultId = stored } : null,
                    NativeJson.Str(card, "kind") ?? "result",
                    NativeHistoryRestore.MetaLine(card), restored: true)));
            }
            catch (Exception e)
            {
                // One damaged record costs its own card, never the pane.
                _log.Write("History restore skipped a card: " + e.Message);
            }
            if (++seen % 10 == 0) await Task.Yield();
            if (IsDisposed) return;
        }
        // A removal that landed while the window was building
        // still wins -- the restore never resurrects it.
        if (_historyCleared)
        {
            foreach (var b in built) b.Parts.Card.Dispose();
            _pendingRestored.Clear();
            return;
        }
        foreach (var b in built.Where(b =>
                     b.Parts.Card.Identity.Any(_removedResults.Contains)).ToList())
        {
            b.Parts.Card.Dispose();
            built.Remove(b);
        }
        _pendingRestored.RemoveAll(p =>
            NativeHistoryRestore.IdentityKeys(p.Card).Any(_removedResults.Contains));
        if (built.Count == 0 && _pendingRestored.Count == 0) return;
        var parts = built.Select(b => b.Parts).ToList();

        bool hadSession = _results.Controls.Cast<Control>()
            .Any(c => !ReferenceEquals(c, _resultsEmpty) && c.Visible);
        int scrollY = _resultsScroll.ScrollY;
        _resultsEmpty.Visible = false;
        // E1: no "Earlier results" heading in the grid -- the header
        // already says latest 60 restored.  A skipped-missing count is
        // the one fact worth surfacing, in that same subline.
        if (plan.MissingSkipped > 0)
            _resultsSub.Text = (plan with { Cards = picked }).Note;
        var block = new List<Control>();
        block.AddRange(parts.Select(p => (Control)p.Card));
        _results.SuspendLayout();
        try
        {
            _results.Controls.AddRange(block.ToArray());
            // Newest first overall: this session's cards (newest)
            // stay on top, the restored block goes below them,
            // itself newest first down to oldest at the bottom.
            int at = _results.Controls.Cast<Control>()
                .Where(c => !ReferenceEquals(c, _resultsEmpty) && !block.Contains(c))
                .Select(c => _results.Controls.GetChildIndex(c))
                .DefaultIfEmpty(_results.Controls.GetChildIndex(_resultsEmpty)).Max() + 1;
            for (int i = 0; i < block.Count; i++)
                _results.Controls.SetChildIndex(block[i], at + i);
        }
        finally { _results.ResumeLayout(false); }
        _resultsLayoutKey = null;
        LayoutRight();   // one pass for the whole block
        // Restored block lands below session work, so the view
        // does not move; with no session work the newest restored
        // result is top-left and the pane starts at the top.
        _resultsScroll.SyncScrollbars(hadSession ? scrollY : 0);

        using var gate = new SemaphoreSlim(3);
        await Task.WhenAll(parts.Select(async part =>   // newest thumbnails first
        {
            await gate.WaitAsync();
            try { await LoadCardThumbAsync(part, fullFallback: false); }
            finally { gate.Release(); }
        }));
        MaybeMaterializeRestored();
    }

    /// Remove record only / Clear history list, on the pane's side:
    /// restored cards for records that are gone go (this session's
    /// own cards stay -- they were never History's to title), and a
    /// restore still loading is told, so it cannot put them back.
    private void HistoryRecordRemoved(string? id)
    {
        if (id == null) _historyCleared = true;
        else _removedResults.Add("id:" + id.Trim().ToLowerInvariant());
        foreach (var card in _results.Controls.OfType<NativeCard>()
                     .Where(c => c.Restored && (id == null
                         || c.Identity.Any(_removedResults.Contains))).ToList())
        {
            _results.Controls.Remove(card);
            card.Dispose();
        }
        // Deferred records for gone entries go too (2.2.4), so
        // their slots leave the pane now, not at the next scroll.
        if (id == null) _pendingRestored.Clear();
        else _pendingRestored.RemoveAll(p =>
            NativeHistoryRestore.IdentityKeys(p.Card).Any(_removedResults.Contains));
        PruneRestoredHeading();
        if (_pendingRestored.Count == 0 && !_results.Controls.Cast<Control>()
                .Any(c => !ReferenceEquals(c, _resultsEmpty) && c.Visible))
            _resultsEmpty.Visible = true;
        _resultsLayoutKey = null;
        LayoutRight();
    }

    /// Build deferred restored cards whose reserved slots have
    /// come within one row of the viewport (2.2.4), a chunk at a
    /// time, until the built pane reaches the scroll position.
    /// Called when a restore lands, when the results pane
    /// scrolls, and after every right-side layout; the guard
    /// keeps the layout a chunk triggers from starting the next
    /// chunk inside itself -- the loop here does that instead.
    private void MaybeMaterializeRestored()
    {
        if (_materializingRestored || IsDisposed) return;
        _materializingRestored = true;
        try
        {
            while (_pendingRestored.Count > 0 && !IsDisposed)
            {
                // The last visible built restored card, in content
                // coordinates: the pane is materialised far enough
                // once its bottom edge is a full row past the
                // viewport's bottom edge.
                int reach = -1;
                bool anyBuiltRestored = false;
                foreach (var card in _results.Controls.OfType<NativeCard>())
                {
                    if (!card.Restored) continue;
                    anyBuiltRestored = true;
                    if (card.Visible) reach = Math.Max(reach, card.Bottom);
                }
                if (reach < 0)
                {
                    // Nothing restored on screen to measure from:
                    // build one chunk when nothing restored is built
                    // yet, or when the favorites filter is hiding
                    // every built one (its favorites may be waiting
                    // in the deferred records).  Otherwise a layout
                    // is still coming and will ask again.
                    if (anyBuiltRestored && !_favoritesOnly.On) return;
                }
                else if (reach > _resultsScroll.ScrollY
                         + _resultsScroll.ClientSize.Height + D(797) + D(36))
                    return;
                if (!MaterializeRestoredChunk()) return;
            }
        }
        finally { _materializingRestored = false; }
    }

    /// Build the next chunk of deferred restored cards at the
    /// pane's tail -- the same builder, the same order, the same
    /// thumbnail route as the launch window.  False when a build
    /// failed outright, so the caller stops instead of spinning.
    private bool MaterializeRestoredChunk()
    {
        // Removals win over deferred builds (2.2.4): a record
        // deleted or cleared while its card was still a record
        // never gets built.
        if (_historyCleared) { _pendingRestored.Clear(); return false; }
        _pendingRestored.RemoveAll(p =>
            NativeHistoryRestore.IdentityKeys(p.Card).Any(_removedResults.Contains));
        if (_pendingRestored.Count == 0) return false;
        var parts = new List<ResultCardParts>();
        foreach (var pending in _pendingRestored.Take(8).ToList())
        {
            _pendingRestored.Remove(pending);
            try
            {
                var built = BuildResultCard(pending.Card, pending.Before,
                    pending.RouteKind, pending.MetaLine, restored: true);
                built.Card.Visible = !_favoritesOnly.On || built.Card.Favorite;
                _results.Controls.Add(built.Card);
                parts.Add(built);
            }
            catch (Exception e)
            {
                // One damaged record costs its own card, never the pane.
                _log.Write("History restore skipped a card: " + e.Message);
            }
        }
        if (parts.Count == 0) return _pendingRestored.Count == 0;
        _resultsLayoutKey = null;
        LayoutRight();
        _ = LoadRestoredThumbsAsync(parts);
        return true;
    }

    private async Task LoadRestoredThumbsAsync(List<ResultCardParts> parts)
    {
        using var gate = new SemaphoreSlim(3);
        await Task.WhenAll(parts.Select(async part =>
        {
            await gate.WaitAsync();
            try { await LoadCardThumbAsync(part, fullFallback: false); }
            finally { gate.Release(); }
        }));
    }

    /// Delete one finished result everywhere it lives, in one
    /// confirmation: the backend removes the history entry and the
    /// actual output PNG (a file already missing still removes the
    /// history; a locked file is a plain error and nothing here
    /// changes), then the card, any batch/ZIP reference and -- when
    /// the output was the current input -- the input follow.  The
    /// result card and the History dialog share this one path, so
    /// they can never disagree about what Delete means.
    private async Task<bool> DeleteResultAsync(IWin32Window owner, string file, string? historyId,
        bool hasIntermediate = false)
    {
        if (MutationBlock() is { } blocked) { Status(blocked); return false; }
        bool isInput = _input?.OutputFile == file;
        if (MessageBox.Show(owner, NativeDelete.ConfirmText(file, isInput, hasIntermediate),
                Logic.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return false;
        JsonObject answer;
        try { answer = await _api.PostAsync("/delete-result", NativeDelete.Body(file, historyId)); }
        catch (Exception e)
        {
            // Plain, in front of whichever window asked, and the card
            // stays exactly where it was.
            MessageBox.Show(owner, e.Message, Logic.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        int scrollY = _resultsScroll.ScrollY;
        _removedResults.Add(!string.IsNullOrWhiteSpace(historyId)
            ? "id:" + historyId!.Trim().ToLowerInvariant()
            : "file:" + file.Trim().ToLowerInvariant());
        // This record's card, by id when one is known: a same-named
        // card from another folder is a different result and stays.
        // The name fallback is only for a card with no id at all --
        // with an id known and no card matching it, the same-named
        // card on screen is the other folder's (review, 2026-12-16).
        var doomed = _results.Controls.OfType<NativeCard>()
            .Where(c => !string.IsNullOrWhiteSpace(historyId)
                && c.Identity.Contains("id:" + historyId!.Trim().ToLowerInvariant()))
            .ToList();
        if (doomed.Count == 0 && string.IsNullOrWhiteSpace(historyId))
            doomed = _results.Controls.OfType<NativeCard>()
                .Where(c => (string?)c.Tag == file).ToList();
        foreach (var card in doomed)
        {
            _results.Controls.Remove(card);
            card.Dispose();
        }
        // A deferred record for this same result goes too (2.2.4).
        _pendingRestored.RemoveAll(p =>
            NativeHistoryRestore.IdentityKeys(p.Card).Any(_removedResults.Contains));
        PruneRestoredHeading();
        if (!_results.Controls.OfType<NativeCard>().Any() && _pendingRestored.Count == 0
            && !_results.Controls.Cast<Control>().Any(c => (string?)c.Tag == "failure"))
        {
            // Nothing left: the quiet empty side comes back.
            _resultsEmpty.Visible = true;
        }
        // The backend also deletes companions no row points at -- a
        // best-effort transparent version, a logo's Klein
        // intermediate; scrub every name it reports, not just the
        // card's, so no queue or ZIP keeps a missing PNG.
        var deletedNames = NativeDelete.DeletedNames(answer, file);
        if (deletedNames.Sum(n => NativeDelete.ScrubBatch(_batch, n)) > 0)
        {
            // The saved queue on disk drops the reference now, not on
            // the next poll; the ZIP count and the row say so too.
            PersistBatch();
            for (int i = 0; i < _batch.Count && i < _queue.Rows.Count; i++)
            {
                _queue.Rows[i].Cells[2].Value = _batch[i].Detail;
                _queue.Rows[i].Cells[2].ToolTipText = _batch[i].Detail;
            }
            var files = _batch.SelectMany(i => i.ResultFiles).Distinct().Count();
            _zipButton.Enabled = files > 0;
            _zipButton.Text = files > 0 ? $"Download all ZIP ({files} files)" : "Download all ZIP";
        }
        if (isInput) ClearInput();
        LayoutRight();
        _resultsScroll.SyncScrollbars(scrollY);   // same place, clamped to what is left
        Status(NativeJson.Bool(answer, "deleted_file") == true
            ? $"Deleted {file} — history entry and output file."
            : $"Removed {file} from history — the output file was already gone.");
        return true;
    }

    /// Delete all (2.0.3): every result in the current output
    /// folder, in one confirmation that names the count and the
    /// folder first.  The backend walks the folder through the same
    /// delete_result() the single Delete uses, so companions,
    /// stored originals and the shared-owner rule behave
    /// identically; a file that will not delete keeps its card and
    /// its History entry and is named in the outcome line.  A card
    /// for a same-named result in another folder is a different
    /// result and stays.
    private async Task DeleteAllResultsAsync()
    {
        if (MutationBlock() is { } blocked) { Status(blocked); return; }
        JsonObject preview;
        try
        {
            preview = await _api.PostAsync("/delete-all",
                new JsonObject { ["preview"] = true });
        }
        catch (Exception e) { Status(e.Message); return; }
        string folder = NativeJson.Str(preview, "folder") ?? _outputFolder;
        int count = (int)(NativeJson.Long(preview, "count") ?? 0);
        int rows = (int)(NativeJson.Long(preview, "history_rows") ?? 0);
        if (count == 0 && rows == 0)
        {
            Status($"Nothing to delete — no PanGen results are recorded in {folder}.");
            return;
        }
        if (MessageBox.Show(this, NativeDelete.AllConfirmText(count, rows, folder),
                Logic.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        JsonObject answer;
        try { answer = await _api.PostAsync("/delete-all", new JsonObject()); }
        catch (Exception e)
        {
            MessageBox.Show(this, e.Message, Logic.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        folder = NativeJson.Str(answer, "folder") ?? folder;
        var deletedNames = NativeDelete.AllDeletedNames(answer);
        var deletedSet = new HashSet<string>(deletedNames);
        foreach (var id in NativeDelete.AllRemovedIds(answer))
            _removedResults.Add("id:" + id.Trim().ToLowerInvariant());
        var doomed = _results.Controls.OfType<NativeCard>()
            .Where(c => deletedSet.Contains(c.FileName)
                && NativeExplorerFolder.SameFolder(
                    NativeOutputFolder.ResultFolder(
                        NativeJson.Str(c.Result, "output_dir"), _outputFolder, _root),
                    folder))
            .ToList();
        foreach (var card in doomed)
        {
            _results.Controls.Remove(card);
            card.Dispose();
        }
        // Deferred records whose files were deleted go too
        // (2.2.4), under the same folder match as the built cards.
        _pendingRestored.RemoveAll(p => deletedSet.Contains(
                NativeJson.Str(p.Card, "file") ?? "")
            && NativeExplorerFolder.SameFolder(
                NativeOutputFolder.ResultFolder(
                    NativeJson.Str(p.Card, "output_dir"), _outputFolder, _root),
                folder));
        PruneRestoredHeading();
        if (!_results.Controls.OfType<NativeCard>().Any() && _pendingRestored.Count == 0
            && !_results.Controls.Cast<Control>().Any(c => (string?)c.Tag == "failure"))
        {
            // Nothing left: the quiet empty side comes back.
            _resultsEmpty.Visible = true;
        }
        // The batch scrub is the single Delete's, over every name
        // the backend reports removed, companions included.
        if (deletedNames.Sum(n => NativeDelete.ScrubBatch(_batch, n)) > 0)
        {
            PersistBatch();
            for (int i = 0; i < _batch.Count && i < _queue.Rows.Count; i++)
            {
                _queue.Rows[i].Cells[2].Value = _batch[i].Detail;
                _queue.Rows[i].Cells[2].ToolTipText = _batch[i].Detail;
            }
            var files = _batch.SelectMany(i => i.ResultFiles).Distinct().Count();
            _zipButton.Enabled = files > 0;
            _zipButton.Text = files > 0 ? $"Download all ZIP ({files} files)" : "Download all ZIP";
        }
        if (_input?.OutputFile is { } inputFile && deletedSet.Contains(inputFile))
            ClearInput();
        LayoutRight();
        _resultsScroll.SyncScrollbars(0);   // an emptied list starts at the top
        var failed = NativeJson.Arr(answer, "failed") ?? new JsonArray();
        string? firstFailure = null;
        if (failed.Count > 0 && failed[0] is JsonObject first)
            firstFailure = $"{NativeJson.Str(first, "file")}: {NativeJson.Str(first, "error")}";
        Status(NativeDelete.AllOutcomeText(
            (int)(NativeJson.Long(answer, "deleted_count") ?? deletedNames.Count),
            folder, failed.Count, firstFailure));
    }

    private async Task CompareAsync(JsonObject result, BeforeSource before)
    {
        var file = NativeJson.Str(result, "file") ?? "";
        Status("Loading the full-size result for before / after…");
        var final = NativeJson.Size(result["final_file_resolution"]);
        Rectangle? placement = null;
        byte[]? storedBytes = null;
        if (before.StoredResultId is { } storedId)
        {
            // A restored wallpaper (1.6.2): the stored original and
            // the exact rectangle it sat in, both from the backend's
            // verified manifest.  Either one unverifiable is a plain
            // refusal -- a divider at a guessed rectangle would lie
            // about the seam this dialog exists to judge.
            JsonObject stored;
            try { stored = await _api.GetAsync("/result-data/" + storedId + "/original"); }
            catch (Exception e)
            {
                Status("The stored original could not be loaded, so before / after was not guessed. "
                    + e.Message);
                return;
            }
            if (NativeHistoryRestore.VerifiedPlacement(stored, final) is not { } rect)
            {
                Status("The stored original's exact rectangle could not be verified for this file, so before / after was not guessed.");
                return;
            }
            placement = new Rectangle(rect.X, rect.Y, rect.W, rect.H);
            try
            {
                storedBytes = NativeJson.Str(stored, "image_base64") is { } b64
                    ? Convert.FromBase64String(b64) : null;
            }
            catch { storedBytes = null; }
        }
        var bytes = await _api.OutputAsync(file);
        using var after = bytes == null ? null : NativeImages.Decode(bytes);
        if (before.StoredResultId != null && after != null && final is { } recorded
            && (after.Width, after.Height) != (recorded.W, recorded.H))
        {
            // The file was resized or replaced in place since it was
            // recorded: the stored rectangle no longer describes it.
            Status("This file's size no longer matches its recorded frame, so before / after was not guessed.");
            return;
        }
        var beforeBytes = storedBytes ?? before.Bytes
            ?? (before.Path != null && File.Exists(before.Path)
                ? await File.ReadAllBytesAsync(before.Path) : null);
        // Exact size, WebP included, so the divider crosses the real seam.
        using var beforeBitmap = beforeBytes == null ? null : await DecodeAnyAsync(beforeBytes);
        if (after == null || beforeBitmap == null)
        {
            Status("Before / after needs both images decodable here — one of them is not (it may be corrupt, too large to preview, or the file moved).");
            return;
        }
        if (placement == null && NativeJson.Obj(result, "source_placement") is { } p)
            placement = new Rectangle(
                NativeJson.Int(p, "x") ?? 0, NativeJson.Int(p, "y") ?? 0,
                NativeJson.Int(p, "width") ?? 0, NativeJson.Int(p, "height") ?? 0);
        // Transparency from the full-size pictures themselves, off
        // the UI thread, once.  With an Extend placement the after
        // picture covers the whole frame, so only its transparency
        // can ever show a checkerboard and the before photo is not
        // scanned for nothing.
        bool afterTransparent = await Task.Run(() => NativeImages.HasTransparency(after));
        bool beforeTransparent = placement == null
            && await Task.Run(() => NativeImages.HasTransparency(beforeBitmap));
        using var dialog = new NativeCompareDialog(file, beforeBitmap, after, placement,
            final is { } f ? new Size(f.W, f.H) : after.Size,
            beforeTransparent, afterTransparent);
        dialog.ShowDialog(this);
    }

    private async Task SetWallpaperAsync(string file)
    {
        try
        {
            var r = await _api.PostAsync("/set-wallpaper", new JsonObject { ["file"] = file });
            var message = NativeJson.Str(r, "message") ?? "";
            Status(message);
            if (NativeJson.Bool(r, "ok") != true) ShowBanner(message);
        }
        catch (Exception e) { Status(e.Message); }
    }

    private void ApplyOutputFolder(JsonObject? state)
    {
        if (state == null) return;
        _outputFolder = NativeJson.Str(state, "path") ?? _outputFolder;
        _outputFolderIsDefault = NativeJson.Bool(state, "is_default") ?? true;
        _outputFolderError = NativeJson.Bool(state, "available") == false
            ? NativeJson.Str(state, "error") : null;
        _outputFolderPath.Text = NativeOutputFolder.Shorten(_outputFolder);
        _toolTip.SetToolTip(_outputFolderPath, _outputFolder);
        _outputFolderNote.Text = NativeOutputFolder.Note(_outputFolderIsDefault, _outputFolderError);
        _outputFolderNote.ForeColor = _outputFolderError == null ? Theme.Muted : NativeUi.Bad;
        _outputFolderReset.Visible = !_outputFolderIsDefault;
        if (_outputFolderError != null) ShowBanner(_outputFolderNote.Text, NativeNoteKind.Error);
        LayoutRight();
    }

    private async Task SetOutputFolderAsync(JsonObject body)
    {
        if (MutationBlock() is { } blocked) { Status(blocked); return; }
        try
        {
            ApplyOutputFolder(await _api.PostAsync("/output-folder", body));
            Status("New images will go to " + _outputFolder + ". Old images were not moved.");
        }
        catch (Exception e)
        {
            MessageBox.Show(this, e.Message, Logic.DisplayName,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task ChangeOutputFolderAsync()
    {
        if (MutationBlock() is { } blocked) { Status(blocked); return; }
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose where new PanGen images go (old images stay where they are)",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = Directory.Exists(_outputFolder) ? _outputFolder : _root,
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            await SetOutputFolderAsync(new JsonObject { ["path"] = dialog.SelectedPath });
    }

    private async Task OpenOutputAsync(string? recorded = null)
    {
        // Opened by this window, never by the invisible backend:
        // a background process has no foreground rights, so its
        // Explorer window landed behind everything else (2026-12-15).
        // A result card opens that result's folder; otherwise the
        // current chosen folder.  See ExplorerWindow.cs.
        try
        {
            string folder = NativeOutputFolder.ResultFolder(recorded, _outputFolder, _root);
            if (!Directory.Exists(folder))
            {
                Status("That output folder is missing or its drive is disconnected: " + folder);
                return;
            }
            await ExplorerWindow.OpenFolderAsync(folder);
            Status("Output folder opened: " + folder);
        }
        catch (Exception e) { Status(e.Message); }
    }

    private async Task SaveCopyAsync(string file)
    {
        using var dialog = new SaveFileDialog
        {
            FileName = file, Filter = "PNG image|*.png|All files|*.*",
            Title = "Save a copy",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var bytes = await _api.OutputAsync(file)
            ?? throw new NativeApiException("That output file could not be loaded.");
        await File.WriteAllBytesAsync(dialog.FileName, bytes);
        Status("Saved a copy to " + dialog.FileName);
    }

    private async Task SaveBatchZipAsync()
    {
        var files = _batch.SelectMany(i => i.ResultFiles).Distinct().ToList();
        if (files.Count == 0) return;
        using var dialog = new SaveFileDialog
        {
            FileName = "pangen-batch.zip", Filter = "ZIP archive|*.zip",
            Title = "Download all ZIP",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            Status($"Zipping {files.Count} finished files…");
            await _api.SaveBatchZipAsync(
                new JsonArray(files.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()),
                dialog.FileName);
            Status("Batch ZIP saved to " + dialog.FileName);
        }
        catch (Exception e) { Status(e.Message); }
    }

    // ---- generation -------------------------------------------------------------

    private sealed record JobOutcome(string Status, string Message, List<JsonObject> Results);

    private async Task CancelRunningAsync()
    {
        if (_runningJob == null) return;
        try { await _api.PostAsync("/job/" + _runningJob + "/cancel"); }
        catch { /* the poll shows the real state */ }
    }

    private void RenderProgress(JsonObject job)
    {
        var (headline, detail, percent, indeterminate) = NativeText.Progress(job);
        string status = NativeJson.Str(job, "status") ?? "";
        _progressPanel.Visible = true;
        SetText(_progressHeadline, headline);
        SetText(_progressDetail, detail);
        // The failure is the headline, in the app's own bad colour,
        // with the backend's actual message in the status line
        // right under it -- never a cheerful stripe over an error.
        _progressHeadline.ForeColor = status == "error" ? NativeUi.Bad : Theme.Text;
        _status.ForeColor = status == "error" ? NativeUi.Bad : Theme.Text;
        _progressBar.Set(percent, indeterminate, status == "done",
            failed: status == "error");
        _progressTile?.Set(indeterminate ? 0 : percent ?? 0, status == "error" ? "Failed" : headline);
        RelayoutRightIfGeometryChanged();
    }

    /// An ending with no backend snapshot of its own (the job never
    /// started, the backend stopped answering): the last real
    /// snapshot, re-rendered terminal, so the bar stops with the
    /// message instead of spinning over it.
    private void RenderTerminal(string status, string message, JsonObject? last)
    {
        var job = last == null ? new JsonObject()
            : (JsonObject)last.DeepClone();
        job["status"] = status;
        job["message"] = message;
        ProgressUpdate(() => { Status(message); RenderProgress(job); });
    }

    /// Start one /unified job (or pick a recorded one back up) and poll it
    /// once a second.  Results are handed over the moment they land, so a
    /// batch shows incremental results and the saved queue records each
    /// file before the next poll.
    private async Task<JobOutcome> RunJobAsync(JsonObject? body, string? existingJob,
        Action<JsonObject> onResult, Action<JsonObject>? onJob = null,
        Action<string>? onJobId = null)
    {
        var seen = new HashSet<string>();
        var results = new List<JsonObject>();
        // Same gate Setup got in 0.13, now for generation: this job
        // alone may paint progress, and its terminal state closes
        // the gate so no late poll can resurrect the bar.
        int run = _jobGate.Begin();
        JsonObject? last = null;
        try
        {
            string jobId;
            if (existingJob != null) jobId = existingJob;
            else
            {
                var start = await _api.PostAsync("/unified", body);
                jobId = NativeJson.Str(start, "job_id")
                    ?? throw new NativeApiException(
                        NativeJson.Str(start, "error") ?? "The local backend did not start the job.");
                onJobId?.Invoke(jobId);
            }
            _runningJob = jobId;
            _cancel.Visible = true;
            // Cancel pressed while the job was still starting (no id
            // yet) is honoured the moment there is an id to cancel.
            if (_cancelCurrent || _cancelAll) await CancelRunningAsync();
            int misses = 0;
            while (true)
            {
                JsonObject job;
                try { job = await _api.GetAsync("/job/" + jobId); misses = 0; }
                catch (Exception e)
                {
                    // A local hiccup is not a failed generation; only give
                    // up after a quarter minute of silence.  Transport /
                    // unknown-state failure is transient (the recorded
                    // job id must survive); only a backend that says the
                    // job is unknown is a terminal error here.
                    if (++misses >= 15)
                    {
                        if (e is NativeApiException na
                            && NativeJobResume.Classify(na.Status, na.Message)
                                == NativeJobLookup.Unknown)
                            throw;
                        string stopped =
                            "The local backend stopped answering about this job, so it was left exactly as recorded — nothing was discarded or duplicated. " + e.Message;
                        if (_jobGate.Live(run)) RenderTerminal("stopped", stopped, last);
                        _jobGate.Finish();
                        return new JobOutcome("transient", stopped, results);
                    }
                    Status($"Waiting for the local backend… ({e.Message})");
                    await Task.Delay(1000);
                    continue;
                }
                // One transaction per poll, batch line included: at most
                // one relayout, and only on a real geometry change.
                last = job;
                if (_jobGate.Live(run))
                    ProgressUpdate(() =>
                    {
                        Status(NativeJson.Str(job, "message") ?? "");
                        RenderProgress(job);
                        onJob?.Invoke(job);
                    });
                foreach (var result in (NativeJson.Arr(job, "results") ?? new JsonArray())
                             .OfType<JsonObject>())
                {
                    var file = NativeJson.Str(result, "file") ?? "";
                    if (!seen.Add(file)) continue;
                    results.Add(result);
                    onResult(result);
                }
                var status = NativeJson.Str(job, "status") ?? "";
                if (status is "done" or "cancelled" or "error")
                {
                    _jobGate.Finish();   // terminal rendered above; nothing paints after it
                    return new JobOutcome(status, NativeJson.Str(job, "message") ?? "", results);
                }
                await Task.Delay(1000);
            }
        }
        catch (Exception e)
        {
            // Never started, refused, or unknown: still a failed
            // generation on screen, with its real message, not the
            // previous job's bar left moving.
            if (_jobGate.Live(run)) RenderTerminal("error", e.Message, last);
            _jobGate.Finish();
            return new JobOutcome("error", e.Message, results);
        }
        finally
        {
            _runningJob = null;
            if (!_batchRunning) _cancel.Visible = false;
        }
    }

    // The settings lock's memory: each composer child's Enabled as it
    // was when the lock took it, so unlocking hands back exactly that
    // (a control another feature disabled for its own reasons -- the
    // edit-model picker while it is pending -- stays disabled).
    private readonly Dictionary<Control, bool> _lockSnapshot = new();

    /// <summary>
    /// Lock or unlock the composer settings, one control at a time.
    /// The panel itself always stays enabled: disabling a container
    /// disables every child in WinForms, and until 2.0.2 SetRunning
    /// disabled _leftScroll -- which muted the Cancel button and made
    /// it unclickable for the whole run, the exact opposite of the
    /// lock's intent.  The action row (_go is SetRunning's own line;
    /// _cancel, _pauseButton and _cancelAllButton must stay live so a
    /// run can always be stopped) is never touched here.  LayoutComposer
    /// re-applies the lock after placing controls, so a control the
    /// layout adds mid-run is born locked too.
    /// </summary>
    private void ApplyRunningLock()
    {
        if (_running)
        {
            foreach (Control child in _composer.Controls)
            {
                if (child == _go || child == _cancel || child == _pauseButton
                    || child == _cancelAllButton) continue;
                if (!_lockSnapshot.ContainsKey(child))
                    _lockSnapshot[child] = child.Enabled;
                child.Enabled = false;
            }
        }
        else if (_lockSnapshot.Count > 0)
        {
            foreach (var (child, wasEnabled) in _lockSnapshot)
                if (!child.IsDisposed) child.Enabled = wasEnabled;
            _lockSnapshot.Clear();
        }
    }

    private void SetRunning(bool running, bool batch = false)
    {
        _running = running;
        // The composer locks while a job runs, so the settings on screen
        // stay the settings that were sent.  Cancel and the results stay
        // live: the lock is per control (ApplyRunningLock), never the
        // container -- a disabled container takes its children with it.
        ApplyRunningLock();
        _outputFolderChange.Enabled = !running;
        _outputFolderReset.Enabled = !running;
        _go.Enabled = !running && !_generateStarting && _routeError == null;
        _cancel.Visible = running;
        _cancel.Text = batch ? "Cancel current" : "Cancel generation";
        _pauseButton.Visible = running && batch;
        if (running && batch) _pauseButton.Enabled = !_pauseAfterCurrent;
        _cancelAllButton.Visible = running && batch;
        // Queue edits guard themselves; ZIP and Open output stay live mid-batch.
        LayoutAll();
    }

    private string? ValidateNumbers()
    {
        if (_seed.Text.Trim() != "" && !long.TryParse(_seed.Text.Trim(), out _))
            return "Seed must be a whole number, or blank for random.";
        if (_steps.Text.Trim() != ""
            && (!int.TryParse(_steps.Text.Trim(), out var steps) || steps < 10 || steps > 60))
            return "Steps must be between 10 and 60, or blank for auto.";
        if (_upscaleScale == "custom" && _tool == "upscale"
            && (!int.TryParse(_upscaleWidth.Text.Trim(), out var w) || w < 16))
            return "Custom upscale width must be a whole number of pixels (16 or more).";
        return null;
    }

    /// The one-click trio (2.0.3): iPhone as the size, iPad and
    /// Ultrawide ticked in Also make, Mac and every other frame
    /// unticked -- written onto the controls first, so the
    /// composer shows exactly what will run -- then Generate
    /// itself, with all of Generate's own guards (a queue must be
    /// loaded, the numbers must parse, the route must be live).
    /// Attempts and the 7680x2160 ultrawide resize ride along
    /// exactly as they do for a hand-set Also make run.
    private async Task GenerateTrioAsync()
    {
        if (_running || _generateStarting) return;
        _applying = true;
        try
        {
            SelectKey(_output, NativePayload.TrioPrimary);
            foreach (var (key, check) in _alsoMake)
                check.Checked = NativePayload.TrioAlsoMake.Contains(key);
        }
        finally { _applying = false; }
        UpdateSizeDetail();
        ScheduleBatchSave();
        await GenerateAsync(onlyFailed: false);
    }

    private async Task GenerateAsync(bool onlyFailed)
    {
        // The guard closes before the first await: a double click,
        // or Ctrl+Enter on top of a click, used to race the route
        // refresh and could start two jobs.
        if (_running || _generateStarting) return;
        _generateStarting = true;
        _go.Enabled = false;
        try { await GenerateCoreAsync(onlyFailed); }
        finally
        {
            _generateStarting = false;
            // Counts changed under the button: "All photos done" or
            // the real remainder, never the pre-run number.
            if (!_running && !IsDisposed) RenderRouteNote();
        }
    }

    private async Task GenerateCoreAsync(bool onlyFailed)
    {
        _modelGuidanceEngaged = true;
        _cancelCurrent = false;
        if (_running) return;
        if (ValidateNumbers() is { } problem) { Status(problem); return; }
        await RefreshRouteAsync();
        if (_routeError != null || _route == null) return;
        var routeKind = NativeJson.Str(_route, "route") ?? "";
        var prompt = _prompt.Text;
        // Cut out a logo is not in RequiresPrompt: a blank box is the
        // one-press run, and the route above already refused a
        // missing image or batch.
        if (NativeTasks.RequiresPrompt(routeKind) && prompt.Trim() == "")
        {
            Status(routeKind == "mask_edit"
                ? "Describe what should be in the painted area first."
                : $"Describe what to {(routeKind == "edit" ? "change" : "create")} first.");
            _prompt.Focus();
            return;
        }
        if (_batch.Count > 0) { await GenerateBatchAsync(prompt, onlyFailed); return; }
        if (onlyFailed) return;
        // The rerun stays named through the job and after it: running
        // in the banner, then the file it made (or why it made none).
        // Clearing it here was silence one step after "press Generate".
        (NativeHistoryRerun Rerun, string Summary, string? Note)? rerunJob =
            _pendingRerun is { } pending && EffectiveAction() == pending.Rerun.Route
            ? pending : null;
        _pendingRerun = null;
        if (rerunJob is { } starting)
            ShowBanner(NativeRerun.BannerText("Rerun running…",
                starting.Rerun, starting.Summary, starting.Note));

        _batchHeadline.Text = ""; _batchDetail.Text = "";
        var settings = CaptureConcreteSettings();
        var snapshot = _input;
        var before = snapshot == null ? null : new BeforeSource { Bytes = snapshot.Bytes };
        Status("Preparing…");
        SetRunning(true);
        try
        {
            var label = routeKind switch
            {
                "mask_edit" => "Paint an area",
                "upscale" => "Upscale",
                "logo" => "Cut out a logo",
                "background" => "Remove background",
                "extend" => "Wallpaper",
                "edit" => "Edit",
                "create" => "Create",
                var k => char.ToUpperInvariant(k[0]) + k[1..],
            };
            AddProgressTile(label);
            // Also make on one photo (2.2.7): an Extend run with
            // extra frames ticked owes the same frames a batch
            // photo owes -- the size above first, then the ticked
            // extras -- sent one job each, exactly as the batch
            // loop sends them (BatchOutputs is the one list both
            // paths read).  Any other run -- no ticks, or any
            // other route -- is the one job this path has always
            // sent, byte for byte.
            var frames = routeKind == "extend"
                ? NativePayload.BatchOutputs(routeKind,
                    NativeJson.Str(_route, "preset"), settings)
                : new List<string>();
            JobOutcome outcome;
            if (frames.Count > 1)
            {
                var results = new List<JsonObject>();
                var failed = new List<string>();
                string lastStatus = "done", lastMessage = "";
                for (int i = 0; i < frames.Count; i++)
                {
                    if (i > 0 && _cancelCurrent) { lastStatus = "cancelled"; break; }
                    if (i > 0)
                        Status($"Frame {i + 1} of {frames.Count} — "
                            + NativeCatalog.OutputLabel(frames[i]) + "…");
                    var frameBody = NativePayload.JobBody(settings, prompt,
                        action: settings.Action, batch: false,
                        output: NativePayload.BatchJobOutput(routeKind, frames[i]),
                        imageBase64: snapshot == null ? null : Convert.ToBase64String(snapshot.Bytes),
                        maskBase64: null,
                        sourceName: snapshot?.Name,
                        inputSize: snapshot?.Size,
                        sourceResultId: snapshot?.ResultId);
                    var frameOutcome = await RunJobAsync(frameBody, null,
                        result => { results.Add(result); AddResult(result, before, routeKind); });
                    lastStatus = frameOutcome.Status; lastMessage = frameOutcome.Message;
                    if (frameOutcome.Status == "cancelled") break;
                    if (frameOutcome.Status is "error" or "transient")
                        failed.Add($"{NativeCatalog.OutputLabel(frames[i])}: {frameOutcome.Message}");
                }
                outcome = new JobOutcome(
                    failed.Count > 0 && results.Count == 0 && lastStatus != "cancelled"
                        ? "error" : lastStatus,
                    lastMessage, results);
                if (failed.Count > 0 && results.Count > 0)
                    Status($"{results.Count} frame(s) saved; {failed.Count} failed — "
                        + string.Join(" · ", failed));
                else if (outcome.Status is "error" or "transient") Status(outcome.Message);
                else if (outcome.Status == "cancelled") Status(outcome.Message);
            }
            else
            {
                var body = NativePayload.JobBody(settings, prompt,
                    action: settings.Action, batch: false, output: settings.Output,
                    imageBase64: snapshot == null ? null : Convert.ToBase64String(snapshot.Bytes),
                    maskBase64: routeKind == "mask_edit" ? ExportMask() : null,
                    sourceName: snapshot?.Name,
                    inputSize: snapshot?.Size,
                    sourceResultId: snapshot?.ResultId);
                outcome = await RunJobAsync(body, null,
                    result => AddResult(result, before, routeKind));
                if (outcome.Status is "error" or "transient") Status(outcome.Message);
                else if (outcome.Status == "cancelled") Status(outcome.Message);
            }
            if (rerunJob is { } finished)
                ShowBanner(NativeRerun.FinishedText(finished.Rerun, finished.Summary,
                    outcome.Status,
                    outcome.Results.Select(r => NativeJson.Str(r, "file"))
                        .Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f!).ToList(),
                    outcome.Message));
        }
        finally
        {
            SetRunning(false);
            _go.Enabled = _routeError == null;
        }
    }

    private async Task GenerateBatchAsync(string prompt, bool onlyFailed)
    {
        var settings = CaptureConcreteSettings();
        var routeKind = NativeJson.Str(_route, "route") ?? "";
        var outputs = NativePayload.BatchOutputs(routeKind, NativeJson.Str(_route, "preset"), settings);
        // Resume is the default: a photo (or one frame of it) already
        // recorded done is skipped, never regenerated.  Reset queue is
        // the explicit way to run everything again.
        var plans = _batch.Select((item, index) => (
                Item: item, Index: index, Todo: NativeBatchStore.Todo(item, outputs)))
            .Where(p => p.Todo.Count > 0
                && (!onlyFailed || p.Item.Status is "failed" or "partial"))
            .ToList();
        if (plans.Count == 0)
        {
            Status(onlyFailed
                ? "Nothing failed is waiting. Failed and partial photos are the only ones Retry failed runs."
                : "Every photo in this queue is already done for these sizes, so nothing was regenerated. Use Reset queue if you really want to run them all again.");
            return;
        }
        int skipped = _batch.Count - plans.Count;
        PersistBatch();   // the saved queue is current before hour one
        int totalUnits = plans.Sum(p => p.Todo.Count);
        AddProgressTile("Batch", plans.Count);
        _batchRunning = true;
        _cancelCurrent = false; _cancelAll = false; _pauseAfterCurrent = false;
        SetRunning(true, batch: true);
        var started = DateTime.UtcNow;
        var durations = new List<double>();
        int completedUnits = 0, completedImages = 0;
        var currentStarted = DateTime.UtcNow;
        string currentLabel = "";
        bool batchDone = false;

        void BatchProgress(double fraction = 0)
        {
            double percent = totalUnits > 0
                ? Math.Round(1000.0 * (completedUnits + Math.Clamp(fraction, 0, 1)) / totalUnits) / 10
                : 100;
            _progressPanel.Visible = true;
            SetText(_batchHeadline, percent.ToString("0.#", CultureInfo.InvariantCulture) + "%");
            _batchBar.Set(percent, indeterminate: false, done: percent >= 100 && !_cancelAll);
            double? eta = null;
            if (durations.Count > 0 && completedImages < plans.Count)
                eta = Math.Max(0, durations.Average() * (plans.Count - completedImages)
                    - (DateTime.UtcNow - currentStarted).TotalSeconds);
            SetText(_batchDetail,
                $"Batch elapsed {NativeText.Duration((DateTime.UtcNow - started).TotalSeconds)}  ·  "
                + (batchDone ? _cancelAll ? "Stopped" : _pauseAfterCurrent ? "Paused" : "Finished"
                    : eta == null ? "Batch ETA after the first photo finishes"
                    : $"About {NativeText.Duration(eta)} left (finished-photo average)")
                + $"\r\nImage {Math.Min(plans.Count, completedImages + 1)} of {plans.Count}"
                + $"  ·  {completedUnits} of {totalUnits} jobs finished"
                + (currentLabel != "" ? "  ·  " + currentLabel : ""));
            RelayoutRightIfGeometryChanged();
        }

        int done = 0, failed = 0, cancelled = 0;
        try
        {
            BatchProgress();
            foreach (var (item, queueIndex, todo) in plans)
            {
                if (_cancelAll) break;   // the rest stay queued in the saved queue
                _cancelCurrent = false;
                currentStarted = DateTime.UtcNow;
                currentLabel = item.Rel;
                item.Errors.Clear();
                item.OutputsDone = outputs.Count(o => item.CompletedOutputs.Contains(o));
                SetItemStatus(item, "running", "Reading this photo…");
                bool ran = false, itemCancelled = false;
                try
                {
                    var path = Path.Combine(NativeBatchStore.Dir(_root), item.StoredFile);
                    var bytes = await File.ReadAllBytesAsync(path);
                    var size = NativeImages.Dimensions(bytes);
                    if (size == null && NativeWebP.IsWebP(bytes))
                    {
                        // GDI+ cannot even measure a WebP; the backend
                        // reports the original oriented size with a
                        // thumbnail, and the job still sends the original.
                        var decoded = await _api.DecodeWebPAsync(bytes, 128, 96);
                        decoded.Bitmap?.Dispose();
                        size = decoded.Size;
                    }
                    var before = new BeforeSource { Path = path };
                    foreach (var output in todo)
                    {
                        if (_cancelAll || _cancelCurrent) { itemCancelled = true; break; }
                        SetItemStatus(item, "running", "Generating " + output + "…");
                        BatchProgress();

                        // A recorded in-progress job is picked up, never
                        // duplicated: still running or done in the backend
                        // means poll that same job; forgotten by the backend
                        // with its result already recorded means that frame
                        // is done.  Only forgotten with nothing recorded
                        // runs again (the one possible duplicate).
                        string? existing = null;
                        if (item.CurrentJobId != null && item.CurrentOutput == output)
                        {
                            JsonObject? known = null;
                            var lookup = NativeJobLookup.Transient;
                            for (int attempt = 0; attempt < 3 && lookup == NativeJobLookup.Transient; attempt++)
                            {
                                try
                                {
                                    known = await _api.GetAsync("/job/" + item.CurrentJobId);
                                    lookup = NativeJson.Str(known, "message") == "Unknown job"
                                        ? NativeJobLookup.Unknown : NativeJobLookup.Known;
                                }
                                catch (NativeApiException e)
                                {
                                    lookup = NativeJobResume.Classify(e.Status, e.Message);
                                    if (lookup == NativeJobLookup.Transient) await Task.Delay(700);
                                }
                                catch { await Task.Delay(700); }
                            }
                            if (lookup == NativeJobLookup.Transient)
                                // Keep the job id: a hiccup must never
                                // confirm, discard or duplicate a job.
                                throw new NativeApiException(
                                    "The local backend did not answer about this photo's recorded job, so it was left exactly as saved. Generate again to pick it up.");
                            if (lookup == NativeJobLookup.Unknown)
                            {
                                NativeBatchStore.ConfirmRecorded(item);
                                if (item.CompletedOutputs.Contains(output))
                                {
                                    item.OutputsDone = outputs.Count(o => item.CompletedOutputs.Contains(o));
                                    completedUnits++;
                                    PersistBatch();
                                    BatchProgress();
                                    continue;
                                }
                            }
                            else existing = item.CurrentJobId;
                        }

                        JsonObject? body = null;
                        if (existing == null)
                            body = NativePayload.JobBody(settings, prompt,
                                action: routeKind, batch: true,
                                output: NativePayload.BatchJobOutput(routeKind, output),
                                imageBase64: Convert.ToBase64String(bytes),
                                maskBase64: null,
                                sourceName: item.Name,
                                inputSize: size,
                                seedOverride: settings.Seed is { } seed ? NativeSeeds.Offset(seed, queueIndex) : null,
                                seedOverridden: settings.Seed != null);
                        ran = true;
                        var outcome = await RunJobAsync(body, existing,
                            onResult: result =>
                            {
                                // A logo queue owes its transparent
                                // PNGs, so only those are recorded
                                // here and counted; the backend ZIP
                                // still brings each recorded Klein
                                // intermediate and sidecar along.
                                foreach (var f in new[]
                                         {
                                             NativeJson.Str(result, "file"),
                                             routeKind == "logo" ? null
                                                 : NativeJson.Str(result, "transparent_file"),
                                         }.Where(f => !string.IsNullOrEmpty(f)))
                                {
                                    if (!item.ResultFiles.Contains(f!)) item.ResultFiles.Add(f!);
                                    if (!item.OutputResults.TryGetValue(output, out var list))
                                        item.OutputResults[output] = list = new List<string>();
                                    if (!list.Contains(f!)) list.Add(f!);
                                }
                                PersistBatch();   // recorded before the next poll
                                AddResult(result, before, routeKind);
                                RenderQueueZip();
                            },
                            onJob: job => BatchProgress(
                                (NativeJson.Double(NativeJson.Obj(job, "progress"), "percent") ?? 0) / 100),
                            onJobId: id =>
                            {
                                item.CurrentJobId = id;
                                item.CurrentOutput = output;
                                PersistBatch();
                            });
                        if (outcome.Status == "transient")
                        {
                            // Keep CurrentJobId/Output: resume polls the
                            // same job instead of generating a duplicate.
                            item.Errors.Add(output + ": " + outcome.Message);
                            AddFailure($"{item.Rel} ({output})", outcome.Message);
                            _pauseAfterCurrent = true;
                            PersistBatch();
                            BatchProgress();
                            break;
                        }
                        completedUnits++;
                        item.CurrentJobId = null; item.CurrentOutput = null;
                        if (outcome.Status == "done")
                        {
                            if (!item.CompletedOutputs.Contains(output))
                                item.CompletedOutputs.Add(output);
                            item.OutputsDone = outputs.Count(o => item.CompletedOutputs.Contains(o));
                            PersistBatch();
                        }
                        else if (outcome.Status == "cancelled")
                        {
                            // Files finished before the cancel stay in the
                            // output folder; the frame itself stays owed,
                            // like the old queue, so Generate can redo it.
                            itemCancelled = true;
                            PersistBatch();
                            break;
                        }
                        else
                        {
                            item.Errors.Add(output + ": " + outcome.Message);
                            AddFailure($"{item.Rel} ({output})", outcome.Message);
                        }
                        BatchProgress();
                    }
                }
                catch (Exception e)
                {
                    item.Errors.Add(e.Message);
                    AddFailure(item.Rel, e.Message);
                }
                completedImages++;
                if (ran) durations.Add((DateTime.UtcNow - currentStarted).TotalSeconds);
                if (itemCancelled)
                {
                    cancelled++;
                    SetItemStatus(item, "cancelled",
                        "Cancelled" + (item.OutputsDone > 0 ? $" · {item.OutputsDone} frame(s) finished" : "")
                        + " · still in the saved queue");
                }
                else if (item.Errors.Count > 0 && item.OutputsDone > 0)
                {
                    failed++;
                    SetItemStatus(item, "partial",
                        $"{item.OutputsDone} of {outputs.Count} frames done · {string.Join(" · ", item.Errors)}");
                }
                else if (item.Errors.Count > 0)
                {
                    failed++;
                    SetItemStatus(item, "failed", "Failed · " + string.Join(" · ", item.Errors));
                }
                else
                {
                    done++;
                    SetItemStatus(item, "done", $"Done · {item.OutputsDone} frame(s) saved");
                }
                BatchProgress();
                if (_pauseAfterCurrent) break;   // saved, waiting, not cancelled
            }
        }
        finally
        {
            batchDone = true;
            currentLabel = _cancelAll ? "Stopped" : _pauseAfterCurrent ? "Paused" : "Finished";
            BatchProgress();
            _batchRunning = false;
            SetRunning(false);
            _go.Enabled = _routeError == null;
            RenderQueue();
            PersistBatch();
            RemoveProgressTile();
        }
        int waiting = _batch.Count(i => i.Status is "queued" or "running" or "cancelled");
        var message = $"Batch {(_cancelAll ? "stopped" : _pauseAfterCurrent ? "paused" : "finished")}: {done} photos done"
            + (skipped > 0 ? $", {skipped} skipped" : "")
            + (failed > 0 ? $", {failed} failed or partial (Retry failed reruns only those)" : "")
            + (cancelled > 0 ? $", {cancelled} cancelled" : "")
            + ((_cancelAll || _pauseAfterCurrent) && waiting > 0
                ? $", {waiting} still queued in the saved queue" : "")
            + ". Finished files are already in the output folder.";
        Status(message);
        ShowBanner(message);
        try
        {
            _notify.Visible = true;
            _notify.ShowBalloonTip(8000,
                _cancelAll ? "PanGen batch stopped"
                    : _pauseAfterCurrent ? "PanGen batch paused" : "PanGen batch finished",
                message, ToolTipIcon.Info);
        }
        catch { /* the banner is the announcement that matters */ }
    }

    private void RenderQueueZip()
    {
        var files = _batch.SelectMany(i => i.ResultFiles).Distinct().Count();
        _zipButton.Enabled = files > 0;
        _zipButton.Text = files > 0 ? $"Download all ZIP ({files} files)" : "Download all ZIP";
    }

    // ---- PanGen 2.0 shell ---------------------------------------------------
    /// Build a header dialog ahead of its first click (2.2.4),
    /// on the button's first hover, and force its handles so the
    /// click only has to show it.  History and Models load their
    /// data on Shown, so being built early changes nothing they
    /// display; Settings is checked against the state it was
    /// built with when it is taken.  A warm-up runs on the UI
    /// thread's idle turn and must never throw into the window.
    private void PreWarmDialog(Func<Control?> build)
    {
        if (IsDisposed) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                try
                {
                    if (IsDisposed) return;
                    if (build() is { } dialog && !dialog.IsDisposed)
                    {
                        _ = dialog.Handle;
                        if (dialog is Form form) form.CreateControl();
                    }
                }
                catch { /* warming is an optimisation, never a failure */ }
            }));
        }
        catch (InvalidOperationException) { }
    }

    private static T? TakeWarm<T>(ref T? slot) where T : class, IDisposable
    {
        var warm = slot;
        slot = null;
        return warm;
    }

    private NativeHistoryDialog BuildHistoryDialog() => new(_api, TweakFromHistory, UseAsInputAsync, SetWallpaperAsync,
        (owner, file, id, intermediate) => DeleteResultAsync(owner, file, id, intermediate),
        MutationBlock,
        entry => ExplorerWindow.ShowFileAsync(Path.Combine(
            NativeOutputFolder.ResultFolder(NativeJson.Str(entry, "output_dir"), "", _root),
            NativeJson.Str(entry, "file") ?? "")),
        HistoryRecordRemoved);

    private NativeModelsDialog BuildModelsDialog() => new(_api, RefreshModelsAsync, text => ShowBanner(text),
        job => _downloadJob = job, MutationBlock, _downloadJob);

    private void ShowSettings()
    {
        // A warm Settings is taken only when nothing it shows has
        // moved on since it was built (2.2.4); the toggles and the
        // token can only change inside this dialog, so a mismatch
        // means a stale build and a fresh one is made instead.
        var state = (PanMotion.Enabled, PanMotion.Sound, _autoDescribe,
            _startWithEmptyPrompt, _showExplanations, HfTokenStore.Load(_root) ?? "");
        Form d;
        if (_warmSettings != null && _warmSettingsState == state)
        {
            d = _warmSettings;
            _warmSettings = null;
            _warmSettingsState = null;
        }
        else
        {
            _warmSettings?.Dispose();
            _warmSettings = null;
            _warmSettingsState = null;
            d = BuildSettingsDialog();
        }
        using (d) d.ShowDialog(this);
        // The prompt card names an empty box after the auto-describe
        // choice (2.2.5); if it changed in there, the card behind
        // the dialog must say the new thing when it closes.  The
        // same re-layout applies the Show explanations choice
        // (2.2.7) to the panel behind the dialog.
        LayoutComposer();
    }

    /// The Settings dialog, built exactly as it has always been;
    /// building it ahead of the click (2.2.4) changes nothing it
    /// shows -- the state it opened with is recorded, so a stale
    /// warm copy is never handed over.
    private Form BuildSettingsDialog()
    {
        var d = new Form();
        _warmSettingsState = (PanMotion.Enabled, PanMotion.Sound, _autoDescribe,
            _startWithEmptyPrompt, _showExplanations, HfTokenStore.Load(_root) ?? "");
        NativeUi.StyleDialog(d, "Settings", 520, 960);
        var anim = new PanToggle("Animations") { On = PanMotion.Enabled };
        var sound = new PanToggle("Completion sound") { On = PanMotion.Sound };
        var autoDesc = new PanToggle("Auto-describe empty prompts") { On = _autoDescribe };
        var emptyPrompt = new PanToggle("Start with an empty prompt") { On = _startWithEmptyPrompt };
        var showExpl = new PanToggle("Show explanations") { On = _showExplanations };
        var adLabel = NativeUi.Text("Auto-describe (on by default): when a Wallpaper prompt box is left empty, PanGen describes the photo itself — on this PC only, with the Qwen3-VL model from the Qwen or Ideogram pack — and uses that whole-picture description as the prompt, so an empty box still extends the scene properly. The description is saved as the job's prompt, labelled auto-described, ready to read, edit and rerun. A prompt you type is never replaced. Turn this off to keep the old empty-prompt behaviour.", 9.5f, muted: true);
        var hfLabel = NativeUi.Text("Hugging Face token — needed for licence-gated model packs (FLUX.2 Klein 9B, Ideogram 4.6): Hugging Face refuses those downloads until you accept the terms on the pack's official page and PanGen can sign in. Paste a read token (huggingface.co → Settings → Access Tokens). It is stored only in this PanGen folder and sent only to huggingface.co.", 9.5f, muted: true);
        var hfToken = NativeUi.Box();
        hfToken.Text = HfTokenStore.Load(_root) ?? "";
        hfToken.PlaceholderText = "hf_…";
        var checkUpdates = NativeUi.Button("Check for updates");
        var updateStatus = NativeUi.Text("", 9.5f, muted: true);
        var note = NativeUi.Text("Animations: the Complete! banner fades out; hover and press change colour only, nothing moves. Sound: a little sizzle when an image finishes (on by default). Start with an empty prompt: the prompt box opens empty each launch instead of restoring the words you left in it. Show explanations: the panel's Technical Detail block and the Advanced notes; turn it off and the panel is controls only. Output folder is in the toolbar; models and storage are under Models.", 9.5f, muted: true);
        var close = NativeUi.Button("Done", primary: true);
        close.Click += (_, _) =>
        {
            HfTokenStore.Save(_root, hfToken.Text);
            d.Close();
        };
        d.Controls.AddRange(new Control[] { anim, sound, autoDesc, emptyPrompt, showExpl, adLabel, hfLabel, hfToken, checkUpdates, updateStatus, note, close });
        void Layout()
        {
            // Measured at the real DPI: fixed 96-DPI boxes clipped
            // this note and both toggles at 150/200%.
            int m = Ui.Px(d, 24), w = Math.Max(Ui.Px(d, 220), d.ClientSize.Width - m * 2);
            int y = m;
            anim.SetBounds(m, y, Math.Min(w, Ui.Px(d, 420)), Ui.Px(d, 52));
            y += Ui.Px(d, 64);
            sound.SetBounds(m, y, Math.Min(w, Ui.Px(d, 420)), Ui.Px(d, 52));
            y += Ui.Px(d, 64);
            autoDesc.SetBounds(m, y, Math.Min(w, Ui.Px(d, 420)), Ui.Px(d, 52));
            y += Ui.Px(d, 64);
            emptyPrompt.SetBounds(m, y, Math.Min(w, Ui.Px(d, 420)), Ui.Px(d, 52));
            y += Ui.Px(d, 64);
            showExpl.SetBounds(m, y, Math.Min(w, Ui.Px(d, 420)), Ui.Px(d, 52));
            y += Ui.Px(d, 64);
            y += FitLabel(adLabel, w, m, y) + Ui.Px(d, 10);
            y += FitLabel(hfLabel, w, m, y) + Ui.Px(d, 6);
            hfToken.SetBounds(m, y, w, Ui.Px(d, 36));
            y += Ui.Px(d, 36) + Ui.Px(d, 16);
            var checkSize = Ui.ButtonSize(checkUpdates, w);
            int checkHeight = Math.Max(Ui.Px(d, 44), checkSize.Height);
            checkUpdates.SetBounds(m, y, checkSize.Width, checkHeight);
            y += checkHeight + Ui.Px(d, 10);
            if (updateStatus.Text != "")
                y += FitLabel(updateStatus, w, m, y) + Ui.Px(d, 10);
            y += FitLabel(note, w, m, y) + Ui.Px(d, 16);
            var closeSize = Ui.ButtonSize(close, w);
            close.SetBounds(m, y, closeSize.Width, Math.Max(Ui.Px(d, 44), closeSize.Height));
        }
        d.Resize += (_, _) => Layout(); Layout();
        anim.OnChanged += (_, _) => { PanMotion.Enabled = anim.On; ScheduleUiState(); };
        sound.OnChanged += (_, _) => { PanMotion.Sound = sound.On; ScheduleUiState(); };
        autoDesc.OnChanged += (_, _) =>
        {
            _autoDescribe = autoDesc.On;
            try { AutoDescribeStore.Save(_root, _autoDescribe); } catch { }
            ScheduleUiState();
        };
        emptyPrompt.OnChanged += (_, _) =>
        {
            _startWithEmptyPrompt = emptyPrompt.On;
            ScheduleUiState();
        };
        showExpl.OnChanged += (_, _) =>
        {
            _showExplanations = showExpl.On;
            ScheduleUiState();
        };
        // The same check the launch makes and About asks for, on the
        // same coordinator: a manual check ignores Skip and the
        // startup tick, and always answers -- a newer release opens
        // the usual update popup (Settings gets out of its way
        // first), anything else is said plainly under the button.
        checkUpdates.Click += async (_, _) =>
        {
            checkUpdates.Enabled = false;
            updateStatus.Text = "Checking GitHub…";
            updateStatus.ForeColor = Theme.Muted;
            Layout();
            var result = await _updates.CheckManuallyAsync();
            if (d.IsDisposed) return;
            if (result.Release is { } release)
            {
                d.Close();
                _updates.Prompt(release);
                return;
            }
            checkUpdates.Enabled = true;
            updateStatus.Text = result.Kind == UpdateCheckKind.Failed
                ? result.Error ?? "GitHub could not be reached. Try again later."
                : $"You're up to date — PanGen {Logic.Version} is the latest release.";
            updateStatus.ForeColor = result.Kind == UpdateCheckKind.Failed
                ? NativeUi.Bad : NativeUi.Good;
            Layout();
        };
        return d;
    }

    private void ApplyResultFilter()
    {
        // Favorites only. There is no results search state to clear:
        // it was never persisted, and removing the bar removes the
        // filter with it, so no tile can stay hidden by old text.
        foreach (var card in _results.Controls.OfType<NativeCard>())
            card.Visible = !_favoritesOnly.On || card.Favorite;
        _resultsLayoutKey = null;
        LayoutRight();
    }

    private void ToggleFavorite(NativeCard card)
    {
        card.Favorite = !card.Favorite;
        if (card.Favorite) _favorites.Add(card.FileName); else _favorites.Remove(card.FileName);
        PanFavorites.Save(_root, _favorites);
        card.Invalidate();
        ApplyResultFilter();
    }

    private void AddProgressTile(string label, int queued = 0)
    {
        RemoveProgressTile();
        _resultsEmpty.Visible = false;
        _progressTile = new PanProgressTile { Label = label + "…" };
        _results.Controls.Add(_progressTile);
        _results.Controls.SetChildIndex(_progressTile, _results.Controls.GetChildIndex(_resultsEmpty) + 1);
        for (int i = 1; i < Math.Min(queued, 12); i++)
        {
            var q = new PanProgressTile { Queued = true, Label = "Waiting" };
            _queuedTiles.Add(q); _results.Controls.Add(q);
            _results.Controls.SetChildIndex(q, _results.Controls.GetChildIndex(_progressTile) + i);
        }
        _resultsLayoutKey = null; LayoutRight(); _resultsScroll.SyncScrollbars(0);
    }

    private void RemoveProgressTile()
    {
        if (_progressTile != null) { _results.Controls.Remove(_progressTile); _progressTile.Dispose(); _progressTile = null; }
        foreach (var q in _queuedTiles) { _results.Controls.Remove(q); q.Dispose(); }
        _queuedTiles.Clear();
        _resultsLayoutKey = null;
    }

    /// The green Complete! banner.  Images landing in one burst (a
    /// job's attempts, a batch's frames) share one banner that counts
    /// them and names the latest, and the sizzle plays once a burst
    /// rather than once a file; a photo finishing minutes later gets
    /// its own.  The taskbar still flashes, the NEW badge stays, and
    /// errors keep their own banner and progress line below.
    private void ShowComplete(NativeCard card)
    {
        _completeCount = _complete.Visible ? _completeCount + 1 : 1;
        _completeCard = card;
        string size = NativeJson.SizeText(card.Result?["final_file_resolution"]).Replace("x", " × ");
        string name = card.DisplayTitle != "" ? card.DisplayTitle
            : card.TitleText.Split('·')[0].Trim();
        _complete.Detail = (_completeCount > 1
                ? $"{_completeCount} images finished  ·  latest {name}"
                : $"{name} finished")
            + (size != "" ? $"  ·  {size}" : "")
            + "  ·  saved to your output folder";
        _complete.Fade = 1.0;
        _complete.Visible = true;
        _completeFade.Stop();
        _completeTimer.Stop(); _completeTimer.Start();
        PanTaskbar.Flash(this);
        long now = Environment.TickCount64;
        if (now - _completeSoundAt > 2500) { _completeSoundAt = now; PanTaskbar.Sizzle(); }
        _complete.Invalidate();
        LayoutRight();
    }

    private void HideComplete()
    {
        _completeTimer.Stop(); _completeFade.Stop();
        _complete.Visible = false;
        _completeCount = 0;
        LayoutRight();
    }

    private async Task UpscaleChoiceAsync(string file, string? resultId, (int W,int H)? size)
    {
        bool wide = size is { W: > 0, H: > 0 } s && s.W >= s.H * 2;
        using var d = new Form();
        NativeUi.StyleDialog(d, "Upscale", 420, wide ? 330 : 280);
        var title = NativeUi.Text("How big?", 13f, bold: true);
        d.Controls.Add(title);
        string? pick = null;
        int y = 0;
        foreach (var (key,label) in wide
            ? new[] { (NativeUpscale.Ultrawide7680,"7680 × 2160 (exact ultrawide)"), ("2","2x"), ("4","4x") }
            : new[] { ("2","2x"), ("4","4x") })
        {
            var b = NativeUi.Button(label, primary: key == (wide ? NativeUpscale.Ultrawide7680 : "2"));
            b.Click += (_, _) => { pick = key; d.Close(); };
            d.Controls.Add(b);
        }
        var note = NativeUi.Text("Uses the full-resolution original PanGen saved, when it has one; otherwise the finished pixels, said plainly before you run it.", 9f, muted:true);
        d.Controls.Add(note);
        void LayoutChoice()
        {
            int m = Ui.Px(d, 24);
            int w = Math.Max(Ui.Px(d, 240), d.ClientSize.Width - m * 2);
            y = m;
            y += FitLabel(title, w, m, y) + Ui.Px(d, 14);
            foreach (var b in d.Controls.OfType<Button>())
            {
                int bh = Math.Max(Ui.Px(d, 46), Ui.ButtonSize(b, w).Height);
                b.SetBounds(m, y, Math.Min(w, Ui.Px(d, 360)), bh);
                y += bh + Ui.Px(d, 10);
            }
            FitLabel(note, w, m, y + Ui.Px(d, 4));
        }
        d.Resize += (_, _) => LayoutChoice();
        LayoutChoice();
        d.ShowDialog(this);
        if (pick == null) return;
        await UseAsInputAsync(file, resultId);
        if (_input?.OutputFile != file) return;
        await SelectTaskAsync("upscale");
        _applying = true;
        try { _upscaleScale = ValidPill(_upscaleScaleButtons, pick, "2"); } finally { _applying = false; }
        _upscaleChoice.MarkExplicit(UpscaleContext());
        UpdateToolUi(); await RefreshRouteAsync();
        Status("Ready to upscale — press Generate.");
    }

    /// The ··· menu: everything the old inspector and right-click
    /// menu held that is not already a tile button, in the mockup's
    /// order.  The logo intermediate / best-effort transparent save
    /// is there only when that file really exists for this result,
    /// and Delete sits under its own line.
    private void ShowTileMenu(NativeCard card, Control anchor)
    {
        _selectedCard = card;
        string file = card.FileName;
        string? rid = NativeJson.Str(card.Result, "result_id") is { Length: > 0 } r
            ? r : NativeJson.Str(card.Result, "history_id");
        var items = new List<PanMenuItem>
        {
            new("Make another size", async () =>
            {
                await UseAsInputAsync(file, rid);
                if (_input?.OutputFile == file)
                { await SelectTaskAsync("wallpaper"); Status("Pick a size, then press Generate."); }
            }),
            new("Edit this", async () =>
            {
                await UseAsInputAsync(file, rid);
                if (_input?.OutputFile == file) await SelectTaskAsync("edit");
            }),
            new(card.Favorite ? "Unfavorite" : "Favorite",
                () => { ToggleFavorite(card); return Task.CompletedTask; }),
        };
        if (card.Actions.FirstOrDefault(a => a.Text == "Set as wallpaper").Work is { } wallpaper)
            items.Add(new PanMenuItem("Set as wallpaper", wallpaper));
        items.Add(new PanMenuItem("Copy image", async () =>
        {
            var bytes = await _api.OutputAsync(file);
            var bmp = bytes == null ? null : NativeImages.Decode(bytes);
            if (bmp != null) Clipboard.SetImage(bmp);
            Status(bmp != null ? "Copied." : "Could not copy that image.");
        }));
        // Conditional, exactly as recorded when the tile was built:
        // a logo's opaque intermediate, or a best-effort transparent
        // companion.  Neither exists for an ordinary result.
        foreach (var (text, work, _) in card.Actions.Where(a =>
                     a.Text is not ("Use as next input" or "Upscale" or "Before / after"
                         or "Set as wallpaper" or "Open output folder" or "Save a copy…" or "Delete")))
            items.Add(new PanMenuItem(text, work));
        items.Add(new PanMenuItem("Details",
            () => { ShowFullSize(card); return Task.CompletedTask; }));
        var del = card.Actions.FirstOrDefault(a => a.Text == "Delete");
        if (del.Text != null)
            items.Add(new PanMenuItem("Delete", del.Work, Danger: true, SeparatorBefore: true));
        PanTileMenu.Show(this, anchor, items, e => Status(e.Message));
    }

    /// Clicking the picture (or Spacebar, or Details): the image as
    /// big as the window allows, its details underneath, and no
    /// duplicate action buttons -- the tile behind it holds those.
    /// The wheel zooms the picture (2.0.3), from the full file.
    private void ShowFullSize(NativeCard card)
    {
        _selectedCard = card;
        using var d = new Form();
        Theme.Style(d);
        d.Text = card.DisplayTitle != "" ? card.DisplayTitle : "Result";
        d.StartPosition = FormStartPosition.CenterParent;
        d.ShowInTaskbar = false;
        d.KeyPreview = true;
        d.KeyDown += (_, e) =>
        { if (e.KeyCode is Keys.Escape or Keys.Space) { e.Handled = true; d.Close(); } };
        var work = Screen.FromControl(this).WorkingArea;
        d.ClientSize = new Size(
            Math.Clamp(ClientSize.Width * 88 / 100, D(700), work.Width - D(60)),
            Math.Clamp(ClientSize.Height * 92 / 100, D(560), work.Height - D(60)));
        var title = new PanLineLabel(card.TitleText) { Fill = Theme.Bg, Font = DF(34, bold: true) };
        var meta = NativeUi.Text(card.MetaText, muted: true);
        meta.Font = DF(25);
        meta.TextAlign = ContentAlignment.TopLeft;
        var pic = new NativeViewerCanvas { BackColor = E1.PictureWell };
        pic.MouseEnter += (_, _) => { if (!pic.IsDisposed) pic.Focus(); };
        var close = NativeUi.Button("Close");
        close.Font = DF(27, semibold: true);
        close.Click += (_, _) => d.Close();
        d.Controls.AddRange(new Control[] { title, pic, meta, close });
        void Layout()
        {
            int m = D(44), w = Math.Max(D(360), d.ClientSize.Width - m * 2);
            title.SetBounds(m, D(30), w - D(200), D(50));
            close.SetBounds(m + w - D(180), D(24), D(180), D(66));
            int metaH = Ui.MeasureHeight(meta, meta.Text, w);
            int picY = D(104);
            int picH = Math.Max(D(200), d.ClientSize.Height - picY - metaH - D(70));
            pic.SetBounds(m, picY, w, picH);
            meta.SetBounds(m, picY + picH + D(24), w, metaH);
        }
        d.Resize += (_, _) => Layout();
        Layout();
        string file = card.FileName;
        d.Shown += (_, _) => pic.Focus();
        d.Shown += (_, _) => _ = Task.Run(async () =>
        {
            // The finished file itself, not the thumbnail: this is the
            // full-size view.  A file that is gone falls back to
            // whatever thumbnail the backend still has.
            var bytes = await _api.OutputAsync(file) ?? await _api.ThumbAsync(file);
            var bmp = bytes == null ? null : NativeImages.Decode(bytes);
            if (bmp != null && !d.IsDisposed && d.IsHandleCreated)
                d.BeginInvoke(() => { if (!pic.IsDisposed) pic.SetImage(bmp); });
            else bmp?.Dispose();
        });
        d.ShowDialog(this);
    }

    // ---- drop panel ---------------------------------------------------------------

    private sealed class DropPanel : Control
    {
        private Bitmap? _preview;
        private bool _transparent;
        private string? _title;
        private string? _small;
        private bool _dragging;
        public bool Dragging
        {
            get => _dragging;
            set { if (_dragging != value) { _dragging = value; Invalidate(); } }
        }

        // Large-subject placement overlay (2.0.4): the frame window
        // over the placed photo, draggable sideways.  The geometry
        // mirrors the backend through NativePlacement, computed on
        // the preview bitmap (same aspect as the source).
        private bool _overlay;
        private (int W, int H) _overlayFrame;
        private double _overlayOffset = 0.5;
        private bool _windowDrag;
        private int _windowDragStartX;
        private double _windowDragStartOffset;
        private bool _dragMoved;
        public event Action<double>? OffsetDragged;

        public void SetOverlay(bool active, (int W, int H) frame, double offset)
        {
            _overlay = active; _overlayFrame = frame; _overlayOffset = offset;
            Invalidate();
        }

        public void SetOverlayOffset(double offset)
        {
            _overlayOffset = offset;
            Invalidate();
        }

        public bool ConsumeDragMoved()
        {
            bool moved = _dragMoved;
            _dragMoved = false;
            return moved;
        }

        private (RectangleF Window, RectangleF Placed, double OverflowPx)?
            OverlayGeometry()
        {
            if (!_overlay || _preview == null || _overlayFrame.W <= 0)
                return null;
            int Px(int v) => Ui.Px(this, v);
            int caption = Px(30);
            int h = Math.Max(Px(40), Height - caption - Px(14));
            double aspect = (double)_overlayFrame.W / _overlayFrame.H;
            double winW = Math.Min(Width - Px(24), h * aspect);
            double winH = winW / aspect;
            var window = new RectangleF((Width - (float)winW) / 2f,
                Px(10) + (float)(h - winH), (float)winW, (float)winH);
            var (placed, _, fellBack) = NativePlacement.FitLarge(
                (_preview.Width, _preview.Height), _overlayFrame, _overlayOffset);
            if (fellBack) return null;
            double s = winW / _overlayFrame.W;
            var placedRect = new RectangleF(
                window.X + (float)(placed.X * s), window.Y + (float)(placed.Y * s),
                (float)(placed.Width * s), (float)(placed.Height * s));
            return (window, placedRect, (placed.Width - _overlayFrame.W) * s);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && OverlayGeometry() != null)
            {
                _windowDrag = true;
                _windowDragStartX = e.X;
                _windowDragStartOffset = _overlayOffset;
                _dragMoved = false;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_windowDrag || OverlayGeometry() is not { } geo) return;
            int dx = e.X - _windowDragStartX;
            if (Math.Abs(dx) > 4) _dragMoved = true;
            if (geo.OverflowPx <= 0) return;
            // Dragging the photo right keeps more of its left side:
            // the window slides the other way over the photo.
            double next = Math.Clamp(
                _windowDragStartOffset - dx / geo.OverflowPx, 0.0, 1.0);
            if (Math.Abs(next - _overlayOffset) > 0.0005)
                OffsetDragged?.Invoke(next);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _windowDrag = false;
            Capture = false;
        }

        public DropPanel()
        {
            DoubleBuffered = true;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        public void Show(Bitmap? bitmap, string? title, string? small)
        {
            _preview?.Dispose();
            _preview = bitmap == null ? null : NativeImages.Scaled(bitmap, 900, 300);
            // The scaled preview is what is shown, so it is what is
            // judged: a transparent pixel the downscale swallowed
            // could not have shown a checkerboard anyway.
            _transparent = _preview != null && NativeImages.HasTransparency(_preview);
            _title = title; _small = small;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // E1 drop box: tidy dashed amber, image glyph, two lines.
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int Px(int v) => Ui.Px(this, v);   // logical = design / 2 here
            double u = E1.Unit(this) ?? 1.0;
            PanPaint.FillBackdrop(g, this);
            PanPaint.Surface(g, ClientRectangle, PanPaint.Scale(this, 9f),
                _dragging ? Theme.AccentSoft : E1.Inset, null);
            using (var pen = new Pen(_preview == null || _dragging ? Theme.Accent : Theme.Line,
                       Math.Max(1f, PanPaint.Scale(this, 1.5f))))
            {
                if (_preview == null) pen.DashPattern = new[] { 5.3f, 5.3f };
                using var path = PanPaint.Path(
                    new RectangleF(1, 1, Width - 2, Height - 2), PanPaint.Scale(this, 9f));
                g.DrawPath(pen, path);
            }
            if (_preview != null && OverlayGeometry() is { } geo)
            {
                // Large subject: the photo at its placed size, the
                // trimmed sides dimmed, the frame window outlined --
                // what is inside the amber window is what the
                // wallpaper keeps.
                using var font = Theme.FontPx((float)(12.5 * u));
                int caption = Px(30);
                var oldClip = g.Clip;
                using (var path = NativeProgressBar.Rounded(
                           (int)geo.Placed.X, (int)geo.Placed.Y,
                           (int)geo.Placed.Width, (int)geo.Placed.Height, Px(6)))
                    g.SetClip(path);
                if (_transparent) NativeImages.DrawCheckerboard(g, Rectangle.Round(geo.Placed), Px(10));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(_preview, geo.Placed);
                g.Clip = oldClip;
                using (var dim = new SolidBrush(Color.FromArgb(150, 10, 8, 6)))
                {
                    var p = geo.Placed; var win = geo.Window;
                    g.FillRectangle(dim, p.X, p.Y, win.X - p.X, p.Height);
                    g.FillRectangle(dim, win.Right, p.Y, p.Right - win.Right, p.Height);
                    g.FillRectangle(dim, win.X, p.Y, win.Width, win.Y - p.Y);
                }
                using (var pen = new Pen(Theme.Accent, Math.Max(1.5f, PanPaint.Scale(this, 2f))))
                    g.DrawRectangle(pen, geo.Window.X, geo.Window.Y,
                        geo.Window.Width, geo.Window.Height);
                TextRenderer.DrawText(g, _title ?? "", font,
                    new Rectangle(Px(12), Height - caption, Width - Px(24), caption), Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }
            if (_preview != null)
            {
                using var font = Theme.FontPx((float)(12.5 * u));
                int caption = Px(30);
                int h = Math.Max(Px(40), Height - caption - Px(14));
                var scale = Math.Min((double)(Width - Px(24)) / _preview.Width, (double)h / _preview.Height);
                int w = (int)(_preview.Width * scale), ph = (int)(_preview.Height * scale);
                var rect = new Rectangle((Width - w) / 2, Px(10) + (h - ph) / 2, w, ph);
                var oldClip = g.Clip;
                using (var path = NativeProgressBar.Rounded(rect.X, rect.Y, rect.Width, rect.Height, Px(6)))
                    g.SetClip(path);
                if (_transparent) NativeImages.DrawCheckerboard(g, rect, Px(10));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(_preview, rect);
                g.Clip = oldClip;
                TextRenderer.DrawText(g, _title ?? "", font,
                    new Rectangle(Px(12), Height - caption, Width - Px(24), caption), Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }
            var title = _title ?? "Drop an image or a whole folder here";
            var small = _small ?? "Your photo is never cropped.";
            using var big = Theme.FontPx((float)(16.5 * u), semibold: true);
            using var little = Theme.FontPx((float)(12.5 * u));
            float cx = Width / 2f, cy = Height / 2f;
            // The mockup's image glyph: 68x56 design, centred above the words.
            using (var pen = new Pen(Theme.AccentText, Math.Max(1.2f, PanPaint.Scale(this, 2f)))
                   { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                var r = new RectangleF(cx - Px(17), cy - Px(43), Px(34), Px(28));
                using (var path = PanPaint.Path(r, PanPaint.Scale(this, 4f))) g.DrawPath(pen, path);
                using (var dot = new SolidBrush(Theme.AccentText))
                    g.FillEllipse(dot, cx - Px(11), cy - Px(38), Px(7), Px(7));
                g.DrawLines(pen, new[]
                {
                    new PointF(cx - Px(15), cy - Px(17)), new PointF(cx - Px(3), cy - Px(29)),
                    new PointF(cx + Px(4), cy - Px(23)), new PointF(cx + Px(9), cy - Px(28)),
                    new PointF(cx + Px(15), cy - Px(17)),
                });
            }
            TextRenderer.DrawText(g, title, big,
                new Rectangle(Px(16), (int)cy - Px(4), Width - Px(32), Px(30)), Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, small, little,
                new Rectangle(Px(16), (int)cy + Px(22), Width - Px(32), Px(30)), Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }
}
