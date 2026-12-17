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
                  "UpscaleChoiceAsync","ShowResultMenu","ShowDetail",
                  "AddProgressTile","ShowToast"]:
            self.assertIn(s, app)
        for s in ["settings","history","models","skillet","PanProgressTile","PanFavorites"]:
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
        # Every remaining select is capped, never pane-width.
        for cap in ["Math.Min(S(380), width)", "Math.Min(S(480),width)",
                    "field == _resolution ? 360"]:
            self.assertIn(cap, app)
        self.assertIn("Math.Min(S(660), width)", inst)
        self.assertNotIn("_output.SetBounds(x, y + more.Height + S(7), width", app)
        # D2: top toolbar, no sidebar; version is small subtext.
        self.assertIn("_toolbarButtons", app)
        self.assertIn("_overflowButton", app)
        self.assertIn("Saved prompts and Help & limits", app)
        self.assertNotIn("_sidebarButtons", app)
        self.assertIn("int toolbar = S(56)", app)
        # Best quality is a desktop checkbox, not a phone switch.
        self.assertIn('PanCheckBox _bestQuality', app)
        self.assertIn("class PanCheckBox", self.read("windows/Native20.cs"))
        # Task icon hover animations, honouring the switch.
        for name in ["_animTimer", 'case "wallpaper":', 'case "edit":',
                     'case "create":', 'case "upscale":', "PanMotion.Enabled"]:
            self.assertIn(name, api)
        # Best quality grouped with Generate, honest per task.
        for name in ["_generateGroup", "BestQualityApplies",
                     "On = Qwen best", "Off = Klein fast", "Off = FLUX Fill",
                     "Qwen pack missing"]:
            self.assertIn(name, app)
        self.assertNotIn("_actions.AlignRight = true", app)
    def test_installer_spec(self):
        inst = self.read("windows/Installer.cs")
        for s in ["Welcome to","1 — Where it lives","2 — Graphics card (auto-detected)",
                  "3 — Models (only what you need)","your models, history, output and settings stay",
                  "Launch ","All models","UpdateModels.Detected"]:
            self.assertIn(s, inst)
    def test_docs(self):
        self.assertIn("# PanGen 2.0", self.read("README.md"))
        self.assertIn("## 2.0 —", self.read("CHANGELOG.md"))
        self.assertIn("AMD 1.7-beta.1", self.read("CHANGELOG.md"))
if __name__ == "__main__": unittest.main()
