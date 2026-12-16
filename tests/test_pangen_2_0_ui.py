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
                  "Search results","UpscaleChoiceAsync","ShowResultMenu","ShowDetail",
                  "AddProgressTile","ShowToast"]:
            self.assertIn(s, app)
        for s in ["settings","history","models","skillet","PanProgressTile","PanFavorites"]:
            self.assertIn(s, ui)
        self.assertNotIn('"Just the logo"', app)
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
