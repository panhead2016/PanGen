using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalGenerator;

// PanGen 1.5: the updater's window half.  The rules, the GitHub
// request and the verified download are in UpdateLogic.cs; this file
// is when to ask, the popup itself, and the handoff to Setup.
//
// Startup manners, in order of importance: the main window opens
// first and is usable, the check runs behind it once, and only a
// genuinely newer, unskipped release ever appears.  Offline, a slow
// GitHub, a rate limit, malformed JSON, the same version and an
// older one are all silence (one log line).  A check asked for by
// hand in About is the opposite: it always answers.

public sealed class UpdateCoordinator
{
    private readonly Form _owner;
    private readonly string _root;
    private readonly FileLog _log;
    private readonly Func<Task<string?>> _busyReason;
    private readonly Action _closeForUpdate;
    private readonly UpdateClient _client = new();
    private bool _startupChecked;
    private bool _prompting;

    public UpdateCoordinator(Form owner, string root, FileLog log,
        Func<Task<string?>> busyReason, Action closeForUpdate)
    {
        _owner = owner;
        _root = root;
        _log = log;
        _busyReason = busyReason;
        _closeForUpdate = closeForUpdate;
    }

    public UpdateSettings Settings => UpdateSettingsStore.Load(_root);

    public void SetCheckOnStartup(bool on)
    {
        var settings = Settings;
        settings.CheckOnStartup = on;
        UpdateSettingsStore.Save(_root, settings);
    }

    /// Once per launch, after the main window is shown and ready,
    /// never awaited by anything that opens PanGen.  Setup and the
    /// uninstaller never call this.
    public async Task CheckOnStartupAsync()
    {
        if (_startupChecked) return;
        _startupChecked = true;
        try
        {
            var settings = Settings;
            if (!settings.CheckOnStartup)
            {
                _log.Write("Update check on startup is off (About has the tick).");
                return;
            }
            var result = await _client.CheckAsync();
            if (result.Kind == UpdateCheckKind.Failed)
            {
                _log.Write("Update check: " + result.Error + " (silent on startup)");
                return;
            }
            if (result.Kind == UpdateCheckKind.BetaManual)
            {
                // A newer stable is news for the log and the manual
                // check, never a popup that could install it here.
                _log.Write("Update check: " + result.Error);
                return;
            }
            if (result.Release is not { } release)
            {
                _log.Write($"Update check: no newer full release than PanGen {Logic.Version} is available.");
                return;
            }
            PanVersion.TryParse(Logic.Version, out var current);
            if (!UpdateRules.ShouldPrompt(release.Version, current, settings.SkippedVersion))
            {
                _log.Write($"Update check: PanGen {release.VersionText} is out, "
                           + "and it is the version that was skipped.");
                return;
            }
            _log.Write($"Update check: PanGen {release.VersionText} is available.");
            Prompt(release);
        }
        catch (Exception e)
        {
            // The updater is a courtesy.  Nothing it can do wrong is
            // allowed to take the app with it.
            _log.Write("Update check hit a problem (silent on startup): " + e.Message);
        }
    }

    /// About's button: ignores Skip, ignores the startup tick, and
    /// the caller reports every outcome, up to date included.
    public Task<UpdateCheckResult> CheckManuallyAsync() => _client.CheckAsync();

    public void Prompt(UpdateRelease release)
    {
        PanVersion.TryParse(Logic.Version, out var running);
        if (UpdateRules.BetaStableRefusal(release.Version, running) is { } refusal)
        {
            _log.Write(refusal);
            return;
        }
        if (_prompting || _owner.IsDisposed || !_owner.Visible) return;
        _prompting = true;
        try
        {
            using var dialog = new UpdateDialog(this, release);
            dialog.ShowDialog(_owner);
            // Only once the modal popup is gone: closing the owner
            // from under its own dialog is how a handoff half-happens.
            if (dialog.SetupLaunched) _closeForUpdate();
        }
        finally { _prompting = false; }
    }

