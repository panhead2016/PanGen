"""PanGen 1.5: the GitHub updater's backend-visible contract.

The updater itself is native (windows/UpdateLogic.cs, tested for real
in windows/tests/UpdateTests.cs against an in-process fake GitHub).
The backend changed only its version, so this pins that, the honest
notes, and the two rules a Python-side edit could quietly break:
no update server backdoor, and no generation change hiding in 1.5.
"""
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
import wallpaper_app as w  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]


class UpdaterReleaseTests(unittest.TestCase):
    def test_version_everywhere(self):
        self.assertEqual(w.VERSION, "1.7-beta.1")
        self.assertIn('Version = "1.7-beta.1"',
                      (ROOT / "windows/Logic.cs").read_text())
        csproj = (ROOT / "windows/LocalGenerator.csproj").read_text()
        self.assertIn("1.7.0.0", csproj)
        self.assertIn('VERSION="1.7-beta.1"', (ROOT / "windows/build.sh").read_text())
        self.assertTrue((ROOT / "README.md").read_text().startswith("# PanGen 1.7-beta.1"))

    def test_notes_are_honest_about_1_4_and_smart_screen(self):
        notes = (ROOT / "CHANGELOG.md").read_text()
        self.assertIn("## 1.5 — PanGen checks GitHub itself", notes)
        self.assertIn("1.4 will not pop up for 1.5", notes)
        self.assertIn("SmartScreen", notes)
        self.assertIn("no telemetry", notes)
        self.assertNotIn("Dal"+"ton", notes)

    def test_hardcoded_public_repo_and_no_backdoor(self):
        logic = (ROOT / "windows/UpdateLogic.cs").read_text()
        self.assertIn('Repo = "panhead2016/PanGen"', logic)
        self.assertIn("api.github.com/repos/", logic)
        self.assertNotIn("GetEnvironmentVariable", logic)
        self.assertNotIn("Authorization", logic)
        # The backend never learned about updates at all.
        backend = (ROOT / "app/wallpaper_app.py").read_text()
        self.assertNotIn("api.github.com/repos/panhead2016", backend)

    def test_update_mode_keeps_the_install(self):
        installer = (ROOT / "windows/Installer.cs").read_text()
        self.assertIn("class UpdateSetupForm", installer)
        self.assertIn("left exactly as they are", installer)
        self.assertIn("install.json, ComfyUI, models, downloads", installer)


if __name__ == "__main__":
    unittest.main()
