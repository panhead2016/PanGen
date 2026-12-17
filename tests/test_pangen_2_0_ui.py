import pathlib, unittest
ROOT = pathlib.Path(__file__).resolve().parents[1]
class PanGen20(unittest.TestCase):
    def read(self, p): return (ROOT/p).read_text()
    def test_version(self):
        self.assertIn('Version = "2.0"', self.read("windows/Logic.cs"))
        self.assertIn('VERSION = "2.0"', self.read("app/wallpaper_app.py"))
        self.assertIn('VERSION="2.0"', self.read("windows/build.sh"))
    def test_ui_spec(self):
        app = self.read("windows/NativeApp.cs"); ui = self.read("windows/Native20.cs")
        for s in ["Best quality","Cut out a logo","Drop an image or a whole folder here",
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
        self.assertIn('PanCheckBox _bestQuality', app)
        self.assertIn("class PanCheckBox", self.read("windows/Native20.cs"))
        for name in ["BestQualityApplies", "On = Qwen best", "Off = Klein fast",
                     "Off = FLUX Fill", "Qwen pack missing", "_bestCard"]:
            self.assertIn(name, app)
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

    def test_docs(self):
        self.assertIn("# PanGen 2.0", self.read("README.md"))
        self.assertIn("## 2.0 —", self.read("CHANGELOG.md"))
        self.assertIn("AMD 1.7-beta.1", self.read("CHANGELOG.md"))
if __name__ == "__main__": unittest.main()
