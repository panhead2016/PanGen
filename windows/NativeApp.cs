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
    // Best quality + Generate are one card, attached under the
    // controls -- never a loose row floating over Results.
    private readonly BufferedPanel _generateGroup = new() { BackColor = Theme.Surface2 };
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
    private readonly PanCheckBox _bestQuality = new("Best quality");
    private readonly Label _bestQualityNote;
    private readonly TextBox _resultSearch;
    private readonly PanCheckBox _favoritesOnly = new("Favorites");
    private readonly BufferedPanel _detailPanel = new() { Visible = false, BackColor = Theme.Panel };
    private NativeCard? _selectedCard;
    private readonly Label _toast;
    private readonly System.Windows.Forms.Timer _toastTimer = new() { Interval = 6000 };
    private PanProgressTile? _progressTile;
    private readonly List<PanProgressTile> _queuedTiles = new();
    private HashSet<string> _favorites = new();
    private bool _dragOver;
    private readonly Label _dragOverlay;
    private int S(int logical) => Ui.Px(this, logical);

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
    private readonly ComboBox _output;
    private readonly PanNote _routeNote;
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
        // No state is a fresh install: the backend default needs no
        // migration.  A 1.0 state has no marker and starts false.
        _trainingPromptDefaultMigrated =
            _restored?.TrainingPromptDefaultMigrated ?? true;
        if (_restored != null)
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
        _bestQualityNote = NativeUi.Text("On = Qwen best  ·  Off = Klein fast", 8.5f, muted: true);
        _resultSearch = NativeUi.Box(); _resultSearch.PlaceholderText = "Search results…";
        _toast = NativeUi.Text("", 10f, bold: true); _toast.Visible = false; _toast.Cursor = Cursors.Hand;
        _toast.BackColor = Theme.AccentSoft; Ui.LogicalPadding(_toast, new Padding(14,10,14,10));
        _toast.Click += (_, _) => { _toast.Visible=false; if (_selectedCard != null) ShowDetail(_selectedCard); LayoutRight(); };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); _toast.Visible=false; LayoutRight(); };
        _dragOverlay = NativeUi.Text("🍳  Drop it anywhere", 16f, bold: true);
        _dragOverlay.Visible=false; _dragOverlay.TextAlign=ContentAlignment.MiddleCenter; _dragOverlay.BackColor=Theme.AccentSoft;
        var history = new PanPlayButton("History", "history");
        history.Click += (_, _) =>
        {
            using var d = new NativeHistoryDialog(_api, TweakFromHistory, UseAsInputAsync, SetWallpaperAsync,
                (owner, file, id, intermediate) => DeleteResultAsync(owner, file, id, intermediate),
                MutationBlock,
                entry => ExplorerWindow.ShowFileAsync(Path.Combine(
                    NativeOutputFolder.ResultFolder(NativeJson.Str(entry, "output_dir"), "", _root),
                    NativeJson.Str(entry, "file") ?? "")),
                HistoryRecordRemoved);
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
        var presets = new PanPlayButton("Saved prompts", "create");
        _openPresets = () =>
        {
            using var d = new NativePresetsDialog(_api,
                () => (_prompt!.Text, CaptureConcreteSettings()),
                (settings, prompt) => { _pendingRerun = null; ApplySettings(settings, prompt, legacy: true); Status("Saved prompt applied."); },
                MutationBlock);
            d.ShowDialog(this);
        };
        presets.Click += (_, _) => _openPresets();
        var models = new PanPlayButton("Models", "models");
        models.Click += (_, _) =>
        {
            using var d = new NativeModelsDialog(_api, RefreshModelsAsync, text => ShowBanner(text),
                job => _downloadJob = job, MutationBlock, _downloadJob);
            d.ShowDialog(this);
        };
        var limits = new PanPlayButton("Help & limits", "info");
        _openLimits = () => NativeLimits.Show(this, _info.ProfileNote, _root, _outputFolder, _updates);
        limits.Click += (_, _) => _openLimits();
        _settingsButton = new PanPlayButton("Settings", "settings");
        _settingsButton.Click += (_, _) => ShowSettings();
        _toolbarButtons.AddRange(new[] { history, models, _settingsButton });
        foreach (var b in _toolbarButtons) _header.Controls.Add(b);
        // Saved prompts / Help & limits stay one click away in the
        // toolbar overflow menu instead of a sidebar.
        _toolTip.SetToolTip(_overflowButton, "Saved prompts and Help & limits");
        _overflowButton.Click += (_, _) =>
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Saved prompts", null, (_, _) => _openPresets?.Invoke());
            menu.Items.Add("Help & limits", null, (_, _) => _openLimits?.Invoke());
            menu.Show(_overflowButton, new Point(0, _overflowButton.Height));
        };
        _header.Controls.Add(_overflowButton);
        headerButtons.Visible = false;
        _header.Controls.Add(headerButtons);

        _health = NativeUi.Text("Starting PanGen…", 8.5f, muted: true);
        Ui.LogicalPadding(_health, new Padding(20, 0, 12, 0));

        // ---- composer ---------------------------------------------------
        _imageLabel = Section("Your image");
        _drop = new DropPanel { AllowDrop = true, Cursor = Cursors.Hand };
        _drop.Click += (_, _) => { if (!_running) PickPhotos(_batch.Count > 0); };
        WireDrop(_drop);
        WireDrop(this);

        _dropButtons = NativeUi.Row();
        var pick = NativeUi.Button("Pick photos");
        pick.Click += (_, _) => PickPhotos(_batch.Count > 0);
        var folder = NativeUi.Button("Choose folder");
        folder.Click += (_, _) => PickFolder(_batch.Count > 0);
        var paste = NativeUi.Button("Paste image");
        paste.Click += async (_, _) => await PasteAsync();
        _clearInput = NativeUi.Button("Clear image");
        _clearInput.Click += (_, _) => { if (_running) return; if (_batch.Count > 0) ConfirmClearBatch(); else ClearInput(); };
        _dropButtons.Controls.AddRange(new Control[] { pick, folder, paste, _clearInput });

        _promptLabel = Section("Background prompt");
        _prompt = NativeUi.Box(multiline: true);
        _prompt.Text = NativeTasks.BackgroundPrompt;
        _prompt.TextChanged += (_, _) => Changed();
        _promptHost = new PanPromptHost(_prompt);
        _useBackgroundPrompt = NativeUi.Button("Use background prompt");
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
            ("landscape", "Wide", "Landscape"),
            ("portrait", "Tall", "Portrait"),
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
        _logoCaption = Caption("The picked model isolates the logo, then PanGen removes the background. It redraws the whole frame, so proofread spelling and colours.");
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
        _routeNote = new PanNote { Font = Theme.Font(10f), TextAlign = ContentAlignment.TopLeft };
        Ui.LogicalPadding(_routeNote, new Padding(14, 10, 14, 10));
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

        _composer.Controls.AddRange(new Control[]
        {
            _actionLabel, _imageLabel, _drop, _dropButtons, _promptLabel, _promptHost,
            _useBackgroundPrompt, _maskPanel, _upscalePanel,
            _backgroundPanel, _logoPanel, _outputLabel, _moreSizes, _output,
            _routeNote,
            _advancedToggle, _advanced,
        });
        foreach (var b in _taskButtons) _header.Controls.Add(b);
        foreach (var b in _editModeButtons) _composer.Controls.Add(b);
        foreach (var b in _sizeButtons) _composer.Controls.Add(b);
        _leftScroll.Controls.Add(_composer);

        // ---- actions ------------------------------------------------------
        _go = new PanPlayButton("Generate", "skillet") { Primary = true };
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
        _bestQuality.Padding = new Padding(34, 6, 10, 6);
        // One visual group, left-aligned with the controls above it:
        // the toggle and its subtext sit directly beside Generate,
        // inside the same card, so it can never read as a Results
        // control.  Cancel/pause join the same card while running.
        _generateGroup.Controls.AddRange(new Control[]
            { _bestQuality, _bestQualityNote, _go, _cancel, _pauseButton, _cancelAllButton });
        _actions.Controls.Add(_generateGroup);
        foreach (var c in new Control[] { _go, _cancel, _pauseButton, _cancelAllButton })
        {
            c.TextChanged += (_, _) => LayoutAll();
            c.VisibleChanged += (_, _) => LayoutAll();
        }
        _bestQuality.VisibleChanged += (_, _) => LayoutAll();
        _bestQualityNote.TextChanged += (_, _) => LayoutAll();

        // ---- right side ---------------------------------------------------
        _banner = new Label
        {
            AutoSize = false, Font = Theme.Font(10f, bold: true), ForeColor = Theme.Text,
            BackColor = Color.FromArgb(28, 52, 46),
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
            "🍳  Make your first wallpaper\r\n\r\nDrop a photo in above. PanGen extends it to fit your screen — or pick Create in the toolbar to make one from words.",
            10f, muted: true);
        _resultsEmpty.TextAlign = ContentAlignment.TopLeft;
        _resultsEmpty.Margin = new Padding(0);
        _results.Controls.Add(_resultsEmpty);
        _resultsScroll.Controls.Add(_results);

        _right.Controls.AddRange(new Control[]
            { _resultsTitle, _outputLink,
              _outputFolderLabel, _outputFolderPath, _outputFolderNote,
              _outputFolderButtons, _banner, _progressPanel, _queuePanel, _resultSearch, _favoritesOnly, _toast, _resultsScroll });
        _resultSearch.TextChanged += (_, _) => ApplyResultFilter();
        _favoritesOnly.On = false;
        _favoritesOnly.OnChanged += (_, _) => ApplyResultFilter();

        Controls.AddRange(new Control[] { _header, _leftScroll, _actions, _right, _health, _detailPanel, _dragOverlay });
        _dragOverlay.BringToFront();
        _bestQuality.OnChanged += (_, _) => ApplyBestQuality();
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
                if (f2 is not TextBoxBase) { e.Handled=true; e.SuppressKeyPress=true; ShowDetail(_selectedCard); return; }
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
            { PersistBatch(); SaveUiState(); return; }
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
        _bestQuality.On = _restored?.BestQuality ?? true;
        _uiStateReady = true;
        ApplyBestQuality(quiet: true);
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
            DeviceDpi, _banner.Visible, H(_banner, _banner.Visible), _toast.Visible, H(_toast, _toast.Visible), panel,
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
            NativeNoteKind.Error => Color.FromArgb(54, 35, 44),
            NativeNoteKind.Neutral => Theme.Surface,
            _ => Color.FromArgb(28, 52, 46),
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
            BestQuality = _bestQuality.On,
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

    private void LayoutAllCore()
    {
        int health = Ui.MeasureHeight(_health, _health.Text, ClientSize.Width);
        _health.SetBounds(0, ClientSize.Height - health, ClientSize.Width, health);
        int bottom = ClientSize.Height - health;
        // D2 desktop layout: one top toolbar, no sidebar. Brand
        // left (skillet mark, PanGen, version as small subtext),
        // task tabs next, History/Models/Settings and the overflow
        // menu on the right. Every label is measured; tabs shrink
        // together on a narrow window instead of clipping.
        int toolbar = S(56);
        _header.SetBounds(0, 0, ClientSize.Width, toolbar);
        _header.BackColor = Theme.Panel;
        int mark = S(34);
        _mark.SetBounds(S(12), (toolbar - mark) / 2, mark, mark);
        int titleW = Ui.MeasureText(_title, _title.Text).Width + S(6);
        int titleH = Ui.MeasureHeight(_title, _title.Text, titleW);
        int subH = Ui.MeasureHeight(_subtitle, _subtitle.Text, titleW);
        int brandY = Math.Max(0, (toolbar - titleH - subH) / 2);
        _title.SetBounds(S(12) + mark + S(8), brandY, titleW, titleH);
        _subtitle.SetBounds(S(12) + mark + S(8), brandY + titleH, titleW, subH);
        int brandW = S(12) + mark + S(8) + titleW + S(14);

        int btnH = S(38), btnY = (toolbar - btnH) / 2;
        var rightWidths = _toolbarButtons
            .Select(b => Ui.MeasureText(b, b.Text).Width + S(52)).ToList();
        int overflowW = Ui.MeasureText(_overflowButton, _overflowButton.Text).Width + S(24);
        int rightW = rightWidths.Sum() + S(6) * _toolbarButtons.Count + overflowW;
        var tabWidths = _taskButtons
            .Select(b => Ui.MeasureText(b, b.Text).Width + S(62)).ToList();
        int tabsAvail = Math.Max(S(200),
            ClientSize.Width - brandW - rightW - S(16));
        int tabsW = tabWidths.Sum() + S(6) * (_taskButtons.Count - 1);
        if (tabsW > tabsAvail && tabsW > 0)
        {
            double scale = (double)(tabsAvail - S(6) * (_taskButtons.Count - 1)) / tabWidths.Sum();
            tabWidths = tabWidths.Select(w => Math.Max(S(64), (int)(w * scale))).ToList();
        }
        int tx = brandW;
        for (int i = 0; i < _taskButtons.Count; i++)
        {
            var b = _taskButtons[i];
            b.Active = b.Key == CurrentTask();
            b.SetBounds(tx, btnY, tabWidths[i], btnH);
            tx += tabWidths[i] + S(6);
        }
        int rx = ClientSize.Width - S(10) - overflowW;
        _overflowButton.SetBounds(rx, btnY, overflowW, btnH);
        for (int i = _toolbarButtons.Count - 1; i >= 0; i--)
        {
            rx -= S(6) + rightWidths[i];
            _toolbarButtons[i].SetBounds(rx, btnY, rightWidths[i], btnH);
        }
        _headerButtons.SetBounds(0, 0, 1, 1);
        // Controls row under the toolbar, Generate grouped with the
        // controls, then the results grid at maximum width and the
        // status bar (_health) along the bottom.
        int main = Math.Max(S(320), ClientSize.Width);
        int top = toolbar;
        UpdateBestQualityUi();
        int actionHeight = LayoutActions(main);
        _leftScroll.SetBounds(0, top, main, Math.Max(S(160), (bottom - top) / 2));
        LayoutComposer();
        int gap = S(8);
        int controlsH = Math.Clamp(_composer.Height,
            S(150), Math.Max(S(150), Math.Min((bottom - top) * 48 / 100,
                bottom - top - actionHeight - gap - S(220))));
        _leftScroll.SetBounds(0, top, main, controlsH);
        _actions.SetBounds(0, top + controlsH, main, actionHeight);
        _right.SetBounds(0, top + controlsH + actionHeight + gap, main,
            Math.Max(S(140), bottom - top - controlsH - actionHeight - gap));
        if (_detailPanel.Visible)
        {
            int dw = Math.Min(S(340), Math.Max(S(260), _right.Width * 32 / 100));
            _detailPanel.SetBounds(ClientSize.Width - dw, toolbar, dw, bottom - toolbar);
            _detailPanel.BringToFront();
        }
        if (_dragOver) { _dragOverlay.SetBounds(S(16), toolbar + S(10), ClientSize.Width - S(32), S(64)); _dragOverlay.BringToFront(); }
        LayoutRight();
        Ui.RepaintHosts(this, _header, _actions, _generateGroup);
    }

    /// The Generate group card: Best quality (when it applies to
    /// this task) with its subtext under it, directly beside
    /// Generate; cancel/pause join the same card while a job runs.
    /// Left-aligned with the composer, wraps only on a narrow pane.
    /// Returns the actions bar height.
    private int LayoutActions(int main)
    {
        int pad = S(10), gap = S(10);
        int available = Math.Max(S(260), main - S(44));
        var items = new List<(Control[] Controls, int W, int H)>();
        if (_bestQuality.Visible)
        {
            int toggleW = Math.Min(S(340), available - pad * 2);
            int noteH = Ui.MeasureHeight(_bestQualityNote,
                _bestQualityNote.Text, toggleW);
            items.Add((new Control[] { _bestQuality, _bestQualityNote },
                toggleW, S(30) + S(2) + noteH));
        }
        var goSize = Ui.ButtonSize(_go, available);
        items.Add((new Control[] { _go }, goSize.Width,
            Math.Max(S(54), goSize.Height)));
        foreach (var button in new[] { _cancel, _pauseButton, _cancelAllButton })
            if (button.Visible)
            {
                var size = Ui.ButtonSize(button, available);
                items.Add((new Control[] { button }, size.Width,
                    Math.Max(S(46), size.Height)));
            }
        // Wrap into rows inside the card.
        var rows = new List<List<int>>();
        var row = new List<int>();
        int rowW = 0;
        for (int i = 0; i < items.Count; i++)
        {
            int need = items[i].W + (row.Count > 0 ? gap : 0);
            if (row.Count > 0 && rowW + need > available - pad * 2)
            {
                rows.Add(row); row = new List<int>(); rowW = 0; need = items[i].W;
            }
            row.Add(i); rowW += need;
        }
        if (row.Count > 0) rows.Add(row);
        int groupW = pad * 2 + rows.Max(r =>
            r.Sum(i => items[i].W) + gap * (r.Count - 1));
        groupW = Math.Min(groupW, available);
        int cy = pad;
        foreach (var r in rows)
        {
            int rowH = r.Max(i => items[i].H);
            int cx = pad;
            foreach (int i in r)
            {
                var (controls, iw, ih) = items[i];
                int iy = cy + (rowH - ih) / 2;
                if (controls.Length == 2)
                {
                    // Toggle on top, its subtext directly under it.
                    controls[0].SetBounds(cx, iy, iw, S(30));
                    controls[1].SetBounds(cx + S(33), iy + S(32),
                        iw - S(33), ih - S(32));
                }
                else controls[0].SetBounds(cx, iy, iw, ih);
                cx += iw + gap;
            }
            cy += rowH + gap;
        }
        int groupH = cy - gap + pad;
        _generateGroup.SetBounds(S(16), S(6), groupW, groupH);
        return groupH + S(12);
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
        _prompt.Text = task == "wallpaper"
            ? NativeTasks.PrefillWallpaperPrompt(text) : text;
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
    private int ComposerWidth()
    {
        int width = _leftScroll.Width - SystemInformation.VerticalScrollBarWidth - S(44);
        return width < S(300) ? Math.Max(S(300), _leftScroll.Width - S(62)) : width;
    }

    /// Everything in the composer whose change can move another
    /// control, and nothing else.  A route refresh after a letter of
    /// prompt usually changes only words inside a note of the same
    /// height, so it must not relayout at all (panhead2016, 2026-12-14:
    /// "every letter, it would jump to the 'advanced' button" -- the
    /// unconditional relayout behind that is in LayoutComposerCore).
    /// The prompt text itself is in here only as the one bit that has
    /// geometry: whether "Use background prompt" shows under it.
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
            _advancedOpen, _moreSizesOpen, SelectedKey(_output), SelectedKey(_model),
            _upscaleScale, _upscaleModel,
            _backgroundMethod, _trimLogo.Checked,
            _input != null, _batch.Count, _mask != null,
            H(_maskState), _clearInput.Visible, _clearInput.Text,
            task == "wallpaper" && _prompt.Text != NativeTasks.BackgroundPrompt,
            EditModelContext(), SelectedKey(_editModel), _routeErrorKind,
            BestQualityApplies(out string bqNote), bqNote,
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
        // selection, so this pass can prove it gave them back.  The
        // old pass hid every task control first and re-showed the
        // chosen task's: hiding the focused prompt made WinForms hand
        // focus to the next visible control, hiding that one handed
        // it on again, and the cascade always stopped at the one
        // control never in the hide list -- More options.
        // Reproduced in Wine 2026-12-14: type "a", wait for the route
        // refresh, and "bcdef" went nowhere with the focus ring on
        // Advanced, exactly as panhead2016 reported from his dad's PC.
        // So nothing is hidden up front now: the pass records what it
        // placed and hides only what it did not, at the end.
        Control? focused = this;
        while (focused is ContainerControl container && container.ActiveControl != null)
            focused = container.ActiveControl;
        if (focused == this) focused = null;
        var caret = focused is TextBox box ? (box.SelectionStart, box.SelectionLength) : ((int, int)?)null;
        var placed = new HashSet<Control>();
        _leftScroll.AutoScrollPosition = Point.Empty;
        int width = ComposerWidth();
        int x = S(22), y = S(12);
        // The authored 930-tall window included: at the roomy sizes
        // the wallpaper route note's second line and Details fell
        // below the scroll viewport (rendered 2026-12-14), so the
        // one sentence before Generate was the thing cut off.
        bool compact = ClientSize.Height < S(980);
        string task = CurrentTask();
        string editMode = CurrentEditMode();
        int Place(Control c, int height, int gap = 10)
        {
            placed.Add(c);
            c.Visible = true;
            c.SetBounds(x, y, width, height);
            y += height + S(gap);
            return height;
        }
        int PlaceLabel(Label l, int gap = 7)
        {
            placed.Add(l);
            l.Visible = true;
            int h = FitLabel(l, width, x, y); y += h + S(gap); return h;
        }
        void Grid(IEnumerable<Control> controls, int columns, int logicalHeight, int gap = 14)
        {
            var list = controls.ToList();
            if (list.Count == 0) return;
            int g = S(8), h = S(logicalHeight);
            // Full-width main pane: pills stay pill-sized, left aligned,
            // instead of stretching across the whole window.
            int w = Math.Min(S(176), (width - (columns - 1) * g) / columns);
            for (int i = 0; i < list.Count; i++)
            {
                placed.Add(list[i]);
                list[i].Visible = true;
                int col = i % columns, row = i / columns;
                int bw = w;
                list[i].SetBounds(x + col * (w + g), y + row * (h + g), bw, h);
            }
            int rows = (list.Count + columns - 1) / columns;
            y += rows * h + (rows - 1) * g + S(gap);
        }

        // A left-aligned row of capped pills inside a tool panel;
        // wraps on a narrow window, never stretches to the pane.
        int PillRow(List<PanChoiceButton> pills, int[] logicalWidths,
            string activeKey, int py)
        {
            int px = 0, rowH = S(38);
            for (int i = 0; i < pills.Count; i++)
            {
                var pill = pills[i];
                pill.Active = pill.Key == activeKey;
                pill.Visible = true;
                int pw = Math.Min(S(logicalWidths[i]), width);
                if (px > 0 && px + pw > width) { px = 0; py += rowH + S(8); }
                pill.SetBounds(px, py, pw, rowH);
                px += pw + S(8);
            }
            return py + rowH;
        }

        foreach (var b in _taskButtons) b.Active = b.Key == task;
        foreach (var b in _editModeButtons) b.Active = b.Key == editMode;
        foreach (var b in _sizeButtons) b.Active = b.Key == SelectedKey(_output);
        // Hidden at the END if this task did not place them -- never
        // up front, and never the control being typed into (above).
        var taskControls = new List<Control> { _imageLabel, _drop, _dropButtons, _promptLabel,
            _promptHost, _useBackgroundPrompt, _maskPanel, _upscalePanel, _backgroundPanel,
            _logoPanel, _outputLabel, _moreSizes, _output };
        // The specific-model pickers live in More options now; their
        // visibility is LayoutAdvanced's, and hiding them here left
        // a blank gap where the combo should be (2026-12-16).
        taskControls.AddRange(_editModeButtons);
        taskControls.AddRange(_sizeButtons);

        _actionLabel.Visible = false;

        void DropButtons()
        {
            // Show the row BEFORE measuring it: Control.Visible is the
            // effective value, so a hidden row reports every button
            // invisible and LayoutAt returns 0 -- the rendered
            // 2026-12-14 redesign had no Pick photos row at all.
            _dropButtons.Visible = true;
            Place(_dropButtons, _dropButtons.LayoutAt(width), 14);
        }
        void Image()
        {
            _imageLabel.Text = _batch.Count > 0 ? $"Your images  ·  {_batch.Count} photos" : "Your image";
            PlaceLabel(_imageLabel, 7);
            Place(_drop, S(_batch.Count > 0 ? 64 : 78), 6);
            DropButtons();
        }
        void Prompt(int logicalHeight = 82)
        {
            _promptLabel.Text = task switch
            {
                "wallpaper" => "Background prompt",
                "create" => "Describe the image",
                "auto" => "What would you like?",
                _ when editMode == "mask_edit" => "What should be in the painted area?",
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
            PlaceLabel(_promptLabel, 7);
            // The rounded host, a little taller than the old square
            // box so its padding comes out of the frame, not the text.
            Place(_promptHost, S((compact ? Math.Min(logicalHeight, 72) : logicalHeight) + 10), 8);
            if (task == "wallpaper" && _prompt.Text != NativeTasks.BackgroundPrompt)
            {
                var size = Ui.ButtonSize(_useBackgroundPrompt, width);
                placed.Add(_useBackgroundPrompt);
                _useBackgroundPrompt.Visible = true;
                _useBackgroundPrompt.SetBounds(x, y, size.Width, size.Height);
                y += size.Height + S(12);
            }
            else y += S(6);
        }
        void Sizes()
        {
            PlaceLabel(_outputLabel, 7);
            string selected = SelectedKey(_output) ?? "auto";
            bool primary = task == "wallpaper"
                ? selected is "iphone" or "ipad" or "ultrawide" or "mac"
                : selected is "square" or "landscape" or "portrait" or "iphone";
            bool combo = task == "auto" || _moreSizesOpen || !primary;
            if (task == "auto")
            {
                // Capped and left-aligned: a size select is not a
                // prompt field and must not span the pane.
                placed.Add(_output);
                _output.Visible = true;
                int fh0 = Ui.FieldHeight(_output);
                _output.SetBounds(x, y, Math.Min(S(380), width), fh0);
                y += fh0 + S(14);
                return;
            }
            var keys = task == "wallpaper"
                ? new[] { "iphone", "ipad", "ultrawide", "mac" }
                : new[] { "square", "landscape", "portrait", "iphone" };
            Grid(keys.Select(k => (Control)_sizeButtons.First(b => b.Key == k)), 4, 38, 6);
            _moreSizes.Text = _moreSizesOpen ? "Fewer sizes" : "More sizes";
            var more = Ui.ButtonSize(_moreSizes, width);
            placed.Add(_moreSizes);
            _moreSizes.Visible = true;
            _moreSizes.SetBounds(x, y, more.Width, more.Height);
            int row = more.Height;
            if (combo)
            {
                // The combo shares the More sizes row when it fits,
                // instead of pushing the model and prompt down a
                // whole extra field; narrow windows stack it.
                placed.Add(_output);
                _output.Visible = true;
                int fh = Ui.FieldHeight(_output);
                int comboX = x + more.Width + S(8);
                if (width - more.Width - S(8) >= S(190))
                {
                    _output.SetBounds(comboX, y + Math.Max(0, (more.Height - fh) / 2),
                        Math.Min(S(380), width - more.Width - S(8)), fh);
                    row = Math.Max(row, fh);
                }
                else
                {
                    _output.SetBounds(x, y + more.Height + S(7), Math.Min(S(380), width), fh);
                    row = more.Height + S(7) + fh;
                }
            }
            y += row + S(combo ? 12 : 8);
        }
        void Mask()
        {
            if (_input == null) return;
            var (paint, clear) = ((Button, Button))_maskPanel.Tag!;
            var ps = Ui.ButtonSize(paint, width);
            var cs = Ui.ButtonSize(clear, width);
            paint.SetBounds(0, 0, ps.Width, ps.Height);
            int py;
            if (ps.Width + S(8) + cs.Width <= width)
            {
                clear.SetBounds(ps.Width + S(8), 0, cs.Width, cs.Height);
                py = Math.Max(ps.Height, cs.Height) + S(7);
            }
            else
            {
                clear.SetBounds(0, ps.Height + S(7), cs.Width, cs.Height);
                py = ps.Height + S(7) + cs.Height + S(7);
            }
            py += FitLabel(_maskState, width, 0, py);
            Place(_maskPanel, py, 14);
        }
        void Background()
        {
            var caption = _backgroundPanel.Controls.OfType<Label>().First(l => (string?)l.Tag == "caption");
            int py = FitLabel(caption, width, 0, 0) + S(9);
            py = PillRow(_backgroundButtons, new[] { 210, 210 },
                _backgroundMethod, py);
            Place(_backgroundPanel, py, 14);
        }
        void Logo()
        {
            // The tick at its real wrapped height, the sentence
            // under it, both measured at this width and DPI -- the
            // composer scrolls, so nothing here is squeezed to fit
            // a guessed panel height.
            _trimLogo.Width = width;
            ((ResponsiveCheckBox)_trimLogo).FitHeight();
            _trimLogo.SetBounds(0, 0, width, _trimLogo.Height);
            var caption = _logoCaption;
            string stage1 = NativeEditModel.Short(NativeEditModel.Effective(
                _logoModelPick, _editModels, "logo"));
            caption.Text = $"{stage1} isolates the logo, then PanGen removes the background. {stage1} redraws the whole frame, so proofread spelling and colours.";
            int py = _trimLogo.Height + S(7);
            py += FitLabel(caption, width, 0, py);
            Place(_logoPanel, py, 14);
        }
        void Upscale()
        {
            int py = 0;
            var caption = _upscalePanel.Controls.OfType<Label>().First(l => (string?)l.Tag == "caption");
            caption.Font = Theme.Font(10f, bold: true); caption.ForeColor = Theme.Text;
            py += FitLabel(caption, width, 0, py) + S(7);
            py = PillRow(_upscaleScaleButtons, new[] { 96, 150, 190, 160 },
                _upscaleScale, py) + S(12);
            bool custom = _upscaleScale == "custom";
            _upscaleWidthLabel.Visible = custom; _upscaleWidth.Visible = custom;
            if (custom)
            {
                int fh = Ui.FieldHeight(_upscaleWidth);
                int lh = FitLabel(_upscaleWidthLabel, Math.Min(S(220), width), 0, py);
                _upscaleWidth.SetBounds(0, py + lh + S(4),
                    Math.Min(S(170), width), fh);
                py += lh + S(4) + fh + S(12);
            }
            py += FitLabel(_upscaleModelLabel, width, 0, py) + S(7);
            py = PillRow(_upscaleModelButtons, new[] { 230, 230 },
                _upscaleModel, py);
            Place(_upscalePanel, py, 14);
        }
        string kind = NativeJson.Str(_route, "route") ?? EffectiveAction();
        // Paint an area always runs the best installed FLUX.1 Fill
        // (backend resolve_mask_model); showing the wallpaper chooser
        // sitting on Qwen there would be a lie, so no picker.
        bool picker = task == "wallpaper"
            || (task == "auto" && kind == "extend");
        _modelFixed.Text = kind switch
        {
            "mask_edit" => _profile == "16gb" ? "Paint an area runs an installed FLUX.1 Fill model — Qwen cannot do painted masks." : "Paint an area runs an installed FLUX.1 Fill model.",
            "upscale" => (_upscaleModel == "remacri" ? "Remacri 4x · non-commercial" : "RealESRGAN x4plus") + ".",
            "background" => _backgroundMethod == "solid"
                ? "No model — solid-background flood fill."
                : "BiRefNet AI cutout, on the CPU.",
            "logo" => NativeEditModel.Label(_editModels, NativeEditModel.Effective(
                    _logoModelPick, _editModels, "logo"))
                + ", then background removal — picked for Cut out a logo.",
            "extend" => "The selected wallpaper model above.",
            "edit" => NativeEditModel.Label(_editModels, NativeEditModel.Effective(
                    _editModelPick, _editModels, "edit"))
                + " — picked for Edit. Fixed steps; the wallpaper steps override does not apply.",
            "create" => NativeEditModel.Label(_editModels, NativeEditModel.Effective(
                    _createModelPick, _editModels, "create"))
                + " — picked for Create.",
            _ => "The model depends on the route Auto chooses.",
        };
        // Best quality + Generate live in the sticky row under the
        // controls (refined 2.0 layout), not inside the composer.
        void Model() { }
        void EditModel()
        {
            if (EditModelContext() == null) return;
            SyncEditModelPicker();
        }

        switch (task)
        {
            case "wallpaper":
                // Photo, size, model, then prompt: the model panhead2016
                // is testing is chosen before the words, and the
                // whole flow fits the authored window better.
                Image(); Sizes(); Model(); Prompt(46);
                break;
            case "create":
                // Model before the prompt, like Edit: which model
                // will run is chosen before the words, never hidden
                // in Advanced or fixed behind the user's back.
                EditModel(); Prompt(56); Sizes();
                if (_input != null || _batch.Count > 0)
                {
                    // Create ignores images in the backend; say so and
                    // leave the clear route visible rather than implying
                    // a reference image.
                    _imageLabel.Text = _batch.Count > 0
                        ? "Create does not use the queued images"
                        : "Create does not use the current image";
                    PlaceLabel(_imageLabel, 7);
                    DropButtons();
                }
                break;
            case "upscale":
                Image(); Upscale();
                break;
            case "auto":
                // An Auto edit or create (or its plain refusal)
                // shows the same picker before the prompt, serving
                // that route's own pick; Extend keeps its own.
                Image(); EditModel(); Prompt(50); Sizes(); Model();
                break;
            default: // Edit
                Image();
                // 2x2 at every width: each button gets half the
                // composer instead of a third, so "Remove
                // background" and its detail wrap less than they did
                // in the old three-across grid, and the second row
                // costs scroll, never clipping.
                Grid(_editModeButtons, 4, 44, 8);
                if (editMode == "mask_edit") { Mask(); Prompt(46); }
                else if (editMode == "background") Background();
                else if (editMode == "logo") { EditModel(); Prompt(46); Logo(); }
                else { EditModel(); Prompt(50); }
                break;
        }

        _routeNote.Visible = true;
        y += FitLabel(_routeNote, width, x, y) + S(12);
        var toggle = Ui.ButtonSize(_advancedToggle, width);
        _advancedToggle.SetBounds(x, y, Math.Min(Math.Max(toggle.Width, S(190)), width), toggle.Height);
        y += toggle.Height + S(8);
        _advanced.Visible = _advancedOpen;
        if (_advancedOpen) Place(_advanced, LayoutAdvanced(width), 12);
        foreach (var c in taskControls)
            if (!placed.Contains(c)) c.Visible = false;
        _composer.SetBounds(0, 0, _leftScroll.Width - SystemInformation.VerticalScrollBarWidth, y + S(16));
        _leftScroll.AutoScrollMinSize = new Size(0, y + S(16));
        _leftScroll.SyncScrollbars(scrollY);
        // Belt and braces over the no-hide rule: if anything in the
        // pass still moved the keyboard, the control that had it (and
        // its caret) gets it back, and the scroll position is the
        // last word -- focusing a control can ask WinForms to scroll
        // it into view, and typing must never move this column.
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
        Ui.RepaintHosts(_leftScroll, _composer, _maskPanel, _upscalePanel, _backgroundPanel, _logoPanel, _advanced);
    }

    private readonly List<(Label Label, Control Field, int Column, int Columns)> _advancedFields = new();
    private Label _advancedNote = null!;
    private Label _alsoMakeLabel = null!;
    private Label _alsoMakeNote = null!;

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
            "Auto steps: Qwen wallpaper 25 a stage, FLUX Fill 28. Edit steps are fixed and a wallpaper override is ignored there: Qwen Edit 25, Qwen Cut out a logo 40, Klein 4 (distilled). Guidance 30 is the official FLUX Fill value and does not apply to Qwen or Klein. Edits have no strength, denoise, negative prompt, or CFG control: the official graphs do not support them meaningfully.");
        _alsoMakeLabel = Section("Also make for each photo");
        _alsoMakeNote = Caption(
            "Extra fixed frames per photo, on top of the output size above. Extend batches only — an Edit prompt and a background prompt are different things, so Edit batches stay original-size. Candidates above means candidates per image (per frame, when also-make is on). A fixed seed is offset per photo so a batch does not reuse one seed for every photo.");
        _advanced.Controls.AddRange(new Control[]
            { _modelLabel, _model, _editModelLabel, _editModel, _editModelNote,
              _autoButton, _routeDetail, _sizeDetail, _modelNote, _modelFixed,
              _advancedNote, _transparent, _ultra7680, _fallback, _alsoMakeLabel, _alsoMakeNote });
        foreach (var check in _alsoMake.Values) _advanced.Controls.Add(check);
    }

    private int LayoutAdvanced(int width)
    {
        int y = S(6);
        string task = CurrentTask();
        string kind = NativeJson.Str(_route, "route") ?? EffectiveAction();
        // Auto and every technical essay live here, not in the main flow.
        _autoButton.Visible = task != "auto";
        if (_autoButton.Visible)
        {
            var ab = Ui.ButtonSize(_autoButton, width);
            _autoButton.SetBounds(0, y, Math.Min(width, ab.Width), ab.Height);
            y += ab.Height + S(12);
        }
        // Specific model forcing lives here in More options (2.0).
        _modelLabel.Text = "Specific model (wallpaper)";
        _editModelLabel.Text = "Specific model (Edit / Create / Cut out a logo)";
        bool showWall = task == "wallpaper" || kind == "extend";
        bool showEdit = EditModelContext() != null;
        _modelLabel.Visible = _model.Visible = showWall;
        _editModelLabel.Visible = _editModel.Visible = showEdit;
        _editModelNote.Visible = showEdit && _editModelNote.Text != "";
        if (showWall) { y += FitLabel(_modelLabel, width, 0, y) + S(5); _model.SetBounds(0,y,Math.Min(S(480),width),Ui.FieldHeight(_model)); y += Ui.FieldHeight(_model)+S(10); }
        if (showEdit) { SyncEditModelPicker(); y += FitLabel(_editModelLabel, width, 0, y) + S(5); _editModel.SetBounds(0,y,Math.Min(S(480),width),Ui.FieldHeight(_editModel)); y += Ui.FieldHeight(_editModel)+S(6); if (_editModelNote.Visible) y += FitLabel(_editModelNote,width,0,y)+S(10); }
        foreach (var detail in new[] { _routeDetail, _sizeDetail, _modelFixed })
        {
            detail.Visible = detail.Text != "";
            if (detail.Visible) y += FitLabel(detail, width, 0, y) + S(8);
        }
        _modelNote.Visible = (task == "wallpaper" || kind == "extend") && _modelNote.Text != "";
        if (_modelNote.Visible) y += FitLabel(_modelNote, width, 0, y) + S(10);
        bool generative = kind is "edit" or "create" or "extend" or "mask_edit" or "logo" || _route == null;
        // Guidance is FLUX Fill's; a missing route no longer shows it
        // for a mode already known not to be Fill's.
        var visibleFields = _advancedFields.Where(f =>
            generative && (f.Field != _guidance || kind is "extend" or "mask_edit" or "auto")
            && (f.Field != _attempts || kind is not ("upscale" or "background"))).ToList();
        foreach (var (label, field, _, _) in _advancedFields)
            label.Visible = field.Visible = visibleFields.Any(f => f.Field == field);
        var rows = new[]
        {
            visibleFields.Where(f => f.Field == _resolution || f.Field == _attempts).ToList(),
            visibleFields.Where(f => f.Field != _resolution && f.Field != _attempts).ToList(),
        };
        foreach (var row in rows.Where(r => r.Count > 0))
        {
            // Selects and number fields are capped, left-aligned;
            // only prompt/text fields may span the pane.
            int Cap(Control field) => Math.Min(width, S(field == _resolution ? 360
                : field is NumericUpDown ? 180 : 230));
            var caps = row.Select(f => Cap(f.Field)).ToList();
            bool stack = row.Count > 1
                && (width < S(430) || caps.Sum() + (row.Count - 1) * S(12) > width);
            int labelHeight = 0, fieldHeight = 0, cursorX = 0;
            for (int i = 0; i < row.Count; i++)
            {
                var (label, field, _, _) = row[i];
                int w = caps[i];
                int x = stack ? 0 : cursorX;
                cursorX += w + S(12);
                int lh = FitLabel(label, Math.Max(w, S(170)), x, y);
                int fh = Ui.FieldHeight(field);
                if (stack)
                {
                    field.SetBounds(0, y + lh, w, fh);
                    y += lh + fh + S(8);
                }
                else
                {
                    labelHeight = Math.Max(labelHeight, lh);
                    fieldHeight = Math.Max(fieldHeight, fh);
                    field.Tag = (x, w, fh);
                }
            }
            if (!stack)
            {
                foreach (var (_, field, _, _) in row)
                {
                    var (x, w, fh) = ((int, int, int))field.Tag!;
                    field.SetBounds(x, y + labelHeight, w, fh);
                }
                y += labelHeight + fieldHeight + S(10);
            }
        }
        _advancedNote.Visible = generative;
        if (_advancedNote.Visible) y += FitLabel(_advancedNote, width, 0, y) + S(10);
        var checks = new List<CheckBox>();
        if (kind is "edit" or "create") checks.Add(_transparent);
        if (task == "wallpaper" || kind == "extend") { checks.Add(_ultra7680); checks.Add(_fallback); }
        foreach (var check in new[] { _transparent, _ultra7680, _fallback })
            check.Visible = checks.Contains(check);
        foreach (var check in checks)
        {
            check.Width = width; ((ResponsiveCheckBox)check).FitHeight();
            check.SetBounds(0, y, width, check.Height);
            y += check.Height + S(7);
        }
        bool also = _batch.Count > 0 && (task == "wallpaper" || kind == "extend");
        _alsoMakeLabel.Visible = _alsoMakeNote.Visible = also;
        foreach (var check in _alsoMake.Values) check.Visible = also;
        if (also)
        {
            y += S(8) + FitLabel(_alsoMakeLabel, width, 0, y + S(8)) + S(7);
            int cx = 0, rowHeight = 0;
            foreach (var check in _alsoMake.Values)
            {
                int w = Math.Min(width, TextRenderer.MeasureText(check.Text, check.Font).Width + S(38));
                if (cx > 0 && cx + w > width) { cx = 0; y += rowHeight + S(4); rowHeight = 0; }
                check.Width = w; ((ResponsiveCheckBox)check).FitHeight();
                check.SetBounds(cx, y, w, check.Height);
                rowHeight = Math.Max(rowHeight, check.Height);
                cx += w + S(8);
            }
            y += rowHeight + S(8);
            y += FitLabel(_alsoMakeNote, width, 0, y) + S(6);
        }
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
    }

    private void LayoutRightCore()
    {
        int width = _right.ClientSize.Width - S(32);
        if (width < S(180)) return;
        int x = S(16), y = S(10);
        // Results header: title, search, Favorites, and the output
        // folder tucked behind a link — not a big block up top.
        int searchW = Math.Max(S(140), Math.Min(S(320), width * 34 / 100));
        int favW = Ui.MeasureText(_favoritesOnly, "Favorites").Width + S(44);
        int linkW = Ui.MeasureText(_outputLink, "Output folder  ⌄").Width + S(14);
        _resultsTitle.SetBounds(x, y,
            Ui.MeasureText(_resultsTitle, _resultsTitle.Text).Width + S(10), S(30));
        _outputLink.Text = _outputExpanded ? "Output folder  ⌄" : "Output folder  ›";
        _outputLink.SetBounds(x + width - linkW, y + S(3), linkW, S(26));
        _favoritesOnly.SetBounds(x + width - linkW - S(8) - favW, y, favW, Ui.FieldHeight(_resultSearch));
        _resultSearch.SetBounds(x + width - linkW - S(8) - favW - S(8) - searchW, y,
            searchW, Ui.FieldHeight(_resultSearch));
        y += Ui.FieldHeight(_resultSearch) + S(10);
        bool showOutput = _outputExpanded || _outputFolderError != null;
        _outputFolderLabel.Visible = _outputFolderPath.Visible =
            _outputFolderNote.Visible = _outputFolderButtons.Visible = showOutput;
        if (showOutput)
        {
            y += FitLabel(_outputFolderLabel, width, x, y) + S(2);
            y += FitLabel(_outputFolderPath, width, x, y) + S(2);
            y += FitLabel(_outputFolderNote, width, x, y) + S(6);
            int folderButtons = _outputFolderButtons.LayoutAt(width);
            _outputFolderButtons.SetBounds(x, y, width, folderButtons);
            y += folderButtons + S(12);
        }
        if (_banner.Visible) y += FitLabel(_banner, width, x, y) + S(10);

        if (_progressPanel.Visible)
        {
            int py = 0;
            bool batch = _batchHeadline.Text != "";
            _batchHeadline.Visible = _batchBar.Visible = _batchDetail.Visible = batch;
            if (batch)
            {
                py += FitLabel(_batchHeadline, width, 0, py) + S(4);
                _batchBar.SetBounds(0, py, width, S(12)); py += S(18);
                py += FitLabel(_batchDetail, width, 0, py) + S(8);
            }
            bool progress = _progressHeadline.Text != "";
            // Hidden, not just unplaced: an opaque progress bar left
            // at its default bounds covered the start of a status-only
            // panel ("e saved batch queue...", rendered 2026-12-14).
            _progressHeadline.Visible = _progressBar.Visible = _progressDetail.Visible = progress;
            if (progress)
            {
                py += FitLabel(_progressHeadline, width, 0, py) + S(4);
                _progressBar.SetBounds(0, py, width, S(12)); py += S(18);
                py += FitLabel(_progressDetail, width, 0, py) + S(6);
            }
            _status.Visible = _status.Text != "";
            if (_status.Visible) py += FitLabel(_status, width, 0, py) + S(4);
            _progressPanel.SetBounds(x, y, width, py);
            y += py + S(10);
        }

        if (_queuePanel.Visible)
        {
            int height = Math.Clamp(_right.ClientSize.Height * 38 / 100, S(220), S(420));
            _queuePanel.SetBounds(x, y, width, height);
            int qy = FitLabel(_queueTitle, width, 0, 0) + S(4);
            int buttons = _queueButtons.LayoutAt(width);
            _queueButtons.SetBounds(0, qy, width, buttons); qy += buttons + S(4);
            qy += FitLabel(_queueNote, width, 0, qy) + S(4);
            _queue.RowTemplate.Height = S(58);
            foreach (DataGridViewRow row in _queue.Rows) row.Height = S(58);
            if (_queue.Columns.Count > 0) _queue.Columns[0].Width = S(82);
            _queue.SetBounds(0, qy, width, Math.Max(S(60), height - qy));
            y += height + S(12);
        }

        if (_toast.Visible) y += FitLabel(_toast, width, x, y) + S(10);
        _resultsScroll.SetBounds(x, y, width + S(16), Math.Max(S(80), _right.ClientSize.Height - y));
        // The vertical scrollbar's width is always reserved (rendered
        // 2026-12-14: cards at the full width made a horizontal
        // scrollbar appear the moment the vertical one did).
        int content = Math.Max(S(180),
            width + S(16) - SystemInformation.VerticalScrollBarWidth);
        // Cards are restacked only when their own geometry can have
        // changed: content width, DPI, or a card/title/failure added.
        // A progress panel growing above them moves the scroll host,
        // never the cards, and the scroll position is not reset.
        string resultsKey = $"{content}|{DeviceDpi}|{_results.Controls.Count}|{_resultsEmpty.Visible}";
        if (resultsKey != _resultsLayoutKey)
        {
            int scrollY = _resultsScroll.ScrollY;
            _resultsScroll.AutoScrollPosition = Point.Empty;
            int ry = 0;
            int cols = Math.Max(1, content / S(150));   // small previews, ~6 across
            int tileW = (content - (cols - 1) * S(10)) / cols;
            int col = 0, rowH = 0, rowY = 0;
            void FlushRow() { if (col > 0) { ry = rowY + rowH + S(10); col = 0; rowH = 0; } }
            foreach (Control card in _results.Controls)
            {
                if (!card.Visible) continue;
                if (card is NativeCard or PanProgressTile)
                {
                    card.Width = tileW;
                    if (card is NativeCard nc) LayoutCard(nc); else card.Height = S(190);
                    if (col == 0) rowY = ry;
                    card.SetBounds(col * (tileW + S(10)), rowY, tileW, card.Height);
                    rowH = Math.Max(rowH, card.Height);
                    if (++col >= cols) FlushRow();
                }
                else
                {
                    FlushRow();
                    card.Width = Math.Max(S(180), content - S(4));
                    if (card is ResponsiveLabel l) l.FitHeight();
                    ry += card.Margin.Top;
                    card.SetBounds(0, ry, card.Width, card.Height);
                    ry += card.Height + card.Margin.Bottom;
                }
            }
            FlushRow();
            ry += S(16);
            _results.SetBounds(0, 0, content, ry);
            _resultsScroll.AutoScrollMinSize = new Size(0, ry);
            _resultsScrollY = LayoutLogic.ClampScroll(scrollY, ry, _resultsScroll.ClientSize.Height);
            _resultsLayoutKey = resultsKey;
        }
        else
            _resultsScrollY = LayoutLogic.ClampScroll(
                _resultsScroll.ScrollY, _results.Height, _resultsScroll.ClientSize.Height);
        _rightGeometry = RightGeometry();
        Ui.RepaintHosts(_right, _progressPanel, _queuePanel, _resultsScroll, _results);
    }

    /// Result card: picture area in logical units, title/meta/actions
    /// measured, so scaled text takes room from the picture, never clips.
    private void LayoutCard(Control card)
    {
        if (card is NativeCard)
        {
            card.Padding = new Padding(S(6));
            foreach (Control c in card.Controls)
            {
                if (c is NativeImagePreview pic) { pic.Visible = true; pic.SetBounds(S(6), S(6), Math.Max(1, card.Width - S(12)), Math.Max(1, card.Height - S(12))); }
                else c.Visible = false;
            }
            var img = (card as NativeCard)?.ImageSize;
            double aspect = img is { W: > 0, H: > 0 } s ? (double)s.H / s.W : 1.2;
            card.Height = (int)Math.Clamp(card.Width * aspect, S(130), S(240));
            foreach (Control c in card.Controls)
                if (c is NativeImagePreview pic) pic.SetBounds(S(6), S(6), Math.Max(1, card.Width - S(12)), Math.Max(1, card.Height - S(12)));
            return;
        }
        card.Padding = new Padding(S(16));
        int inner = card.Width - card.Padding.Horizontal;
        int text = 0, actions = 0;
        foreach (Control c in card.Controls)
        {
            if (c is ResponsiveLabel l) { l.Width = inner; l.FitHeight(); text += l.Height; }
            else if (c is RowPanel r) { actions = r.LayoutAt(inner); r.Height = actions; }
        }
        int innerLogical = DeviceDpi > 0 ? inner * 96 / DeviceDpi : inner;
        card.Height = S(NativeResultCard.PictureLogicalHeight(
                innerLogical, (card as NativeCard)?.ImageSize))
            + text + actions + card.Padding.Vertical;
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
            _health.Text = "Ready  ·  " + _outputFolder + "  ·  " + _profile + " profile";
            _healthDetail = $"{_profile} profile  ·  ComfyUI {NativeJson.Str(health, "comfyui")}"
                + $"  ·  Klein model {NativeJson.Str(health, "klein_model")}"
                + (_info.FromServer ? "" : "  ·  size labels built in");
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
            var usable = _models.OfType<JsonObject>()
                .Where(m => NativeJson.Bool(m, "installed") != false).ToList();
            if (usable.Count == 0)
                _model.Items.Add(new Choice("", "No wallpaper model installed — open Models"));
            foreach (var m in _models.OfType<JsonObject>())
                _model.Items.Add(new Choice(NativeJson.Str(m, "key") ?? "",
                    NativeModels.ShortLabel(m)
                    + (NativeJson.Bool(m, "installed") == false ? "  ·  not installed" : "")));
            var wanted = NativeModels.PickKey(_models.OfType<JsonObject>(),
                preferred, backendDefault) ?? "";
            SelectKey(_model, wanted);
            if (_model.SelectedIndex < 0 && _model.Items.Count > 0) _model.SelectedIndex = 0;
        }
        finally { _applying = false; }
        ModelNote();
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
                    ? "Wallpaper needs \"Qwen 2.1 Outpaint\" or a \"FLUX.1 Fill Q6_K/Q8_0/Q3_K_S\" model from Models. Edit and Create use Best quality."
                    : "Wallpaper needs a \"FLUX.1 Fill Q3_K_S\" model from Models. Edit and Create use Best quality.";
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
            if (CurrentTask() == "wallpaper")
                _prompt.Text = NativeTasks.PrefillWallpaperPrompt(_prompt.Text);
            // This slot now holds what was applied, blank logo
            // instructions included.
            RememberPrompt();
            _moreSizesOpen = CurrentTask() == "auto";
            if (CurrentTask() == "auto" && s.Output == "original"
                && _input == null && _batch.Count == 0) s.Output = "auto";
            FillOutputs(s.Output);
            SelectKey(_resolution, s.Resolution);
            if (s.Model != null && _models.OfType<JsonObject>().Any(m =>
                    NativeJson.Str(m, "key") == s.Model && NativeJson.Bool(m, "installed") != false))
                SelectKey(_model, s.Model);
            _upscaleScale = ValidPill(_upscaleScaleButtons, s.UpscaleScale, "2");
            _upscaleModel = ValidPill(_upscaleModelButtons, s.UpscaleModel, "realesrgan");
            _backgroundMethod = ValidPill(_backgroundButtons, s.BackgroundMethod, "ai");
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

    private void UpdateToolUi()
    {
        _maskState.Text = _input?.Bitmap == null && _input != null
            ? "This image could not be previewed, so there is nothing to paint on. " + (_input.PreviewError ?? "")
            : _mask != null
                ? $"Area painted  ·  feather {_maskFeather}px"
                : "Nothing painted yet";
        _clearInput.Text = _batch.Count > 0 ? "Clear batch" : "Clear image";
        _clearInput.Visible = _input != null || _batch.Count > 0;
        UpdateBestQualityUi();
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
        _routeNote.Text = NativeModelGuidance.Append(
            _routeError != null ? PlainRouteError(_routeError) : RouteSummary(), missing);
        _routeNote.Kind = NativeNotes.ForRoute(_routeError, missing != null);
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
        UpdateBestQualityUi();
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
        _sizeDetail.Text = NativeText.SizeDetail(_route, CaptureSettings(), _info, _models,
            _batch.Count == 0 ? _input?.Size : null, _batch.Count);
        _routeDetail.Text = string.Join("\r\n\r\n", new[]
        {
            NativeJson.Str(_route, "note") ?? "",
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
            _dragOverlay.Text = "🍳  Drop it anywhere\r\n" + CurrentTask() + "  ·  " + (SelectedKey(_output) ?? "auto")
                + (BestQualityApplies(out string _) ? "  ·  " + (_bestQuality.On ? "Best quality" : "Fast") : "");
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
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(52, 44, 84);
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

    private static string ShortPrompt(string prompt) => NativeText.ShortPrompt(prompt);

    private void AddRunTitle(string text)
    {
        _resultsEmpty.Visible = false;
        var label = NativeUi.Text(text, 11f, bold: true);
        label.AutoSize = false;
        label.Width = Math.Max(S(180), _results.Width - S(4));
        label.TextAlign = ContentAlignment.TopLeft;
        label.Margin = new Padding(0, S(14), 0, S(4));
        label.Tag = "run-title";
        _results.Controls.Add(label);
        LayoutRight();
        ScrollResults();
    }

    private void AddFailure(string title, string message)
    {
        _resultsEmpty.Visible = false;
        var label = new ResponsiveLabel
        {
            AutoSize = false, Font = Theme.Font(9.5f), ForeColor = NativeUi.Bad,
            BackColor = Color.FromArgb(46, 28, 32), Padding = Ui.Scale(this, new Padding(12, 9, 12, 9)),
            Text = title + " failed — skipped, the batch carried on.\r\n" + message,
            TextAlign = ContentAlignment.TopLeft, Margin = new Padding(0, 0, 0, S(10)),
        };
        label.Width = Math.Max(S(180), _results.Width - S(4));
        label.Tag = "failure";
        _results.Controls.Add(label);
        // Failures are capped like cards: a bad 2,000-photo night
        // must not leave 2,000 live labels either.  The queue and
        // its saved errors remain the full record.
        var failures = _results.Controls.Cast<Control>()
            .Where(c => (string?)c.Tag == "failure").ToList();
        foreach (var old in failures.Take(NativeResultCard.CardsToTrim(failures.Count)))
        {
            _results.Controls.Remove(old);
            old.Dispose();
        }
        _resultsLayoutKey = null;
        LayoutRight();
        ScrollResults();
    }

    private void ScrollResults() => BeginInvoke(() =>
    {
        // VerticalScroll.Maximum is the content height, not the last
        // scroll position: using it scrolled a short results list past
        // its own title (rendered 2026-12-14).
        int max = Math.Max(0, _results.Height - _resultsScroll.ClientSize.Height);
        _resultsScroll.SyncScrollbars(max);
        Ui.RepaintHosts(_resultsScroll, _results);
    });

    /// One built card and the parts its thumbnail still has to fill.
    private sealed record ResultCardParts(
        NativeCard Card, NativeImagePreview Picture, Label Meta, string File);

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
        var title = NativeUi.Text(cardTitle, 11f, bold: true);
        title.Dock = DockStyle.Top;
        var meta = NativeUi.Text(file
            + (string.IsNullOrWhiteSpace(metaLine) ? "" : "\r\n" + metaLine)
            + "\r\n" + NativeText.ResultMeta(result), 8.5f, muted: true);
        meta.Dock = DockStyle.Top;
        meta.TextAlign = ContentAlignment.TopLeft;
        // Any really transparent result gets the checkerboard, not
        // only a background cutout: an upscaled transparent logo is
        // the case that showed glitch bars (panhead2016, 2026-12-14).
        var picture = new NativeImagePreview
        {
            Dock = DockStyle.Fill,
            BackColor = NativeUi.Field, Cursor = before != null ? Cursors.Hand : Cursors.Default,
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
        card.TitleText = cardTitle; card.MetaText = meta.Text; card.FileName = file;
        card.Kind = kind; card.Result = result; card.Before = before; card.Picture = picture;
        card.Favorite = _favorites.Contains(file) || (resultId != null && _favorites.Contains(resultId));
        card.Controls.Add(picture);
        card.Controls.Add(actions);
        card.Controls.Add(meta);
        card.Controls.Add(title);
        picture.Click += (_, _) => ShowDetail(card);
        card.Click += (_, _) => ShowDetail(card);
        card.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowResultMenu(card, e.Location); };
        picture.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowResultMenu(card, e.Location); };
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
            foreach (var same in _results.Controls.OfType<NativeCard>()
                         .Where(c => NativeHistoryRestore.SameResult(c.Identity, keys)).ToList())
            {
                _results.Controls.Remove(same);
                same.Dispose();
            }
        var parts = BuildResultCard(result, before, routeKind);
        parts.Card.IsNew = true;
        _selectedCard = parts.Card;
        _results.Controls.Add(parts.Card);
        _results.Controls.SetChildIndex(parts.Card, _results.Controls.GetChildIndex(_resultsEmpty) + 1);
        RemoveProgressTile();
        ShowToast(parts.Card);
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
            parts.Meta.Text += "\r\nPreview could not be loaded — the file may be corrupt or gone.";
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

        // Built a few at a time with the window breathing between
        // chunks, and none of them on screen yet: 60 cards is
        // hundreds of controls, and launch must stay usable while
        // they are made, then see them land in one layout pass.
        var built = new List<(JsonObject Card, ResultCardParts Parts)>();
        int seen = 0;
        foreach (var card in plan.Cards)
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
        // Whatever this session made while History was loading or
        // the cards were building outranks the restore: its cards
        // stay, a restored twin of one is dropped, and the block is
        // cut to the room the pane's own cap leaves, newest kept.
        var existing = _results.Controls.OfType<NativeCard>().ToList();
        var keep = _historyCleared ? new List<(JsonObject Card, ResultCardParts Parts)>()
            : built.Where(b => !existing.Any(e => NativeHistoryRestore.SameResult(
                  e.Identity, b.Parts.Card.Identity))
              && !b.Parts.Card.Identity.Any(_removedResults.Contains)).ToList();
        int room = NativeResultCard.MaxCards - existing.Count;
        if (room > 0 && keep.Count > room) keep = keep.Take(room).ToList();   // newest kept
        else if (room <= 0) keep.Clear();
        foreach (var dropped in built.Except(keep)) dropped.Parts.Card.Dispose();
        built = keep;
        if (built.Count == 0) return;
        plan = plan with { Cards = built.Select(b => b.Card).ToList() };
        var parts = built.Select(b => b.Parts).ToList();

        bool hadSession = _results.Controls.Cast<Control>()
            .Any(c => !ReferenceEquals(c, _resultsEmpty) && c.Visible);
        int scrollY = _resultsScroll.ScrollY;
        _resultsEmpty.Visible = false;
        var heading = NativeUi.Text("Earlier results", 11f, bold: true);
        heading.Width = Math.Max(S(180), _results.Width - S(4));
        heading.Margin = new Padding(0, S(8), 0, S(2));
        heading.Tag = "restored-title";
        var note = NativeUi.Text(plan.Note, 9f, muted: true);
        note.Width = heading.Width;
        note.Margin = new Padding(0, 0, 0, S(10));
        note.Tag = "restored-title";
        var block = new List<Control> { heading, note };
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
        PruneRestoredHeading();
        if (!_results.Controls.Cast<Control>()
                .Any(c => !ReferenceEquals(c, _resultsEmpty) && c.Visible))
            _resultsEmpty.Visible = true;
        _resultsLayoutKey = null;
        LayoutRight();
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
        PruneRestoredHeading();
        if (!_results.Controls.OfType<NativeCard>().Any()
            && !_results.Controls.Cast<Control>().Any(c => (string?)c.Tag == "failure"))
        {
            // Nothing left to title: the run headings go too, and the
            // quiet empty side comes back.
            foreach (var title in _results.Controls.Cast<Control>()
                         .Where(c => (string?)c.Tag == "run-title").ToList())
            {
                _results.Controls.Remove(title);
                title.Dispose();
            }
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

    private void SetRunning(bool running, bool batch = false)
    {
        _running = running;
        // The composer locks while a job runs, so the settings on screen
        // stay the settings that were sent.  Cancel and the results stay live.
        _leftScroll.Enabled = !running;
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
            var body = NativePayload.JobBody(settings, prompt,
                action: settings.Action, batch: false, output: settings.Output,
                imageBase64: snapshot == null ? null : Convert.ToBase64String(snapshot.Bytes),
                maskBase64: routeKind == "mask_edit" ? ExportMask() : null,
                sourceName: snapshot?.Name,
                inputSize: snapshot?.Size,
                sourceResultId: snapshot?.ResultId);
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
            AddRunTitle(label + "  ·  "
                + (prompt.Trim() != "" ? ShortPrompt(prompt)
                    : routeKind == "extend" ? "(background only)"
                    : routeKind == "logo" ? "(no extra instructions)" : "(no prompt needed)"));
            var outcome = await RunJobAsync(body, null,
                result => AddResult(result, before, routeKind));
            if (outcome.Status is "error" or "transient") Status(outcome.Message);
            else if (outcome.Status == "cancelled") Status(outcome.Message);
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
        AddRunTitle($"Batch  ·  {plans.Count} photos to run"
            + (skipped > 0 ? $"  ·  {skipped} skipped (already done or not failed)" : "")
            + "  ·  " + string.Join(", ", outputs) + "  ·  "
            + (prompt.Trim() != "" ? ShortPrompt(prompt)
                : routeKind == "extend" ? "(background only)"
                : routeKind == "logo" ? "(no extra instructions)" : "(no prompt needed)"));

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
    /// Whether Best quality means anything for the job on screen,
    /// and the honest subtext for it.  Hidden where it cannot change
    /// the model: Upscale (the upscale model pills are the quality
    /// choice there), Paint an area (FLUX Fill only), Remove
    /// background (BiRefNet / solid fill), Wallpaper below 16 GB
    /// (no Qwen wallpaper), and Edit/Create on 8 GB (Klein only).
    /// Wallpaper's fast side is FLUX Fill, not Klein, and the
    /// subtext says so.  A missing Qwen pack is named, never hidden.
    private bool BestQualityApplies(out string note)
    {
        string task = CurrentTask();
        string kind = NativeJson.Str(_route, "route") ?? EffectiveAction();
        if (task == "wallpaper" || (task == "auto" && kind == "extend"))
        {
            note = "On = Qwen best  ·  Off = FLUX Fill";
            if (_profile != "16gb") return false;
            if (_models.Count > 0 && !_models.OfType<JsonObject>().Any(m =>
                    (NativeJson.Str(m, "key") ?? "").StartsWith("qwen")
                    && NativeJson.Bool(m, "installed") != false))
                note += "  ·  Qwen pack missing";
            return true;
        }
        if (EditModelContext() != null)
        {
            note = "On = Qwen best  ·  Off = Klein fast";
            if (_profile == "8gb") return false;
            var qwen = NativeEditModel.Row(_editModels, NativeEditModel.Qwen);
            if (qwen != null && NativeJson.Bool(qwen, "installed") == false)
                note += "  ·  Qwen pack missing";
            return true;
        }
        note = "";
        return false;
    }

    /// Show/hide the toggle and set its subtext for this task.
    /// Called from every layout pass, so a task, route or profile
    /// change can never leave it showing where it does not apply.
    private void UpdateBestQualityUi()
    {
        bool applies = BestQualityApplies(out string note);
        if (_bestQuality.Visible != applies) _bestQuality.Visible = applies;
        if (_bestQualityNote.Visible != applies) _bestQualityNote.Visible = applies;
        if (applies && _bestQualityNote.Text != note) _bestQualityNote.Text = note;
    }

    private void ApplyBestQuality(bool quiet = false)
    {
        if (!_uiStateReady) return;
        if (!quiet) _modelGuidanceEngaged = true;
        string task = CurrentTask();
        string kind = NativeJson.Str(_route, "route") ?? EffectiveAction();
        if (task == "wallpaper" || (task == "auto" && kind == "extend"))
        {
            if (_profile == "16gb")
            {
                var models = _models.OfType<JsonObject>().ToList();
                var wanted = _bestQuality.On
                    ? models.FirstOrDefault(m => (NativeJson.Str(m,"key") ?? "").StartsWith("qwen"))
                    : models.FirstOrDefault(m => (NativeJson.Str(m,"key") ?? "").StartsWith("flux"));
                if (wanted != null) SelectKey(_model, NativeJson.Str(wanted,"key"));
                else if (!quiet) Status(_bestQuality.On
                    ? "Best quality needs the Qwen pack — open Models to add it. Nothing was substituted."
                    : "Fast needs a FLUX Fill pack — open Models to add it. Nothing was substituted.");
            }
        }
        else if (EditModelContext() is { } context && _profile != "8gb")
        {
            string key = _bestQuality.On ? NativeEditModel.Qwen : NativeEditModel.Klein;
            if (context == "logo") _logoModelPick = key;
            else if (context == "create") _createModelPick = key;
            else _editModelPick = key;
            SyncEditModelPicker();
        }
        UpdateBestQualityUi();
        LayoutComposer();
        LayoutAll();
        Changed();
        ScheduleUiState();
    }

    private void ShowSettings()
    {
        using var d = new Form();
        NativeUi.StyleDialog(d, "Settings", 520, 460);
        var anim = new PanToggle("Playful animations") { On = PanMotion.Enabled };
        var sound = new PanToggle("Completion sound") { On = PanMotion.Sound };
        var note = NativeUi.Text("Animations: the Wallpaper frame expands, the Edit pencil scribbles, Create sparkles twinkle, Upscale arrows expand, the gear spins, the clock winds back, the skillet wiggles, tiles lift. Sound: a ding when an image finishes (on by default). Output folder stays on the results side; models and storage are under Models.", 9.5f, muted: true);
        var close = NativeUi.Button("Done", primary: true);
        close.Click += (_, _) => d.Close();
        d.Controls.AddRange(new Control[] { anim, sound, note, close });
        void Layout()
        {
            // Measured at the real DPI: fixed 96-DPI boxes clipped
            // this note and both toggles at 150/200%.
            int m = Ui.Px(d, 24), w = Math.Max(Ui.Px(d, 220), d.ClientSize.Width - m * 2);
            int y = m;
            anim.SetBounds(m, y, Math.Min(w, Ui.Px(d, 420)), Ui.Px(d, 52));
            y += Ui.Px(d, 64);
            sound.SetBounds(m, y, Math.Min(w, Ui.Px(d, 420)), Ui.Px(d, 52));
            y += Ui.Px(d, 68);
            y += FitLabel(note, w, m, y) + Ui.Px(d, 16);
            var closeSize = Ui.ButtonSize(close, w);
            close.SetBounds(m, y, closeSize.Width, Math.Max(Ui.Px(d, 44), closeSize.Height));
        }
        d.Resize += (_, _) => Layout(); Layout();
        anim.OnChanged += (_, _) => { PanMotion.Enabled = anim.On; ScheduleUiState(); };
        sound.OnChanged += (_, _) => { PanMotion.Sound = sound.On; ScheduleUiState(); };
        d.ShowDialog(this);
    }

    private void ApplyResultFilter()
    {
        string q = _resultSearch.Text.Trim();
        foreach (var card in _results.Controls.OfType<NativeCard>())
        {
            bool favOk = !_favoritesOnly.On || card.Favorite;
            bool qOk = q == "" || (card.TitleText + " " + card.MetaText + " " + card.FileName)
                .Contains(q, StringComparison.OrdinalIgnoreCase);
            card.Visible = favOk && qOk;
        }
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

    private void ShowToast(NativeCard card)
    {
        string size = NativeJson.SizeText(card.Result?["final_file_resolution"]).Replace("x"," × ");
        _toast.Text = $"🍳 {card.TitleText.Split('·')[0].Trim()} finished{(size != "" ? " — " + size : "")}   View";
        _toast.Visible = true;
        _toastTimer.Stop(); _toastTimer.Start();
        PanTaskbar.Flash(this); PanTaskbar.Ding();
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

    private void ShowResultMenu(NativeCard card, Point at)
    {
        _selectedCard = card;
        var menu = new ContextMenuStrip { BackColor = Theme.Panel, ForeColor = Theme.Text };
        void Item(string text, Func<Task> work)
        {
            var i = new ToolStripMenuItem(text) { ForeColor = Theme.Text, BackColor = Theme.Panel };
            i.Click += async (_, _) => { try { await work(); } catch (Exception e) { Status(e.Message); } };
            menu.Items.Add(i);
        }
        string file = card.FileName;
        string? rid = NativeJson.Str(card.Result, "result_id") is { Length: > 0 } r ? r : NativeJson.Str(card.Result, "history_id");
        Item("⬆️ Upscale", () => UpscaleChoiceAsync(file, rid, card.ImageSize));
        Item("🖼️ Make another size", async () => { await UseAsInputAsync(file, rid); if (_input?.OutputFile==file) { await SelectTaskAsync("wallpaper"); Status("Pick a size, then press Generate."); } });
        Item("✏️ Edit this", async () => { await UseAsInputAsync(file, rid); if (_input?.OutputFile==file) await SelectTaskAsync("edit"); });
        Item(card.Favorite ? "⭐ Unfavorite" : "⭐ Favorite", () => { ToggleFavorite(card); return Task.CompletedTask; });
        Item("📁 Open folder", () => OpenOutputAsync(NativeJson.Str(card.Result,"output_dir")));
        Item("📋 Copy image", async () =>
        {
            var bytes = await _api.OutputAsync(file);
            var bmp = bytes == null ? null : NativeImages.Decode(bytes);
            if (bmp != null) Clipboard.SetImage(bmp);
            Status(bmp != null ? "Copied." : "Could not copy that image.");
        });
        foreach (var (text, work, danger) in card.Actions.Where(a => a.Text is "Before / after" or "Set as wallpaper" or "Save a copy…" or "Use as next input"))
            Item(text, work);
        menu.Items.Add(new ToolStripSeparator());
        var del = card.Actions.FirstOrDefault(a => a.Text == "Delete");
        if (del.Text != null) Item("🗑️ Delete", del.Work);
        menu.Show(card, at);
    }

    private void ShowDetail(NativeCard card)
    {
        _selectedCard = card;
        card.IsNew = false; card.Invalidate();
        _detailPanel.Visible = true; LayoutAll();
        _detailPanel.Controls.Clear();
        var close = NativeUi.Button("✕ Close");
        close.Click += (_, _) => { _detailPanel.Visible=false; LayoutAll(); };
        var title = NativeUi.Text(card.TitleText, 13f, bold:true);
        var meta = NativeUi.Text(card.MetaText, 9f, muted:true);
        var pic = new NativeImagePreview { BackColor = NativeUi.Field };
        _detailPanel.Controls.AddRange(new Control[] { close, title, meta, pic });
        int y = S(12), w = Math.Max(S(220), _detailPanel.Width - S(24));
        close.SetBounds(S(12),y,S(110),S(38)); y+=S(48);
        title.SetBounds(S(12),y,w,S(52)); y+=S(56);
        int picH = (int)Math.Clamp(w * (card.ImageSize is {W:>0,H:>0} s ? (double)s.H/s.W : 1.2), 180, 420);
        pic.SetBounds(S(12),y,w,picH); y+=picH+S(10);
        meta.SetBounds(S(12),y,w,S(90)); y+=S(96);
        string file = card.FileName;
        string? rid = NativeJson.Str(card.Result,"result_id") is {Length:>0} r ? r : NativeJson.Str(card.Result,"history_id");
        void AddBtn(string text, Func<Task> work, bool primary=false, bool danger=false)
        {
            var b = NativeUi.Button(text, primary:primary, danger:danger);
            b.SetBounds(S(12),y,w,S(42)); y+=S(50);
            b.Click += async (_,_) => { try { await work(); } catch(Exception e){ Status(e.Message); } };
            _detailPanel.Controls.Add(b);
        }
        AddBtn("⬆️ Upscale", () => UpscaleChoiceAsync(file, rid, card.ImageSize), primary:true);
        AddBtn("🖼️ Make another size", async () => { await UseAsInputAsync(file, rid); if (_input?.OutputFile==file){ await SelectTaskAsync("wallpaper"); Status("Pick a size, then press Generate."); } });
        foreach (var (text, work, danger) in card.Actions.Where(a => a.Text is not ("Upscale" or "Delete")))
            AddBtn(text, work, danger:danger);
        AddBtn(card.Favorite ? "⭐ Unfavorite" : "⭐ Favorite", () => { ToggleFavorite(card); ShowDetail(card); return Task.CompletedTask; });
        var del = card.Actions.FirstOrDefault(a=>a.Text=="Delete");
        if (del.Text != null) AddBtn("🗑️ Delete", async () => { await del.Work(); _detailPanel.Visible=false; LayoutAll(); }, danger:true);
        _detailPanel.AutoScroll = true;
        _detailPanel.Visible = true;
        LayoutAll();
        _ = Task.Run(async () =>
        {
            var bytes = await _api.ThumbAsync(file) ?? await _api.OutputAsync(file);
            var bmp = bytes == null ? null : NativeImages.Decode(bytes);
            if (bmp != null && !pic.IsDisposed) BeginInvoke(() => { if (!pic.IsDisposed) pic.SetImage(bmp); });
        });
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

        public DropPanel()
        {
            DoubleBuffered = true;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        public void Show(Bitmap? bitmap, string? title, string? small)
        {
            _preview?.Dispose();
            _preview = bitmap == null ? null : NativeImages.Scaled(bitmap, 520, 150);
            // The scaled preview is what is shown, so it is what is
            // judged: a transparent pixel the downscale swallowed
            // could not have shown a checkerboard anyway.
            _transparent = _preview != null && NativeImages.HasTransparency(_preview);
            _title = title; _small = small;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int Px(int v) => Ui.Px(this, v);
            using (var bg = new SolidBrush(_dragging ? Theme.AccentSoft : Theme.Panel))
                g.FillRoundedRectangle(bg, 0, 0, Width, Height, Px(18));
            using (var pen = new Pen(_dragging ? Theme.Accent
                       : _preview == null ? Color.FromArgb(92, 82, 128) : NativeUi.Line,
                       Math.Max(1f, DeviceDpi / 72f))
                   { DashStyle = _preview == null ? DashStyle.Dash : DashStyle.Solid })
                g.DrawRoundedRectangle(pen, 1, 1, Width - 3, Height - 3, Px(18));
            if (_preview != null)
            {
                using var font = Theme.Font(9f);
                int caption = TextRenderer.MeasureText(g, "Ag", font).Height + Px(16);
                int h = Math.Max(Px(40), Height - caption - Px(12));
                var scale = Math.Min((double)(Width - Px(20)) / _preview.Width, (double)h / _preview.Height);
                int w = (int)(_preview.Width * scale), ph = (int)(_preview.Height * scale);
                var rect = new Rectangle((Width - w) / 2, Px(7) + (h - ph) / 2, w, ph);
                var oldClip = g.Clip;
                using (var path = NativeProgressBar.Rounded(rect.X, rect.Y, rect.Width, rect.Height, Px(10)))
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
            var small = _small ?? "Photos, screenshots and logos. Your photo is never cropped.";
            using var big = Theme.Font(12.5f, bold: true);
            using var little = Theme.Font(9.5f);
            int tw = Width - Px(36), sw = Width - Px(52);
            int th = Math.Clamp(TextRenderer.MeasureText(g, title, big, new Size(tw, 8192),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height, 1, Height);
            int sh = Math.Clamp(TextRenderer.MeasureText(g, small, little, new Size(sw, 8192),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height, 1, Height);
            int icon = Height >= Px(118) ? Px(38) : Px(28);
            // The short batch drop area must still hold both lines:
            // the icon gives up room first (rendered 2026-12-14, the
            // small line sat on the dashed border).
            icon = Math.Min(icon, Math.Max(Px(16), Height - Px(10) - th - Px(7) - sh - Px(10)));
            int total = icon + Px(10) + th + Px(7) + sh;
            int y = Math.Max(Px(4), (Height - total) / 2);
            using (var soft = new SolidBrush(Theme.AccentSoft))
                g.FillEllipse(soft, (Width - icon) / 2, y, icon, icon);
            PanIcons.Draw(g, _title == null ? "drop" : "folder",
                new Rectangle((Width - icon) / 2 + Px(8), y + Px(8), icon - Px(16), icon - Px(16)),
                Theme.AccentText, Math.Max(1.4f, DeviceDpi / 64f));
            y += icon + Px(10);
            TextRenderer.DrawText(g, title, big, new Rectangle(Px(18), y, tw, th),
                Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, small, little, new Rectangle(Px(26), y + th + Px(7), sw, sh),
                Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }
}