    internal Task<string?> BusyReasonAsync() => _busyReason();
    internal void Log(string line) => _log.Write(line);

    internal void Skip(UpdateRelease release)
    {
        var settings = Settings;
        settings.SkippedVersion = release.VersionText;
        bool saved = UpdateSettingsStore.Save(_root, settings);
        _log.Write($"PanGen {release.VersionText} skipped"
                   + (saved ? "." : " (the skip could not be saved)."));
    }

    internal Task<string> DownloadAsync(UpdateRelease release,
        Action<long, long> progress, CancellationToken ct)
    {
        // A fresh temp folder per attempt: Setup is a separate exe
        // outside the install, so nothing in the install is locked
        // by the program that is about to replace it, and a stale
        // half-download from some earlier night can never be run.
        string folder = Path.Combine(Path.GetTempPath(),
            "PanGen-update-" + Guid.NewGuid().ToString("N"));
        return _client.DownloadSetupAsync(release, folder, progress, ct);
    }

    /// Hand over to the verified Setup.  It is told the exact install
    /// folder and this process, and it waits: PanGen closes next,
    /// which stops its own backend and ComfyUI and releases the
    /// single-instance mutex, and only then does Setup touch a file.
    internal void LaunchSetup(string setup)
    {
        var psi = new ProcessStartInfo(setup)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(setup) ?? Path.GetTempPath(),
        };
        psi.ArgumentList.Add("--update");
        psi.ArgumentList.Add(_root);
        psi.ArgumentList.Add("--wait-pid");
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        Process.Start(psi);
        _log.Write($"Verified Setup launched for this folder ({setup}); closing PanGen.");
    }

    internal static bool OpenPage(string url)
    {
        // The one address PanGen ever opens, and only on a button
        // press: this repo's release page, validated in UpdateRules
        // before it got here.  The app itself stays a native window.
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }
}

/// "PanGen 1.6 is available" -- a PanGen window, not a system
/// message box: the versions, the release title, a readable cut of
/// the notes, and three honest choices.  The same window carries the
/// download (real bytes, Cancel) and any plain refusal, so an update
/// is one conversation instead of a stack of dialogs.
public sealed class UpdateDialog : Form
{
    private enum State { Prompt, Downloading, Message }

    private readonly UpdateCoordinator _updates;
    private readonly UpdateRelease _release;
    private State _state = State.Prompt;
    private CancellationTokenSource? _cts;
    private bool _pageOffered = true;

    private readonly PanMark _mark = new();
    private readonly Label _title;
    private readonly Label _subtitle;
    private readonly Label _notesHead = NativeUi.Text("What's new", 10f, bold: true);
    private readonly TextBox _notes;
    private readonly Label _message = NativeUi.Text("", 10.5f);
    private readonly Label _keep;
    private readonly Label _status = NativeUi.Text("", 9.5f, muted: true);
    private readonly NativeProgressBar _bar = new();
    private readonly RowPanel _buttons = new() { AlignRight = true };
    private readonly Button _page = NativeUi.Button("Full release notes");
    private readonly Button _skip = NativeUi.Button("Skip this version");
    private readonly Button _later = NativeUi.Button("Later");
    private readonly Button _update = NativeUi.Button("Update now", primary: true);
    private readonly Button _cancel = NativeUi.Button("Cancel");
    private readonly Button _close = NativeUi.Button("Close", primary: true);
    private int S(int logical) => Ui.Px(this, logical);

    /// True when the verified Setup is running and waiting for this
    /// PanGen to close.
    public bool SetupLaunched { get; private set; }

