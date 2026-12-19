using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalGenerator;

// History, saved prompts and the model manager, as native dialogs over
// the same JSON endpoints the old page used (/history, /presets, /models).

internal static class NativeList
{
    public static ListBox Box() => new PanListBox();

    private sealed class PanListBox : ListBox
    {
        public PanListBox()
        {
            Dock = DockStyle.Fill; BackColor = NativeUi.Field; ForeColor = Theme.Text;
            Font = Theme.Font(10f); BorderStyle = BorderStyle.FixedSingle;
            IntegralHeight = false; HorizontalScrollbar = true;
            DrawMode = DrawMode.OwnerDrawFixed;
            Theme.DarkScrollbars(this);
        }
        private void SizeItems()
        {
            int h = Ui.LineHeight(this) + Ui.Px(this, 10);
            if (ItemHeight != h) ItemHeight = h;
        }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SizeItems(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); SizeItems(); }
        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            bool picked = (e.State & DrawItemState.Selected) != 0;
            using (var fill = new SolidBrush(picked ? Theme.AccentSoft : NativeUi.Field))
                e.Graphics.FillRectangle(fill, e.Bounds);
            if (e.Index < 0 || e.Index >= Items.Count) return;
            if (picked)
                using (var strip = new SolidBrush(Theme.Accent))
                    e.Graphics.FillRectangle(strip, e.Bounds.X, e.Bounds.Y, Math.Max(2, Ui.Px(this, 3)), e.Bounds.Height);
            int inset = Ui.Px(this, 10);
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]) ?? "", Font,
                new Rectangle(e.Bounds.X + inset, e.Bounds.Y, Math.Max(1, e.Bounds.Width - inset), e.Bounds.Height),
                picked ? Theme.Text : Theme.Muted,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter);
        }
    }

    public static Label Detail() => new ResponsiveLabel
    {
        Dock = DockStyle.Top, AutoSize = false, Font = Theme.Font(9.5f),
        ForeColor = Theme.Muted, BackColor = Color.Transparent,
        TextAlign = ContentAlignment.TopLeft,
    };
}

public sealed class NativeHistoryDialog : Form
{
    private readonly NativeApi _api;
    // Null closes the dialog (the rerun is accepted and applied by
    // the main window the moment this one is gone); a message keeps
    // History open with that message on screen.
    private readonly Func<Form, JsonObject, string?> _tweak;
    private readonly Func<string, string?, Task> _useAsInput;
    private readonly Func<string, Task> _setWallpaper;
    private readonly Func<Form, string, string?, bool, Task<bool>> _deleteResult;
    private readonly ListBox _list = NativeList.Box();
    private readonly NativeImagePreview _thumb = new()
    {
        Dock = DockStyle.Top,
        BackColor = NativeUi.Field,
    };
    private readonly Label _detail = NativeList.Detail();
    private readonly Label _status;
    private List<JsonObject> _entries = new();
    private List<JsonObject> _visible = new();
    private readonly TextBox _search = NativeUi.Box();
    private readonly ComboBox _routeFilter = NativeUi.Combo();
    private readonly Func<string?>? _mutationBlock;
    private readonly Func<JsonObject, Task>? _showInFolder;
    private readonly Action<string?>? _recordRemoved;   // null id = list cleared
    private int _shown = 100;
    private int _seq;

