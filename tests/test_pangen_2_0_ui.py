import pathlib, unittest
ROOT = pathlib.Path(__file__).resolve().parents[1]
class PanGen20(unittest.TestCase):
    def read(self, p): return (ROOT/p).read_text()
    def test_version(self):
        self.assertIn('Version = "2.2.15"', self.read("windows/Logic.cs"))
        self.assertIn('VERSION = "2.2.15"', self.read("app/wallpaper_app.py"))
        self.assertIn('VERSION="2.2.15"', self.read("windows/build.sh"))
    def test_ui_spec(self):
        app = self.read("windows/NativeApp.cs"); ui = self.read("windows/Native20.cs")
        for s in ["Cut out a logo","Drop an image or a whole folder here",
                  "Make your first wallpaper","Drop it anywhere","Favorites",
                  "UpscaleChoiceAsync","ShowTileMenu","ShowFullSize",
                  "AddProgressTile","ShowComplete","PanCompleteBanner"]:
            self.assertIn(s, app)
        for s in ["PanProgressTile","PanFavorites","AmberOutline"]:
            self.assertIn(s, ui)
        self.assertNotIn('"Just the logo"', app)
        # No results search bar (History search stays).
        self.assertNotIn("_resultSearch", app)
        self.assertNotIn("Search results", app)

    def test_refined_controls(self):
        app = self.read("windows/NativeApp.cs")
        api = self.read("windows/NativeApi.cs")
        inst = self.read("windows/Installer.cs")
        # Pills, not full-width dropdowns, for upscale/background.
        for name in ["_upscaleScaleButtons", "_upscaleModelButtons",
                     "_backgroundButtons", '"7680 wide"', '"Custom width"',
                     '"Remacri 4x"', '"AI cutout"', '"Solid colour"']:
            self.assertIn(name, app)
        self.assertNotIn("ComboBox _upscaleScale", app)
        self.assertNotIn("ComboBox _upscaleModel", app)
        self.assertNotIn("ComboBox _backgroundMethod", app)
        # E1: mockup measurements, left panel, no drawers, no tab icons.
        e1 = self.read("windows/NativeE1.cs")
        for name in ["3823", "2128", "D(132)", "D(900)", "D(62)", "D(797)",
                     "_outputFolderButton", "ShowOutputFolderDialog",
                     '"Training prompt"', '"Other sizes"', "_promptCard",
                     "LayoutAdvanced(width)"]:
            self.assertIn(name, app + e1)
        self.assertNotIn("Saved prompts and Help & limits", app)
        self.assertNotIn('PanPlayButton("History", "history")', app)
        self.assertIn("plain-text tab", api)
        self.assertIn("class PanCheckBox", self.read("windows/Native20.cs"))
        for gone in ["_bestQuality", "BestQualityApplies", "ApplyBestQuality",
                     "On = Qwen best", "_bestCard", '"Best quality"']:
            self.assertNotIn(gone, app)
        # E1 QA: no duplicate route bar under the Generate hint, no
        # middot tech chain or half-clipped sliver at the panel bottom;
        # labelled ADVANCED controls, then TECHNICAL DETAIL.
        self.assertNotIn("Wrapped(_routeNote", app)
        self.assertNotIn("profile  ·  ComfyUI", app)
        for name in ["GenerateHint()", 'Section("ADVANCED")',
                     'Section("TECHNICAL DETAIL")', "DetailLines",
                     "viewport - y < D(420)", "Block(_backendCaption"]:
            self.assertIn(name, app)
    def test_installer_spec(self):
        inst = self.read("windows/Installer.cs")
        for s in ["Welcome to","1 — Where it lives","2 — Graphics card (auto-detected)",
                  "3 — Models (only what you need)","your models, history, output and settings stay",
                  "Launch ","All models","UpdateModels.Detected"]:
            self.assertIn(s, inst)
    def test_f1b_g1(self):
        app = self.read("windows/NativeApp.cs")
        g1 = self.read("windows/NativeG1.cs")
        common = self.read("windows/Common.cs")
        inst = self.read("windows/Installer.cs")
        # G1 palette, no old accent anywhere in the UI source.
        for rgb in ["(23, 20, 18)","(30, 26, 23)","(38, 33, 29)",
                    "(217, 142, 50)","(61, 42, 23)","(240, 181, 107)"]:
            self.assertIn(rgb, common)
        for f in (ROOT/"windows").glob("*.cs"):
            src = f.read_text()
            self.assertNotIn("(139, 92, 246)", src, f.name)
            self.assertNotIn("violet", src.lower(), f.name)
        # Tile buttons, menu, banner; inspector/right-click/toast gone.
        for name in ['"Before/after"','"Open folder"','"Save a copy"',
                     '"Use as next input"','"Make another size"','"Edit this"',
                     '"Set as wallpaper"','"Copy image"','"Details"',
                     "SeparatorBefore: true","D(797)","0.45",
                     "saved to your output folder","PanTaskbar.Sizzle()",
                     'task is not ("auto" or "upscale")','"16 : 9"','"2 : 3"',
                     '"Editing below"',"UseCustomBar()"]:
            self.assertIn(name, app)
        for gone in ["_detailPanel","ContextMenuStrip","MouseButtons.Right",
                     "ShowToast","ShowDetail"]:
            self.assertNotIn(gone, app)
        for name in ["class PanCompleteBanner","class PanTileMenu",
                     "class PanStepper","class PanLineLabel","Complete!"]:
            self.assertIn(name, g1)
        # Sizzle embedded and packaged; Settings toggle still rules.
        self.assertIn("pangen-complete-sizzle.wav", self.read("windows/LocalGenerator.csproj"))
        self.assertIn("pangen-complete-sizzle.wav", self.read("windows/build.sh"))
        self.assertTrue((ROOT/"windows/pangen-complete-sizzle.wav").exists())
        self.assertIn("if (!PanMotion.Sound) return;", self.read("windows/Native20.cs"))
        # Installer logs hidden by default, failure opens them.
        self.assertIn('"Show logs"', inst); self.assertIn('"Hide logs"', inst)
        self.assertIn("_logBox.Visible = false;", inst)
        self.assertIn("if (!cancelled) { _logsShown = true;", inst)

    def test_hover_and_boxes(self):
        # Real Windows 2026-12-17: hover moved paint (clipped tops,
        # jumped labels, a 16ms tab timer) and field labels grew
        # over the boxes under them.  Hover/press are colour only.
        import re
        for f in (ROOT/"windows").glob("*.cs"):
            src = f.read_text()
            self.assertNotIn("-lift", src, f.name)
            self.assertNotIn("_animTimer", src, f.name)
            self.assertNotIn("_animPhase", src, f.name)
            # No hover/press handler may set bounds or relayout.
            for m in re.finditer(r"Mouse(Enter|Leave|Down|Up|Move)[^\n]*(?:\n[^\n]*){0,3}", src):
                if "Scroll" in m.group(0) or "drag" in m.group(0).lower():
                    continue
                self.assertNotIn("SetBounds", m.group(0), f.name)
        api = self.read("windows/NativeApi.cs")
        self.assertIn("SmoothingMode.None", api)       # exact backdrop, no ghost fringe
        self.assertIn("0x0083", api)                   # combo: no native non-client frame
        self.assertIn("HandSized", self.read("windows/UiLayout.cs"))
        app = self.read("windows/NativeApp.cs")
        self.assertIn("Fixed(fields[i].Label", app)
        self.assertIn("LayoutLogic.TwoColumns", app)
        self.assertIn("LayoutLogic.PopupPlace", self.read("windows/NativeG1.cs"))
        self.assertIn("LayoutLogic.DropDownWidth", self.read("windows/UiLayout.cs"))

    def test_whole_tile_hover(self):
        # Real Windows 2026-12-17: hovering a tile only lit the bottom
        # half -- WinForms tells the card the pointer left it when it
        # crosses onto the picture child.  H1: the card listens to
        # every descendant, asks Windows what is really under the
        # pointer, and hover is colour only (amber border all round,
        # surface and letterbox one step up, picture untouched).
        api = self.read("windows/NativeApi.cs")
        card = api.split("class NativeCard")[1].split("class PanPromptHost")[0]
        for s in ["WireHover(this)", "WindowFromPoint", "GetParent",
                  "ControlAdded", "if (child.Visible) child.Invalidate();",
                  "_hover ? Theme.Surface2 : Theme.Surface",
                  "IsNew || _hover ? Theme.Accent : Theme.Line",
                  "IsNew || _hover ? 1.5f : 1f"]:
            self.assertIn(s, card)
        for ev in ["MouseEnter", "MouseLeave", "MouseMove"]:
            self.assertIn(f"c.{ev} +=", card)
        # The old card-only enter/leave is gone, and hover moves nothing.
        self.assertNotIn("OnMouseEnter", card)
        self.assertNotIn("OnMouseLeave", card)
        for gone in ["SetBounds", "PerformLayout", "Timer"]:
            self.assertNotIn(gone, card)
        # Letterbox lift is the picked colour, picture draw untouched;
        # labels and child corners follow the hovered surface.
        self.assertIn("PictureWellHover = Color.FromArgb(30, 25, 21)",
                      self.read("windows/NativeE1.cs"))
        self.assertIn("E1.PictureWellHover", api)
        self.assertIn("NativeCard { Hovered: true }) return Theme.Surface2", api)
        self.assertIn("NativeCard { Hovered: true } && Fill == Theme.Surface",
                      self.read("windows/NativeG1.cs"))
        # Progress/queued tiles get the same surface+border hover.
        ui = self.read("windows/Native20.cs")
        tile = ui.split("class PanProgressTile")[1].split("class PanFavorites")[0]
        self.assertIn("_hover ? Theme.Surface2 : Theme.Surface", tile)
        self.assertIn("_hover || !Queued ? Theme.Accent : Theme.Line", tile)

    def test_model_dropdown_is_the_only_model_choice(self):
        # 2026-12-17, approved mockups: no quality card/toggle.
        # Generate takes the card's exact top (no y advance between
        # the layout comment and Put), and Options' Model dropdown
        # already carried every route the toggle could set -- the
        # toggle only selected a row in it (and its Wallpaper-off
        # "flux" key search never even matched q6_k/q8_0/q3_k_s).
        import ast
        app = self.read("windows/NativeApp.cs")
        block = app.split("// Big amber Generate directly under Options")[1]
        self.assertNotIn("y +=", block.split("Put(_go, x, y, width, D(104));")[0])
        for s in ["fields.Add((_modelLabel, _model))",
                  "fields.Add((_editModelLabel, _editModel))",
                  "fields.Add((_modelLabel, _modelFixed))",
                  "foreach (var m in rows)",
                  "NativeModels.ForEngine(_models.OfType<JsonObject>(), _engine)",
                  "var choices = _editModels.Select(row => new Choice(",
                  "not installed", "not available on",
                  "FLUX.1 Fill \u2014 Qwen cannot do painted masks",
                  "BiRefNet AI cutout", '"RealESRGAN x4plus"', '"Remacri 4x"']:
            self.assertIn(s, app)
        # Saved state: the old bool is not a property any more; the
        # recorded dropdown/per-task picks are the migration.
        logic = self.read("windows/NativeLogic.cs")
        self.assertNotIn("public bool? BestQuality", logic)
        self.assertIn("no effective model changes", logic)
        # Backend catalogs, read as data: every profile's dropdown
        # rows and defaults, unchanged.
        tree = ast.parse(self.read("app/wallpaper_app.py"))
        consts = {}
        for node in tree.body:
            if isinstance(node, ast.Assign) and len(node.targets) == 1 \
                    and isinstance(node.targets[0], ast.Name):
                try: consts[node.targets[0].id] = ast.literal_eval(node.value)
                except Exception: pass
        self.assertEqual(consts["WALLPAPER_MODEL_ORDER"], {
            "16gb": ("qwen_v2_training_prompt", "qwen_v2_single_pass",
                     "qwen_outpaint",
                     "qwen_v1_zoom_out", "q6_k", "q8_0", "q3_k_s",
                     "klein_9b", "krea2_turbo", "qwen_full_frame", "ideogram_46_gguf_q6_k", "ideogram_46_gguf_q4_k_m", "ideogram_46", "moss_anypaint"),
            "12gb": ("q3_k_s", "q6_k", "qwen_full_frame"),
            "8gb": ("q3_k_s", "q6_k", "q8_0")})
        self.assertEqual(consts["DEFAULT_WALLPAPER_MODEL"],
                         {"16gb": "qwen_v2_training_prompt",
                          "12gb": "q3_k_s", "8gb": "q3_k_s"})
        self.assertEqual(consts["EDIT_MODEL_ORDER"], {
            "16gb": ("qwen_edit", "klein_edit"),
            "12gb": ("qwen_edit", "klein_edit"),
            "8gb": ("klein_edit",)})
        self.assertEqual(consts["EDIT_MODEL_LABELS"],
                         {"qwen_edit": "Qwen", "klein_edit": "Klein (fast)"})
        short = {k: v["label"].split(" \u2014 ")[0]
                 for k, v in consts["WALLPAPER_MODEL_DEFS"].items()}
        self.assertEqual(short, {
            "q6_k": "FLUX.1 Fill Q6_K", "q8_0": "FLUX.1 Fill Q8_0",
            "q3_k_s": "FLUX.1 Fill Q3_K_S",
            "qwen_outpaint": "Qwen v2 \u00b7 Original",
            "qwen_v2_training_prompt": "Qwen v2 \u00b7 Recommended",
            "qwen_v2_single_pass": "Qwen v2 \u00b7 Single pass (trial)",
            "qwen_v1_zoom_out": "Qwen v1 \u00b7 Big zoom-out (test)",
            "klein_9b": "FLUX.2 Klein 9B",
            "krea2_turbo": "Krea 2 Turbo",
            "qwen_full_frame": "Qwen Full-frame",
            "ideogram_46_gguf_q6_k": "Ideogram 4.6 dev (GGUF Q6_K)",
            "ideogram_46_gguf_q4_k_m": "Ideogram 4.6 dev (GGUF Q4_K_M)",
            "ideogram_46": "Ideogram 4.6 dev",
            "moss_anypaint": "MOSS AnyPaint"})
        # Help and README name the dropdown, not a toggle.
        self.assertIn("Model dropdown in Options",
                      self.read("windows/NativeDialogs.cs"))
        self.assertNotIn("Best quality", self.read("windows/NativeDialogs.cs"))
        self.assertNotIn("Best quality", self.read("README.md"))

    def test_settings_check_for_updates(self):
        # 2.0.1: Settings gets its own Check for updates button, on
        # the same coordinator as the launch check and About's
        # button -- one check path, never a second one.  The button
        # disables while it asks, a newer release opens the usual
        # update popup, and up-to-date / failure are said plainly.
        app = self.read("windows/NativeApp.cs")
        settings = app.split("private void ShowSettings()")[1]
        settings = settings.split("private void ApplyResultFilter")[0]
        self.assertIn('NativeUi.Button("Check for updates")', settings)
        self.assertIn("checkUpdates.Enabled = false;", settings)
        self.assertIn("await _updates.CheckManuallyAsync()", settings)
        self.assertIn("_updates.Prompt(release);", settings)
        self.assertIn("You're up to date \u2014 PanGen {Logic.Version} is the latest release.",
                      settings)
        self.assertIn('result.Error ?? "GitHub could not be reached. Try again later."',
                      settings)
        # About keeps its own button on the same coordinator.
        dialogs = self.read("windows/NativeDialogs.cs")
        self.assertIn('NativeUi.Button("Check for updates", primary: true)', dialogs)
        self.assertIn("updates.CheckManuallyAsync()", dialogs)

    def test_saved_prompts_text_only_and_model_rename(self):
        # 2.0.1, two more approved changes.  (1) Applying a saved
        # prompt changes ONLY the prompt text: the record still
        # stores the settings it was saved with, but the apply path
        # ignores them -- no model, size or any other setting moves.
        # History Rerun is a different feature and keeps restoring
        # full settings.  (2) The default Qwen wallpaper route is
        # labelled "Qwen v2 \u00b7 Recommended" -- display only: the
        # internal key is unchanged, so a pick saved under the old
        # label still selects the same route after upgrade.
        app = self.read("windows/NativeApp.cs")
        self.assertIn("(_, prompt) => { _pendingRerun = null; ApplyPresetPrompt(prompt);", app)
        self.assertNotIn("ApplySettings(settings, prompt, legacy: true)", app)
        body = app.split("private void ApplyPresetPrompt(string prompt)")[1]
        body = body.split("private void ApplySettings")[0]
        self.assertIn("_prompt.Text = prompt;", body)
        for forbidden in ("SelectKey", "FillOutputs", "ApplySettings",
                          "CaptureSettings", "_modelGuidanceEngaged"):
            self.assertNotIn(forbidden, body)
        # Rerun untouched: full settings restore, as before.
        self.assertIn("ApplySettings(rerun.Settings.ToJson(), rerun.Prompt);", app)
        panels = self.read("windows/NativePanels.cs")
        self.assertIn("Applying a saved prompt changes only the prompt words", panels)
        # The rename lives in the backend label; keys and order stay.
        import ast
        tree = ast.parse(self.read("app/wallpaper_app.py"))
        consts = {}
        for node in tree.body:
            if isinstance(node, ast.Assign) and len(node.targets) == 1 \
                    and isinstance(node.targets[0], ast.Name):
                try: consts[node.targets[0].id] = ast.literal_eval(node.value)
                except Exception: pass
        defs = consts["WALLPAPER_MODEL_DEFS"]
        self.assertEqual(defs["qwen_v2_training_prompt"]["label"],
                         "Qwen v2 \u00b7 Recommended \u2014 staged whole-scene")
        self.assertEqual(defs["qwen_outpaint"]["label"],
                         "Qwen v2 \u00b7 Original \u2014 staged whole-scene (v7)")
        self.assertEqual(defs["qwen_v1_zoom_out"]["label"],
                         "Qwen v1 \u00b7 Big zoom-out (test) \u2014 older LoRA for very large extensions")
        self.assertEqual(consts["DEFAULT_WALLPAPER_MODEL"]["16gb"],
                         "qwen_v2_training_prompt")
        self.assertEqual(consts["WALLPAPER_MODEL_ORDER"]["16gb"][0],
                         "qwen_v2_training_prompt")

    def test_comfyui_has_no_window(self):
        # 2.0.1: ComfyUI starts with no console window at all --
        # not even a minimized taskbar button.  Its output is
        # pumped into PanGen's own log (logs\launcher.log) so a
        # failed start is still diagnosable, and the timeout
        # message points at the log instead of a window that no
        # longer exists.  Shutdown never needed the window:
        # StopComfyAsync already falls back to a process-tree kill
        # when CloseMainWindow finds nothing to close.
        launcher = self.read("windows/Launcher.cs")
        self.assertIn("WorkingDirectory = comfy, UseShellExecute = false", launcher)
        self.assertIn("CreateNoWindow = true", launcher)
        self.assertIn("RedirectStandardOutput = true, RedirectStandardError = true", launcher)
        self.assertIn('_log.Write("ComfyUI: " + e.Data)', launcher)
        self.assertIn("BeginOutputReadLine()", launcher)
        self.assertIn("BeginErrorReadLine()", launcher)
        self.assertNotIn("ProcessWindowStyle.Minimized", launcher)
        self.assertNotIn("Check its minimized window", launcher)
        self.assertIn(r"Its output is in logs\\launcher.log", launcher)
        lifecycle = self.read("windows/BackendLifecycle.cs")
        self.assertIn("process.Kill(entireProcessTree: true)", lifecycle)
        self.assertIn("process.CloseMainWindow()", lifecycle)

    def test_no_run_headings(self):
        # 2026-12-18: the run heading rows ("Wallpaper · prompt...",
        # "Upscale · (no prompt needed)", "Batch · N photos...") are
        # gone from Results -- they piled up at the bottom of the
        # list as a log, and adding one scrolled the view down to it,
        # away from the newest picture at the top.  Failure banners
        # land at the top instead, trimmed oldest-last like cards,
        # and nothing scrolls the view away from the top.
        app = self.read("windows/NativeApp.cs")
        self.assertNotIn("AddRunTitle", app)
        self.assertNotIn('"run-title"', app)
        self.assertNotIn("ScrollResults", app)
        self.assertNotIn("_resultsScroll.SyncScrollbars(max)", app)
        failure = app.split("private void AddFailure")[1]
        failure = failure.split("/// One built card")[0]
        self.assertIn("SetChildIndex(label", failure)
        self.assertIn("GetChildIndex(_resultsEmpty) + 1", failure)
        self.assertIn("TakeLast", failure)
        self.assertIn("_resultsScroll.SyncScrollbars(0)", failure)

    def test_cancel_stays_clickable_while_running(self):
        # 2.0.2: the 2.0.1 report -- Cancel generation was
        # visible but "wasn't even clickable" for the whole run.
        # SetRunning disabled _leftScroll, and a disabled container
        # disables every child in WinForms, the action row included:
        # the exact opposite of the lock's intent.  The lock is now
        # per control (ApplyRunningLock) and never touches Cancel,
        # Pause or Cancel all; the layout re-applies it so controls
        # added mid-run are born locked.
        app = self.read("windows/NativeApp.cs")
        self.assertNotIn("_leftScroll.Enabled", app)
        self.assertIn("private void ApplyRunningLock()", app)
        self.assertIn("ApplyRunningLock();", app.split("private void SetRunning")[1].split("private string? ValidateNumbers")[0])
        lock = app.split("private void ApplyRunningLock()")[1].split("private void SetRunning")[0]
        for spared in ["_cancel", "_pauseButton", "_cancelAllButton"]:
            self.assertIn(spared, lock)
        self.assertIn("_lockSnapshot", lock)
        layout = app.split("private void LayoutComposerCore()")[1].split("private readonly List<(Label Label, Control Field")[0]
        self.assertIn("ApplyRunningLock();", layout)

    def test_delete_all_button(self):
        # 2.0.3: a Delete all button in the Results header, next to
        # Favorites.  It previews the scope (count + folder) from the
        # backend, confirms with the stakes named and No as the
        # default, then deletes through /delete-all -- the backend
        # route that walks the folder through delete_result() itself.
        # The running guard is the shared MutationBlock, the batch
        # scrub is the single Delete's, and the outcome line reports
        # deleted and kept counts.
        app = self.read("windows/NativeApp.cs")
        self.assertIn('NativeUi.Button("Delete all", danger: true)', app)
        self.assertIn("_deleteAll.Click += async (_, _) => await DeleteAllResultsAsync();", app)
        self.assertIn("_deleteAll.SetBounds(", app)
        handler = app.split("private async Task DeleteAllResultsAsync()")[1]
        handler = handler.split("private async Task CompareAsync")[0]
        self.assertIn("MutationBlock()", handler)
        self.assertIn('"/delete-all"', handler)
        self.assertIn('["preview"] = true', handler)
        self.assertIn("NativeDelete.AllConfirmText(count, rows, folder)", handler)
        self.assertIn("MessageBoxDefaultButton.Button2", handler)
        self.assertIn("NativeDelete.AllDeletedNames(answer)", handler)
        self.assertIn("NativeDelete.AllRemovedIds(answer)", handler)
        self.assertIn("NativeDelete.ScrubBatch(_batch, n)", handler)
        self.assertIn("NativeDelete.AllOutcomeText(", handler)
        self.assertIn("Nothing to delete", handler)
        logic = self.read("windows/NativeLogic.cs")
        for name in ["AllConfirmText", "AllDeletedNames", "AllRemovedIds",
                     "AllOutcomeText"]:
            self.assertIn(name, logic)
        backend = self.read("app/wallpaper_app.py")
        self.assertIn("def delete_all_results(", backend)
        self.assertIn('"/delete-all"', backend)
        # One delete path only: Delete all goes through
        # delete_result() per file, never a second deleter.
        body = backend.split("def delete_all_results(")[1]
        body = body.split("def load_presets(")[0]
        self.assertIn("delete_result(name, entry_id", body)

    def test_viewer_wheel_zoom(self):
        # 2.0.3: the full-size viewer zooms with the mouse wheel,
        # from the full-resolution file it already loads.  The
        # canvas is its own control (the card preview stays
        # fit-only), the math is NativeViewerZoom, a fresh viewer
        # starts at fit, and the wheel is handled on the canvas so
        # it cannot scroll the Results behind the dialog.
        app = self.read("windows/NativeApp.cs")
        self.assertIn("new NativeViewerCanvas", app)
        viewer = app.split("private void ShowFullSize")[1]
        viewer = viewer.split("private sealed class DropPanel")[0]
        self.assertIn("pic.SetImage(bmp)", viewer)
        self.assertIn("OutputAsync(file)", viewer)
        dialogs = self.read("windows/NativeDialogs.cs")
        self.assertIn("class NativeViewerCanvas", dialogs)
        canvas = dialogs.split("class NativeViewerCanvas")[1]
        canvas = canvas.split("public static class NativeLimits")[0]
        self.assertIn("OnMouseWheel", canvas)
        self.assertIn("NativeViewerZoom.Wheel(Zoom, e.Delta)", canvas)
        self.assertIn("OnMouseDoubleClick", canvas)
        self.assertIn("NativeViewerZoom.Toggle(", canvas)
        self.assertIn("NativeViewerZoom.ClampPan(", canvas)
        # Reset on open: a new image starts at fit, pan zeroed.
        self.assertIn("Zoom = 1; _tx = 0; _ty = 0;", canvas)
        self.assertIn("Cursors.Hand", canvas)
        logic = self.read("windows/NativeLogic.cs")
        for name in ["NativeViewerZoom", "Wheel", "ZoomAt", "ClampPan", "Toggle"]:
            self.assertIn(name, logic)
        self.assertIn("public const double Max = 8;", logic)

    def test_trio_button(self):
        # 2.0.3: one click in the Also make area sets the trio on
        # the controls (Size = iPhone, iPad + Ultrawide ticked,
        # Mac unticked) and presses Generate -- the visible state
        # is the payload, both from the same NativePayload
        # constants, and BatchOutputs expands them to exactly the
        # three sizes.
        app = self.read("windows/NativeApp.cs")
        self.assertIn('NativeUi.Button("iPhone + iPad + Ultrawide")', app)
        self.assertIn("_trioButton.Click += async (_, _) => await GenerateTrioAsync();", app)
        self.assertIn("_trioButton.Visible = also;", app)
        self.assertIn("_trioButton.SetBounds(0, y, width, D(68))", app)
        handler = app.split("private async Task GenerateTrioAsync()")[1]
        handler = handler.split("private async Task GenerateAsync")[0]
        self.assertIn("if (_running || _generateStarting) return;", handler)
        self.assertIn("SelectKey(_output, NativePayload.TrioPrimary)", handler)
        self.assertIn("NativePayload.TrioAlsoMake.Contains(key)", handler)
        self.assertIn("await GenerateAsync(onlyFailed: false);", handler)
        logic = self.read("windows/NativeLogic.cs")
        self.assertIn('TrioPrimary = "iphone"', logic)
        self.assertIn('TrioAlsoMake = { "ipad", "ultrawide" }', logic)

    def test_placement_section(self):
        # 2.0.4: a Placement choice (Whole photo default / Large
        # subject) in the Wallpaper composer, shown only for
        # vertical sizes, its offset draggable in the drop preview,
        # and the choice carried in settings and the job body.
        app = self.read("windows/NativeApp.cs")
        logic = self.read("windows/NativeLogic.cs")
        for name in ['("whole", "Whole photo"', '("large", "Large subject"',
                     "bool PlacementApplies()", "void PlacementSection()",
                     "NativePlacement.IsVertical(SelectedKey(_output))",
                     "Image(); Sizes(); PlacementSection(); Prompt(); Options();",
                     "Placement = _placement,", "PlacementOffset = _placementOffset,",
                     "OffsetDragged", "SyncDropOverlay()",
                     "ConsumeDragMoved()"]:
            self.assertIn(name, app)
        for name in ["class NativePlacement", "LargeHeightFraction = 0.65",
                     '"placement"', '"placement_offset"',
                     'public string Placement { get; set; } = "whole";']:
            self.assertIn(name, logic)
        # The drop preview draws the window and dims the trim.
        for name in ["OverlayGeometry()", "geo.Window", "OffsetDragged?.Invoke"]:
            self.assertIn(name, app)
        docs = self.read("CHANGELOG.md")
        self.assertIn("## 2.0.4 — Large subject placement", docs)

    def test_engine_section(self):
        # 2.1.0: an Engine choice (Qwen default / FLUX Fill) in the
        # Wallpaper composer; the Model picker shows only that
        # engine's models; the engine is carried in settings and
        # the job body like any other setting.
        app = self.read("windows/NativeApp.cs")
        logic = self.read("windows/NativeLogic.cs")
        for name in ['("qwen", "Qwen", "Staged whole-scene")',
                     '("flux_fill", "FLUX Fill", "One pass, whole canvas")',
                     "void SetEngine(string key)",
                     "NativeModels.ForEngine(_models.OfType<JsonObject>(), _engine)",
                     "Engine = _engine,"]:
            self.assertIn(name, app)
        for name in ["class NativeModels", "ForEngine", "EngineOf",
                     '"engine"',
                     'public string Engine { get; set; } = "qwen";']:
            self.assertIn(name, logic)
        docs = self.read("CHANGELOG.md")
        self.assertIn("## 2.1.0 — FLUX Fill joins Wallpaper", docs)

    def test_docs(self):
        self.assertIn("# PanGen 2.2", self.read("README.md"))
        self.assertIn("## 2.0 —", self.read("CHANGELOG.md"))
        self.assertIn("AMD 1.7-beta.1", self.read("CHANGELOG.md"))
if __name__ == "__main__": unittest.main()