    public UpdateDialog(UpdateCoordinator updates, UpdateRelease release)
    {
        _updates = updates;
        _release = release;
        NativeUi.StyleDialog(this, "PanGen update", 640, 600);
        _title = NativeUi.Text($"PanGen {release.VersionText} is available", 17f, bold: true);
        _subtitle = NativeUi.Text(
            $"You're on PanGen {Logic.Version}  ·  {release.Title}", 9.5f, muted: true);
        string excerpt = UpdateText.Excerpt(release.NotesMarkdown);
        _notes = NativeUi.Box(multiline: true);
        _notes.ReadOnly = true;
        _notes.Text = excerpt == ""
            ? "This release has no notes on GitHub. Full release notes opens its page."
            : excerpt;
        _notes.SelectionStart = 0;
        _keep = NativeUi.Text(
            "Update now downloads Setup from GitHub, checks its exact size and SHA-256, "
            + "then closes PanGen, updates this same folder and reopens it. ComfyUI, models "
            + "and partial downloads, output, your chosen output folder, History, saved "
            + "prompts and the batch queue are all kept.", 9.5f, muted: true);
        _bar.Visible = false;
        _message.Visible = false;

        _page.Click += (_, _) =>
        {
            if (!UpdateCoordinator.OpenPage(_release.PageUrl))
            {
                _status.Text = "The release page could not be opened: " + _release.PageUrl;
                LayoutDialog();
            }
        };
        _skip.Click += (_, _) => { _updates.Skip(_release); Close(); };
        _later.Click += (_, _) => Close();
        _close.Click += (_, _) => Close();
        _cancel.Click += (_, _) => _cts?.Cancel();
        _update.Click += async (_, _) => await UpdateNowAsync();
        _buttons.Controls.AddRange(new Control[]
            { _page, _skip, _later, _cancel, _close, _update });
        Controls.AddRange(new Control[]
        {
            _mark, _title, _subtitle, _notesHead, _notes, _message,
            _keep, _status, _bar, _buttons,
        });
        Resize += (_, _) => LayoutDialog();
        DpiChanged += (_, _) => BeginInvoke(LayoutDialog);
        FormClosing += (_, _) => _cts?.Cancel();
        ShowState(State.Prompt);
    }

    private void ShowState(State state, string? message = null,
        bool offerPage = true, bool failed = false)
    {
        _state = state;
        _pageOffered = offerPage;
        if (message != null)
        {
            _message.Text = message;
            _message.ForeColor = failed ? NativeUi.Bad : Theme.Text;
        }
        _notesHead.Visible = _notes.Visible = state != State.Message;
        _message.Visible = state == State.Message;
        _keep.Visible = state == State.Prompt;
        _bar.Visible = state == State.Downloading;
        _page.Visible = state != State.Downloading && _pageOffered;
        _page.Text = state == State.Message ? "Open release page" : "Full release notes";
        _skip.Visible = _later.Visible = _update.Visible = state == State.Prompt;
        _cancel.Visible = state == State.Downloading;
        _close.Visible = state == State.Message;
        AcceptButton = state switch
        {
            State.Prompt => _update,
            State.Message => _close,
            _ => null,
        };
        LayoutDialog();
        if (state == State.Prompt) _update.Focus();
        else if (state == State.Message) _close.Focus();
    }

    private void LayoutDialog()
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
        _subtitle.Width = headWidth; ((ResponsiveLabel)_subtitle).FitHeight();
        _subtitle.SetBounds(x, _title.Bottom + S(3), headWidth, _subtitle.Height);
        int y = Math.Max(_mark.Bottom, _subtitle.Bottom) + S(18);

        // The fixed rows under the notes are measured first, so the
        // notes box takes exactly what is left at any DPI or size.
        int fixedHeight = 0;
        void Measure(Label label, int gap)
        {
            if (!label.Visible || label.Text == "") return;
            label.Width = width; ((ResponsiveLabel)label).FitHeight();
            fixedHeight += label.Height + gap;
        }
        if (_state != State.Message)
        {
            _notesHead.Width = width; ((ResponsiveLabel)_notesHead).FitHeight();
            fixedHeight += _notesHead.Height + S(6);
        }
        Measure(_keep, S(12));
        Measure(_status, 0);
        if (_bar.Visible) fixedHeight += S(20);
        fixedHeight += S(12);   // the gap under the notes box itself
        int bottom = _buttons.Top - S(14);

