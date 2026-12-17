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
        for s in ["PanProgressTile","PanFavorites","VioletOutline"]:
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
        for name in ["3823", "2128", "D(132)", "D(900)", "D(62)", "D(828)",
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
    def test_docs(self):
        self.assertIn("# PanGen 2.0", self.read("README.md"))
        self.assertIn("## 2.0 —", self.read("CHANGELOG.md"))
        self.assertIn("AMD 1.7-beta.1", self.read("CHANGELOG.md"))
if __name__ == "__main__": unittest.main()