    public NativeHistoryDialog(NativeApi api, Func<Form, JsonObject, string?> tweak,
        Func<string, string?, Task> useAsInput, Func<string, Task> setWallpaper,
        Func<Form, string, string?, bool, Task<bool>> deleteResult,
        Func<string?>? mutationBlock = null, Func<JsonObject, Task>? showInFolder = null,
        Action<string?>? recordRemoved = null)
    {
        _api = api; _tweak = tweak; _useAsInput = useAsInput; _setWallpaper = setWallpaper;
        _deleteResult = deleteResult; _mutationBlock = mutationBlock; _showInFolder = showInFolder;
        _recordRemoved = recordRemoved;
        NativeUi.StyleDialog(this, "History", 1020, 700);
        Ui.LogicalHeight(_thumb, 240);

        var note = NativeUi.Text(
            "Every finished result, recorded by the app itself in app-data\\history.json (latest 5,000), so it survives closing the window. Delete removes the history entry and the actual output PNG; Remove record only and Clear history list keep the PNGs. Since 1.6.1 a wallpaper original is copied into local app-data (never leaving this PC) so its upscale can use the real photo, and Rerun can load it back; other tools copy no original, so Rerun / tweak fills the prompt and settings back in and opens the photo picker if the job needs a photo. Clearing History is not a disk clear-out: PNGs, sidecars and wallpaper upscale data stay (Models has that total and clear-out). Use as input loads the result itself.",
            9.5f, muted: true);
        note.Dock = DockStyle.Top; Ui.LogicalPadding(note, new Padding(16, 10, 16, 0));
        note.TextAlign = ContentAlignment.TopLeft;

        _search.PlaceholderText = "Search prompt, source, model, size or seed…";
        _search.Width = 380;
        _routeFilter.Width = 190;
        _routeFilter.Items.AddRange(new object[]
        {
            "All results", "Wallpaper", "Edited", "Cut out a logo", "Created",
            "Painted edit", "Transparent PNG", "Upscaled",
        });
        _routeFilter.SelectedIndex = 0;
        _search.TextChanged += (_, _) => { _shown = 100; Render(resetSelection: true); };
        _routeFilter.SelectedIndexChanged += (_, _) => { _shown = 100; Render(resetSelection: true); };
        var filterRow = NativeUi.Row(DockStyle.Top, new Padding(16, 6, 16, 2));
        filterRow.Controls.AddRange(new Control[] { _search, _routeFilter });

        var split = new SplitContainer { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        Ui.LogicalPadding(split, new Padding(16, 8, 16, 8));
        Ui.LogicalSplit(split, 520, 180, 220);
        split.Panel1.Controls.Add(_list);
        var right = new PanScrollPanel { Dock = DockStyle.Fill };
        Ui.LogicalPadding(right, new Padding(12, 0, 0, 0));
        right.Controls.Add(_detail);
        right.Controls.Add(_thumb);
        split.Panel2.Controls.Add(right);
        _list.SelectedIndexChanged += async (_, _) => await ShowSelectedAsync();

        _status = NativeUi.Text("", 9.5f, muted: true);
        var bottom = NativeUi.Row(DockStyle.Bottom, new Padding(16, 8, 16, 12));
        // No button here is ever silent: with nothing picked (an
        // empty list above all) every one of them says so, because a
        // click that does nothing is what "Rerun just doesnt work"
        // was (panhead2016, 2026-12-15).
        JsonObject? Picked(string what)
        {
            if (Selected() is { } entry) return entry;
            Say(_entries.Count == 0
                ? "There is no history yet, so there is nothing to " + what + "."
                : "Pick a result in the list first, then " + what + ".", error: true);
            return null;
        }
        string? PickedFile(string what)
        {
            if (Picked(what) is not { } entry) return null;
            if (NativeJson.Str(entry, "file") is { Length: > 0 } file) return file;
            Say("That history entry does not name an output file, so it cannot be used that way.",
                error: true);
            return null;
        }
        var tweakButton = NativeUi.Button("Rerun / tweak", primary: true);
        tweakButton.Click += (_, _) =>
        {
            if (Picked("rerun") is not { } entry) return;
            // A running job, a batch he decides to keep, or an entry
            // that cannot be read back: the reason lands here and
            // History stays open, with nothing half-applied behind it.
            if (_tweak(this, entry) is { } problem) Say(problem, error: true);
            else Close();
        };
        var input = NativeUi.Button("Use as input");
        input.Click += async (_, _) =>
        {
            if (_mutationBlock?.Invoke() is { } blocked) { Say(blocked, error: true); return; }
            if (Picked("use as input") is { } e && NativeJson.Str(e, "file") is { Length: > 0 } f)
            { await _useAsInput(f, NativeJson.Str(e, "result_id") ?? NativeJson.Str(e, "id")); Close(); }
        };
        var showFile = NativeUi.Button("Show in folder");
        showFile.Visible = _showInFolder != null;
        showFile.Click += async (_, _) =>
        {
            if (Picked("show in the folder") is { } e && _showInFolder != null)
                await _showInFolder(e);
        };
        var wallpaper = NativeUi.Button("Wallpaper");
        wallpaper.Click += async (_, _) =>
        {
            if (PickedFile("set as wallpaper") is { } f) await _setWallpaper(f);
        };
        var delete = NativeUi.Button("Delete", danger: true);
        delete.Click += async (_, _) =>
        {
            if (_mutationBlock?.Invoke() is { } blocked) { Say(blocked, error: true); return; }
            if (Picked("delete") is not { } e) return;
            if (NativeJson.Str(e, "file") is not { Length: > 0 } file)
            {
                Say("That history entry does not name an output file, so there is nothing to delete.",
                    error: true);
                return;
            }
            // The main window's one delete path: confirmation, the
            // backend call, and the card/batch/input on the other
            // side of this dialog.  Only a real delete reloads the
            // list, keeping the selection where it was.
            if (await _deleteResult(this, file, NativeJson.Str(e, "id"),
                    NativeHistoryFilter.IsJustLogo(e)
                        && NativeJson.Str(e, "intermediate_file") is { Length: > 0 }))
                await LoadAsync();
        };
        var remove = NativeUi.Button("Remove record only");
        remove.Click += async (_, _) =>
        {
            if (Picked("remove") is not { } e) return;
            if (NativeJson.Str(e, "id") is not { } id)
            {
                Say("That history entry has no record id, so the record cannot be removed on its own.",
                    error: true);
                return;
            }
            await Guard(async () =>
            {
                await _api.DeleteAsync("/history/" + Uri.EscapeDataString(id));
                _recordRemoved?.Invoke(id);
                await LoadAsync();
            });
        };
        var more = NativeUi.Button("Show more");
        more.Click += (_, _) => { _shown += 100; Render(); };
        var refresh = NativeUi.Button("Refresh");
        refresh.Click += async (_, _) => await LoadAsync();
        var clear = NativeUi.Button("Clear history list", danger: true);
        clear.Click += async (_, _) =>
        {
            if (MessageBox.Show(this, "Clear the history list? Output PNGs are NOT deleted.",
                    Logic.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await Guard(async () =>
            {
                await _api.DeleteAsync("/history");
                _recordRemoved?.Invoke(null);
                await LoadAsync();
            });
        };
        bottom.Controls.AddRange(new Control[]
            { tweakButton, input, showFile, wallpaper, delete, remove, more, refresh, clear, _status });

        Controls.Add(split);
        Controls.Add(bottom);
        Controls.Add(filterRow);
        Controls.Add(note);
        Shown += async (_, _) => await LoadAsync();
    }

    private JsonObject? Selected() =>
        _list.SelectedIndex >= 0 && _list.SelectedIndex < _visible.Count
            ? _visible[_list.SelectedIndex] : null;

    /// The dialog's one voice: a problem in the error colour, a
    /// plain count muted.  The bottom row re-wraps itself around it.
    private void Say(string text, bool error = false)
    {
        _status.ForeColor = error ? NativeUi.Bad : Theme.Muted;
        _status.Text = text;
    }

    private async Task Guard(Func<Task> work)
    {
        try { await work(); }
        catch (Exception e) { Say(e.Message, error: true); }
    }

    private async Task LoadAsync() => await Guard(async () =>
    {
        var data = await _api.GetAsync("/history");
        _entries = (NativeJson.Arr(data, "history") ?? new JsonArray())
            .OfType<JsonObject>().ToList();
        Render();
        if (_entries.Count == 0)
            Say("No finished results recorded yet. Results from before this feature existed are still in the output folder, just not listed here.");
    });

    private string? RouteKey() => _routeFilter.SelectedIndex switch
    {
        1 => "extend", 2 => "edit", 3 => "logo", 4 => "create",
        5 => "mask_edit", 6 => "background", 7 => "upscale", _ => null,
    };

    private void Render(bool resetSelection = false)
    {
        var previous = Selected();
        var filtered = NativeHistoryFilter.Apply(_entries, _search.Text, RouteKey());
        _visible = filtered.Take(_shown).ToList();
        var keep = _list.SelectedIndex;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var entry in _visible)
        {
            var prompt = NativeHistoryFilter.PromptText(entry);
            if (prompt.Length > 56) prompt = prompt[..56] + "…";
            string seed = NativeJson.Long(entry, "seed") is { } n ? $" · seed {n}" : "";
            string size = NativeJson.Str(entry, "output") is { Length: > 0 } o
                && o is not ("upscale" or "background" or "logo") ? $" · {o}" : "";
            _list.Items.Add($"{NativeHistoryFilter.EntryLabel(entry)}{size}{seed}  ·  {prompt}");
        }
        _list.EndUpdate();
        if (_entries.Count > 0)
            Say(filtered.Count == _entries.Count
                ? $"{_visible.Count} of {_entries.Count}"
                : $"{_visible.Count} shown · {filtered.Count} match · {_entries.Count} total");
        if (_list.Items.Count > 0)
        {
            // Same entry if it survived, first match after a new
            // search, same position after a delete/reload.  Never an
            // arbitrary row just because the old index still exists.
            int same = previous == null ? -1 : _visible.IndexOf(previous);
            _list.SelectedIndex = same >= 0 ? same
                : resetSelection ? 0
                : Math.Clamp(keep, 0, _list.Items.Count - 1);
        }
        else
        {
            _seq++;
            _detail.Text = _entries.Count == 0 ? "" : "Nothing matches that search.";
            _thumb.SetImage(null);
        }
    }

    private async Task ShowSelectedAsync()
    {
        var seq = ++_seq;
        if (Selected() is not { } entry) { _detail.Text = ""; _thumb.SetImage(null); return; }
        var when = NativeJson.Str(entry, "timestamp");
        if (DateTime.TryParse(when, out var parsed)) when = parsed.ToString("g");
        _detail.Text = string.Join("\r\n", new[]
        {
            NativeHistoryFilter.PromptText(entry),
            "",
            string.Join(" · ", new[]
            {
                NativeHistoryFilter.EntryLabel(entry),
                NativeHistoryFilter.IsJustLogo(entry)
                    ? (NativeJson.Bool(entry, "trim_logo")
                        ?? NativeJson.Bool(NativeJson.Obj(entry, "settings"), "trim_logo")) == false
                        ? "transparent PNG, margins kept"
                        : "transparent PNG, empty margins trimmed"
                    : NativeJson.Str(entry, "output"),
                NativeJson.Str(entry, "model"),
                NativeJson.Long(entry, "seed") is { } seed ? "seed " + seed : null,
                when,
                NativeJson.Str(entry, "source_name") is { } s ? "from " + s : null,
            }.Where(x => !string.IsNullOrWhiteSpace(x))),
            $"Native {NativeJson.SizeText(entry["native_generation_resolution"])} · Final {NativeJson.SizeText(entry["final_file_resolution"])}",
            NativeJson.Str(entry, "file") ?? "",
            NativeHistoryFilter.IsJustLogo(entry)
                && NativeJson.Str(entry, "intermediate_file") is { Length: > 0 } intermediate
                ? NativeEditModel.IntermediateLabel(entry) + ": " + intermediate : "",
            NativeUpscale.HistoryStateLabel(entry),
            NativeJson.Bool(entry, "exists") == true ? "" : "File no longer in its recorded output folder",
        });
        _thumb.SetImage(null);
        if (NativeJson.Bool(entry, "exists") == true && NativeJson.Str(entry, "file") is { } file)
        {
            var bytes = await _api.ThumbAsync(file);
            if (bytes == null) return;
            // Decoded and judged for real transparency off the UI
            // thread, whatever kind of job made the file.
            var shown = await Task.Run(() =>
            {
                var bitmap = NativeImages.Decode(bytes);
                return (Bitmap: bitmap,
                    Transparent: bitmap != null && NativeImages.HasTransparency(bitmap));
            });
            if (seq == _seq && !IsDisposed) _thumb.SetImage(shown.Bitmap, shown.Transparent);
            else shown.Bitmap?.Dispose();
        }
    }
}

public sealed class NativePresetsDialog : Form
{
    private readonly NativeApi _api;
    private readonly Func<(string Prompt, NativeSettings Settings)> _current;
    private readonly Action<JsonObject?, string> _apply;
    private readonly ListBox _list = NativeList.Box();
    private readonly Label _detail = NativeList.Detail();
    private readonly Label _status;
    private readonly TextBox _name;
    private List<JsonObject> _presets = new();
    private readonly Func<string?>? _mutationBlock;

    public NativePresetsDialog(NativeApi api,
        Func<(string, NativeSettings)> current, Action<JsonObject?, string> apply,
        Func<string?>? mutationBlock = null)
    {
        _api = api; _current = current; _apply = apply; _mutationBlock = mutationBlock;
        NativeUi.StyleDialog(this, "Saved prompts", 880, 600);

        var note = NativeUi.Text(
            "A name, the prompt, and the current settings (action, size, model, seed, the lot), kept in app-data\\presets.json. Saving the same name again replaces it. Applying a saved prompt changes only the prompt words — the model, size and every other setting stay as they are (History Rerun is what restores settings).",
            9.5f, muted: true);
        note.Dock = DockStyle.Top; Ui.LogicalPadding(note, new Padding(16, 10, 16, 0));
        note.TextAlign = ContentAlignment.TopLeft;

        // Name field plus Save, hand-laid-out like everything else:
        // the field takes what the measured button leaves, and the
        // button drops below it rather than crushing it when narrow.
        var saveRow = new BufferedPanel { Dock = DockStyle.Top };
        _name = NativeUi.Box();
        _name.PlaceholderText = "Name, e.g. Dock ultrawide background";
        _name.MaxLength = 80;
        var save = NativeUi.Button("Save current prompt + settings", primary: true);
        save.Click += async (_, _) => await Guard(async () =>
        {
            var (prompt, settings) = _current();
            var r = await _api.PostAsync("/presets", new JsonObject
            {
                ["name"] = _name.Text, ["prompt"] = prompt, ["settings"] = settings.ToJson(),
            });
            _status!.Text = $"Saved \"{NativeJson.Str(NativeJson.Obj(r, "preset"), "name")}\".";
            _name.Text = "";
            await LoadAsync();
        });
        saveRow.Controls.AddRange(new Control[] { _name, save });
        bool layingOutSave = false;
        void LayoutSaveRow()
        {
            if (layingOutSave || saveRow.Width <= 0) return;
            layingOutSave = true;
            try
            {
                int pad = Ui.Px(saveRow, 16), gap = Ui.Px(saveRow, 10), top = Ui.Px(saveRow, 6);
                int inner = Math.Max(1, saveRow.Width - 2 * pad);
                var button = Ui.ButtonSize(save, inner);
                int field = Ui.FieldHeight(_name);
                if (button.Width + gap + Ui.Px(saveRow, 160) <= inner)
                {
                    int row = Math.Max(field, button.Height);
                    _name.SetBounds(pad, top + (row - field) / 2, inner - button.Width - gap, field);
                    save.SetBounds(pad + inner - button.Width, top + (row - button.Height) / 2,
                        button.Width, button.Height);
                    saveRow.Height = top + row + Ui.Px(saveRow, 6);
                }
                else
                {
                    _name.SetBounds(pad, top, inner, field);
                    save.SetBounds(pad, top + field + gap, button.Width, button.Height);
                    saveRow.Height = top + field + gap + button.Height + Ui.Px(saveRow, 6);
                }
            }
            finally { layingOutSave = false; }
            Ui.Repaint(saveRow);
        }
        saveRow.Resize += (_, _) => LayoutSaveRow();

        var split = new SplitContainer { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        Ui.LogicalPadding(split, new Padding(16, 8, 16, 8));
        Ui.LogicalSplit(split, 380, 180, 220);
        split.Panel1.Controls.Add(_list);
        var right = new PanScrollPanel { Dock = DockStyle.Fill };
        Ui.LogicalPadding(right, new Padding(12, 0, 0, 0));
        right.Controls.Add(_detail);
        split.Panel2.Controls.Add(right);
        _list.SelectedIndexChanged += (_, _) => ShowSelected();
        _list.DoubleClick += (_, _) => ApplySelected();

        _status = NativeUi.Text("", 9.5f, muted: true);
        var bottom = NativeUi.Row(DockStyle.Bottom, new Padding(16, 8, 16, 12));
        var applyButton = NativeUi.Button("Apply", primary: true);
        applyButton.Click += (_, _) => ApplySelected();
        var delete = NativeUi.Button("Delete", danger: true);
        delete.Click += async (_, _) =>
        {
            if (Selected() is not { } preset || NativeJson.Str(preset, "id") is not { } id) return;
            if (MessageBox.Show(this,
                    $"Delete the saved prompt \"{NativeJson.Str(preset, "name")}\"? Output PNGs are not touched.",
                    Logic.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            await Guard(async () =>
            {
                await _api.DeleteAsync("/presets/" + Uri.EscapeDataString(id));
                await LoadAsync();
            });
        };
        bottom.Controls.AddRange(new Control[] { applyButton, delete, _status });

        Controls.Add(split);
        Controls.Add(bottom);
        Controls.Add(saveRow);
        Controls.Add(note);
        Shown += async (_, _) => await LoadAsync();
    }

    private JsonObject? Selected() =>
        _list.SelectedIndex >= 0 && _list.SelectedIndex < _presets.Count
            ? _presets[_list.SelectedIndex] : null;

    private void ApplySelected()
    {
        if (_mutationBlock?.Invoke() is { } blocked) { _status.Text = blocked; return; }
        if (Selected() is not { } preset) { _status.Text = "Pick a saved prompt first."; return; }
        _apply(NativeJson.Obj(preset, "settings"), NativeJson.Str(preset, "prompt") ?? "");
        Close();
    }

    private async Task Guard(Func<Task> work)
    {
        try { await work(); }
        catch (Exception e) { _status.Text = e.Message; }
    }

    private async Task LoadAsync() => await Guard(async () =>
    {
        var data = await _api.GetAsync("/presets");
        _presets = (NativeJson.Arr(data, "presets") ?? new JsonArray())
            .OfType<JsonObject>().ToList();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var preset in _presets) _list.Items.Add(NativeJson.Str(preset, "name") ?? "");
        _list.EndUpdate();
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
        else _detail.Text = "Nothing saved yet.";
    });

    private void ShowSelected()
    {
        if (Selected() is not { } preset) { _detail.Text = ""; return; }
        var s = NativeJson.Obj(preset, "settings");
        _detail.Text = string.Join("\r\n\r\n", new[]
        {
            NativeJson.Str(preset, "name") ?? "",
            NativeJson.Str(preset, "prompt") is { } p && !string.IsNullOrWhiteSpace(p) ? p
                : NativeJson.Str(s, "action") == "logo" ? "(no extra instructions)" : "(no prompt)",
            NativeJson.Str(s, "action") == "logo"
                ? string.Join(" · ", new[]
                  {
                      "Cut out a logo",
                      NativeJson.Bool(s, "trim_logo") == false
                          ? "margins kept" : "empty margins trimmed",
                      NativeJson.Str(s, "resolution"),
                  }.Where(x => !string.IsNullOrWhiteSpace(x)))
                : string.Join(" · ", new[]
                  {
                      NativeJson.Str(s, "action"), NativeJson.Str(s, "output"),
                      NativeJson.Str(s, "model"), NativeJson.Str(s, "resolution"),
                  }.Where(x => !string.IsNullOrWhiteSpace(x))),
        });
    }
}

/// Model manager: generic over whatever packs the server catalog holds.
/// Downloads are the installer's exact URLs, resumable, one pack at a
/// time; removal needs the typed REMOVE and never touches outputs.
public sealed class NativeModelsDialog : Form
{
    private readonly NativeApi _api;
    private readonly Func<Task> _modelsChanged;
    private readonly Action<string> _banner;
    private readonly Action<string?>? _downloadChanged;
    private readonly ListBox _list = NativeList.Box();
    private readonly TextBox _detail;
    private readonly CheckBox _licence;
    private readonly NativeProgressBar _bar = new() { Dock = DockStyle.Top };
    private readonly Label _progress;
    private readonly Button _download;
    private readonly Button _cancelDownload;
    private readonly Button _remove;
    private readonly Label _status;
    private readonly Label _storage = NativeUi.Text("", 9.5f, muted: true);
    private JsonObject? _data;
    private List<JsonObject> _packs = new();
    private string? _downloadJob;
    private bool _downloading;
    private bool _downloadStarting;
    private readonly Func<string?>? _mutationBlock;
    private readonly string? _knownDownloadJob;

    public NativeModelsDialog(NativeApi api, Func<Task> modelsChanged, Action<string> banner,
        Action<string?>? downloadChanged = null, Func<string?>? mutationBlock = null,
        string? knownDownloadJob = null)
    {
        _api = api; _modelsChanged = modelsChanged; _banner = banner;
        _downloadChanged = downloadChanged; _mutationBlock = mutationBlock;
        _knownDownloadJob = knownDownloadJob;
        NativeUi.StyleDialog(this, "Models", 1040, 720);
        Ui.LogicalHeight(_bar, 12);

        var note = NativeUi.Text(
            "What is actually on this PC, file by file. Downloads are the installer's exact URLs, up to 4 files at once, resumable — a partial from Setup resumes here, and a finished file is skipped only at exact server size. One pack downloads at a time so shared files never race. Removing a pack deletes only its model files under ComfyUI's models folder, keeps shared files another pack still needs, and never touches your outputs.",
            9.5f, muted: true);
        note.Dock = DockStyle.Top; Ui.LogicalPadding(note, new Padding(16, 10, 16, 0));
        note.TextAlign = ContentAlignment.TopLeft;

        _detail = NativeUi.Box(multiline: true);
        _detail.ReadOnly = true; _detail.Dock = DockStyle.Fill;
        _detail.BackColor = Theme.Panel; _detail.Font = Theme.Font(9.5f);
        _licence = NativeUi.Check("");
        _licence.Dock = DockStyle.Bottom; _licence.Visible = false;
        _progress = NativeUi.Text("", 9.5f, muted: true);
        _progress.Dock = DockStyle.Bottom;
        _progress.TextAlign = ContentAlignment.TopLeft;
        _bar.Dock = DockStyle.Bottom;

        var split = new SplitContainer { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        Ui.LogicalPadding(split, new Padding(16, 8, 16, 8));
        Ui.LogicalSplit(split, 360, 180, 220);
        split.Panel1.Controls.Add(_list);
        var right = new BufferedPanel { Dock = DockStyle.Fill };
        Ui.LogicalPadding(right, new Padding(12, 0, 0, 0));
        right.Controls.Add(_detail);
        right.Controls.Add(_licence);
        right.Controls.Add(_progress);
        right.Controls.Add(_bar);
        split.Panel2.Controls.Add(right);
        _list.SelectedIndexChanged += (_, _) => ShowSelected();

        _status = NativeUi.Text("", 9.5f, muted: true);
        var bottom = NativeUi.Row(DockStyle.Bottom, new Padding(16, 8, 16, 12));
        _download = NativeUi.Button("Download", primary: true);
        _download.Click += async (_, _) => await DownloadAsync();
        _cancelDownload = NativeUi.Button("Cancel download (partials are kept)");
        _cancelDownload.Visible = false;
        _cancelDownload.Click += async (_, _) =>
        {
            if (_downloadJob == null) return;
            try { await _api.PostAsync("/models/download/" + _downloadJob + "/cancel"); }
            catch { /* the poll will show the real state */ }
        };
        _remove = NativeUi.Button("Remove pack…", danger: true);
        _remove.Click += async (_, _) => await RemoveAsync();
        var refresh = NativeUi.Button("Refresh");
        refresh.Click += async (_, _) => await LoadAsync();
        var clearState = NativeUi.Button("Clear wallpaper upscale data…", danger: true);
        clearState.Click += async (_, _) =>
        {
            if (_mutationBlock?.Invoke() is { } blocked) { _status.Text = blocked; return; }
            if (MessageBox.Show(this, NativeUpscale.ClearConfirmation,
                    Logic.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try
            {
                var done = await _api.PostAsync("/result-data/clear-wallpaper-state",
                    new JsonObject { ["confirm"] = true });
                _status.Text = NativeJson.Str(done, "message") ?? "";
                await LoadAsync();
            }
            catch (Exception e) { _status.Text = e.Message; }
        };
        bottom.Controls.AddRange(new Control[]
            { _download, _cancelDownload, _remove, refresh, clearState, _status });
        _storage.Dock = DockStyle.Top;
        Ui.LogicalPadding(_storage, new Padding(16, 6, 16, 0));
        _storage.TextAlign = ContentAlignment.TopLeft;

        Controls.Add(split);
        Controls.Add(bottom);
        Controls.Add(_storage);
        Controls.Add(note);
        Shown += async (_, _) =>
        {
            await LoadAsync();
            // A download this window started earlier is known by id,
            // so reopening Models picks its progress and Cancel back
            // up instead of pretending it is lost.
            if (_knownDownloadJob != null && !_downloading)
                await PollDownloadAsync(_knownDownloadJob);
        };
        FormClosing += (_, e) =>
        {
            if (_downloading)
                _banner("The model download is still running while PanGen is open. Reopen Models to see its progress or cancel it. Closing PanGen will ask before stopping it.");
        };
    }

    private JsonObject? Selected() =>
        _list.SelectedIndex >= 0 && _list.SelectedIndex < _packs.Count
            ? _packs[_list.SelectedIndex] : null;

    private async Task LoadAsync()
    {
        try
        {
            _data = await _api.GetAsync("/models");
            try { _storage.Text = NativeUpscale.StorageLabel(
                await _api.GetAsync("/result-data/storage")); }
            catch { _storage.Text = ""; }
            _packs = (NativeJson.Arr(_data, "packs") ?? new JsonArray())
                .OfType<JsonObject>().ToList();
            var keep = _list.SelectedIndex;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var pack in _packs)
                _list.Items.Add($"{NativeJson.Str(pack, "label")}   [{State(pack)}]");
            _list.EndUpdate();
            if (_list.Items.Count > 0)
                _list.SelectedIndex = Math.Clamp(keep, 0, _list.Items.Count - 1);
            long? free = NativeJson.Long(_data, "disk_free_bytes")
                ?? NativeJson.Long(_data, "free_bytes")
                ?? NativeJson.Long(_data, "available_bytes");
            _status.Text = NativeJson.Bool(_data, "available") == true
                ? free == null ? "" : NativeText.Bytes(free) + " free on the model drive"
                : NativeJson.Str(_data, "message") ?? "";
            ShowSelected();
        }
        catch (Exception e) { _status.Text = e.Message; }
    }

    private string State(JsonObject pack) =>
        NativeJson.Bool(_data, "available") != true ? "unknown"
        : NativeJson.Bool(pack, "installed") == true ? "installed"
        : NativeJson.Bool(pack, "any_present") == true ? "partial" : "not installed";

    private void ShowSelected()
    {
        if (Selected() is not { } pack) { _detail.Text = ""; return; }
        var lines = new List<string>
        {
            $"{NativeJson.Str(pack, "label")}  —  {State(pack)}",
            $"about {NativeText.Bytes(NativeJson.Long(pack, "approx_bytes"))} total"
                + (NativeJson.Bool(pack, "installed") != true && NativeJson.Bool(_data, "available") == true
                    ? $" · about {NativeText.Bytes(NativeJson.Long(pack, "download_bytes"))} to download" : ""),
            "",
            NativeJson.Str(pack, "description") ?? "",
        };
        if (pack["requires_node"] != null)
            lines.Add(NativeJson.Bool(pack, "node_installed") == true
                ? "ComfyUI-GGUF node: installed."
                : "ComfyUI-GGUF node: missing. Download installs it first (zip plus pip requirements), and ComfyUI then needs a restart — close and reopen PanGen.");
        if (NativeJson.Arr(pack, "pip_packages") is { Count: > 0 } pip)
            lines.Add("Download also pip-installs "
                + string.Join(", ", pip.OfType<JsonValue>()
                    .Select(v => v.TryGetValue<string>(out var s) ? s : ""))
                + " (CPU) into the app Python if missing.");
        if (NativeJson.Bool(pack, "profile_ok") != true)
            lines.Add($"For the {string.Join("/", (NativeJson.Arr(pack, "profiles") ?? new JsonArray()).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : ""))} profile only; this install is {NativeJson.Str(_data, "profile")}.");
        lines.Add("");
        foreach (var f in (NativeJson.Arr(pack, "files") ?? new JsonArray()).OfType<JsonObject>())
        {
            var state = NativeJson.Str(f, "state");
            var mark = state == "installed" ? "✓" : state == "partial" ? "◐" : state == "unknown" ? "?" : "—";
            lines.Add($"{mark} {NativeJson.Str(f, "name")} · models/{NativeJson.Str(f, "folder")} · "
                + (state == "missing"
                    ? "missing, about " + NativeText.Bytes(NativeJson.Long(f, "approx_bytes"))
                    : NativeText.Bytes(NativeJson.Long(f, "size_bytes")) + " on disk")
                + (NativeJson.Bool(f, "shared") == true ? " · shared" : "")
                + (state == "partial" ? " · partial, will resume" : ""));
        }
        lines.Add("\"Installed\" here means every file is present at or above its catalog minimum with no download in progress; only Verify exact size / resume proves the server's exact byte count.");
        var licence = NativeJson.Obj(pack, "licence");
        lines.Add("");
        lines.Add($"Licence: {NativeJson.Str(licence, "name")}. {NativeJson.Str(licence, "text")}");
        if (NativeJson.Str(licence, "url") is { } licenceUrl) lines.Add("Official page: " + licenceUrl);
        _detail.Text = string.Join("\r\n", lines);
        _detail.SelectionStart = 0;

        bool requires = NativeJson.Bool(licence, "requires_acceptance") == true;
        _licence.Visible = requires;
        _licence.Checked = false;
        _licence.Text = $"I have read and accept the {NativeJson.Str(licence, "name") ?? "model licence"} for this pack.";
        // "Installed" means present and plausibly complete; only the
        // server's exact byte count proves it, so verify/resume stays.
        _download.Text = NativeJson.Bool(pack, "installed") == true ? "Verify exact size / resume"
            : NativeJson.Bool(pack, "any_present") == true ? "Resume download" : "Download";
        _download.Enabled = !_downloading
            && NativeJson.Bool(_data, "available") == true
            && NativeJson.Bool(pack, "profile_ok") == true;
        _remove.Enabled = !_downloading
            && NativeJson.Bool(pack, "any_present") == true
            && NativeJson.Bool(_data, "available") == true;
    }

    private async Task DownloadAsync()
    {
        if (_mutationBlock?.Invoke() is { } blocked) { _status.Text = blocked; return; }
        if (Selected() is not { } pack || _downloading || _downloadStarting) return;
        _downloadStarting = true;
        _download.Enabled = false;
        _progress.Text = "Starting…";
        JsonObject? job;
        try
        {
            var r = await _api.PostAsync("/models/download", new JsonObject
            {
                ["pack"] = NativeJson.Str(pack, "key"),
                ["licence_accepted"] = _licence.Visible && _licence.Checked,
            });
            job = NativeJson.Obj(r, "job");
        }
        catch (Exception e)
        {
            _downloadStarting = false;
            _progress.Text = e.Message;
            ShowSelected();
            return;
        }
        string? id = NativeJson.Str(job, "id");
        if (id == null)
        {
            _downloadStarting = false;
            _progress.Text = "The local backend did not start the download.";
            ShowSelected();
            return;
        }
        try { await PollDownloadAsync(id); }
        finally { _downloadStarting = false; }
    }

    private async Task PollDownloadAsync(string jobId)
    {
        // First ask whether it is still real: a known id from an
        // earlier dialog may have finished while Models was closed.
        JsonObject? first;
        try { first = NativeJson.Obj(await _api.GetAsync("/models/download/" + jobId), "job"); }
        catch (Exception e)
        {
            int status = e is NativeApiException api ? api.Status : 0;
            if (NativeJobResume.Classify(status, e.Message) == NativeJobLookup.Unknown)
                _downloadChanged?.Invoke(null);
            else
            {
                // A timeout is not proof the download ended.  Keep
                // the id in the main window so reopening/closing
                // can ask again instead of losing a live download.
                _downloadChanged?.Invoke(jobId);
                _status.Text = "Could not check the earlier download just now; PanGen has kept track of it.";
            }
            return;
        }
        if (first == null) { _downloadChanged?.Invoke(null); return; }
        _downloadJob = jobId;
        _downloading = true;
        _downloadChanged?.Invoke(_downloadJob);   // the main window asks about it on close
        _download.Enabled = false; _remove.Enabled = false;
        _cancelDownload.Visible = true;
        bool finished = false;
        try
        {
            while (!IsDisposed)
            {
                JsonObject? current;
                try { current = NativeJson.Obj(await _api.GetAsync("/models/download/" + _downloadJob), "job"); }
                catch (Exception e)
                {
                    int status = e is NativeApiException api ? api.Status : 0;
                    if (NativeJobResume.Classify(status, e.Message) == NativeJobLookup.Unknown)
                    { finished = true; break; }
                    await Task.Delay(700);
                    continue;
                }
                if (current == null) { finished = true; break; }
                var percent = NativeJson.Double(current, "percent");
                string downloadStatus = NativeJson.Str(current, "status") ?? "";
                // Only a running download may stripe; error, cancelled
                // and done stop where they stand (1.4).
                _bar.Set(percent, percent == null && downloadStatus == "running",
                    downloadStatus == "done", failed: downloadStatus == "error");
                var files = (NativeJson.Arr(current, "files") ?? new JsonArray())
                    .OfType<JsonObject>()
                    .Select(f => $"{NativeJson.Str(f, "name")}: {NativeJson.Str(f, "state")} "
                        + NativeText.Bytes(NativeJson.Long(f, "bytes_done"))
                        + (NativeJson.Long(f, "bytes_total") is { } t ? " / " + NativeText.Bytes(t) : ""));
                string progressText =
                    (percent == null
                        ? NativeText.Bytes(NativeJson.Long(current, "bytes_done")) + " so far"
                        : $"{percent:0.#}% · {NativeText.Bytes(NativeJson.Long(current, "bytes_done"))} of {NativeText.Bytes(NativeJson.Long(current, "bytes_total"))}")
                    + $" · elapsed {NativeText.Duration(NativeJson.Double(current, "elapsed_seconds"))}\r\n"
                    + (NativeJson.Str(current, "message") ?? "") + "\r\n"
                    + string.Join("\r\n", files);
                // Bar and this label only -- a download tick never
                // relayouts the dialog (checked 2026-12-14).
                if (_progress.Text != progressText) _progress.Text = progressText;
                if (NativeJson.Str(current, "status") != "running")
                {
                    finished = true;
                    if (NativeJson.Str(current, "status") == "done")
                    {
                        _banner(NativeJson.Str(current, "message") ?? "Download finished.");
                        await LoadAsync();
                        await _modelsChanged();
                    }
                    break;
                }
                await Task.Delay(700);
            }
        }
        finally
        {
            _downloading = false;
            // Only a download the backend says is over is forgotten;
            // closing this dialog leaves the main window knowing the
            // job id, so closing PanGen can ask about it.
            if (finished) { _bar.Freeze(); _downloadChanged?.Invoke(null); }
            _downloadJob = null;
            if (!IsDisposed) { _cancelDownload.Visible = false; ShowSelected(); }
        }
    }

    private async Task RemoveAsync()
    {
        if (_mutationBlock?.Invoke() is { } blocked) { _status.Text = blocked; return; }
        if (Selected() is not { } pack) return;
        var label = NativeJson.Str(pack, "label");
        using var form = new Form();
        NativeUi.StyleDialog(form, "Remove pack", 560, 240);
        var text = NativeUi.Text(
            $"Delete {label} model files from ComfyUI? Shared files another installed pack still needs are kept, and your outputs are never touched. Type REMOVE to confirm.",
            10f);
        text.Dock = DockStyle.Top; Ui.LogicalPadding(text, new Padding(16, 12, 16, 0));
        text.TextAlign = ContentAlignment.TopLeft;
        var box = NativeUi.Box();
        box.PlaceholderText = "REMOVE";
        box.Dock = DockStyle.Top; // single-line TextBox sizes to its font
        var row = NativeUi.Row(DockStyle.Bottom, new Padding(16, 8, 16, 12));
        var go = NativeUi.Button("Delete model files", danger: true);
        go.Enabled = false;
        box.TextChanged += (_, _) => go.Enabled = box.Text.Trim() == "REMOVE";
        go.Click += (_, _) => { form.DialogResult = DialogResult.OK; form.Close(); };
        var keep = NativeUi.Button("Keep it");
        keep.Click += (_, _) => { form.DialogResult = DialogResult.Cancel; form.Close(); };
        row.Controls.AddRange(new Control[] { go, keep });
        var holder = new BufferedPanel { Dock = DockStyle.Fill };
        Ui.LogicalPadding(holder, new Padding(16, 4, 16, 4));
        holder.Controls.Add(box);
        form.Controls.Add(holder);
        form.Controls.Add(row);
        form.Controls.Add(text);
        form.Shown += (_, _) => box.Focus();
        if (form.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var r = await _api.PostAsync("/models/remove", new JsonObject
            {
                ["pack"] = NativeJson.Str(pack, "key"), ["confirm"] = true,
            });
            var removed = NativeJson.Arr(r, "removed")?.Count ?? 0;
            var kept = (NativeJson.Arr(r, "kept") ?? new JsonArray()).OfType<JsonObject>()
                .Select(k => $"{NativeJson.Str(k, "name")} ({NativeJson.Str(k, "reason")})").ToList();
            // own_removed counts only the pack's own (not shared)
            // files that were really on disk.  When it is 0 -- the
            // gated-pack case, where the downloads never landed --
            // say that plainly instead of a "removed 0 file(s)" that
            // implies something was deleted.  An older backend that
            // does not report it falls back to the total count.
            long ownRemoved = NativeJson.Long(r, "own_removed") ?? removed;
            _banner(ownRemoved == 0
                ? $"{label}: nothing of this pack itself was on disk, so there was nothing to remove — it is not installed."
                    + (removed > 0 ? $" ({removed} shared file(s) it used were deleted too.)" : "")
                    + (kept.Count > 0 ? " Kept for other packs: " + string.Join(", ", kept) + "." : "")
                : $"{label}: removed {removed} file(s)"
                    + (kept.Count > 0 ? "; kept " + string.Join(", ", kept) : "")
                    + ". Outputs untouched.");
            await LoadAsync();
            await _modelsChanged();
        }
        catch (Exception e) { _status.Text = e.Message; }
    }
}