        if (_state == State.Message)
        {
            _message.Width = width; ((ResponsiveLabel)_message).FitHeight();
            _message.SetBounds(margin, y, width, _message.Height);
            y += _message.Height + S(12);
        }
        else
        {
            _notesHead.SetBounds(margin, y, width, _notesHead.Height);
            y += _notesHead.Height + S(6);
            int notesHeight = Math.Max(S(90), bottom - y - (fixedHeight - _notesHead.Height - S(6)));
            _notes.SetBounds(margin, y, width, notesHeight);
            y += notesHeight + S(12);
        }
        if (_keep.Visible)
        {
            _keep.SetBounds(margin, y, width, _keep.Height);
            y += _keep.Height + S(12);
        }
        if (_bar.Visible)
        {
            _bar.SetBounds(margin, y, width, S(12));
            y += S(20);
        }
        if (_status.Text != "")
            _status.SetBounds(margin, y, width, _status.Height);
        Ui.Repaint(this);
    }

    private async Task UpdateNowAsync()
    {
        if (_state != State.Prompt) return;
        // Work first, always: an update never stops a generation, a
        // batch or a model download, and never queues itself behind
        // one either.  About can ask again the moment it is done.
        string? busy;
        try { busy = await _updates.BusyReasonAsync(); }
        catch { busy = "PanGen could not tell whether work is running."; }
        if (IsDisposed) return;
        if (busy != null)
        {
            _status.Text = "";
            ShowState(State.Message,
                "PanGen is busy, so the update was not started.\r\n\r\n" + busy
                + "\r\n\r\nFinish or cancel it first, then Help & limits → About → "
                + "Check for updates. Nothing was downloaded or changed.",
                offerPage: false);
            return;
        }

        _cts = new CancellationTokenSource();
        _status.Text = $"Downloading PanGen-Setup-{_release.VersionText}.exe from GitHub…";
        _bar.Set(0, indeterminate: false);
        ShowState(State.Downloading);
        try
        {
            string setup = await _updates.DownloadAsync(_release, (done, total) =>
            {
                if (IsDisposed) return;
                BeginInvoke(() =>
                {
                    if (IsDisposed || _state != State.Downloading) return;
                    double percent = total <= 0 ? 0 : 100.0 * done / total;
                    _bar.Set(percent, indeterminate: false);
                    string text = $"Downloading PanGen-Setup-{_release.VersionText}.exe  ·  "
                        + $"{Logic.FormatSize(done)} of {Logic.FormatSize(total)}  ·  {percent:0}%";
                    if (_status.Text != text) _status.Text = text;
                });
            }, _cts.Token);
            if (IsDisposed) return;
            _bar.Set(100, indeterminate: false, done: true);
            _status.Text = "Size and SHA-256 verified. Closing PanGen so Setup can update this folder…";
            LayoutDialog();
            _updates.LaunchSetup(setup);
            SetupLaunched = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            if (IsDisposed) return;
            _updates.Log("Update download cancelled; nothing was changed.");
            _status.Text = "Download cancelled. Nothing was changed.";
            ShowState(State.Prompt);
        }
        catch (Exception e)
        {
            if (IsDisposed) return;
            _updates.Log("Update failed: " + e.Message);
            _status.Text = "";
            _bar.Freeze(failed: true);   // terminal is terminal (1.4)
            ShowState(State.Message,
                (e is UpdateException ? e.Message
                    : "The update could not be downloaded (" + e.Message
                      + "). Nothing was changed.")
                + "\r\n\r\nPanGen " + Logic.Version + " keeps running exactly as it was.",
                offerPage: true, failed: true);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }
}
