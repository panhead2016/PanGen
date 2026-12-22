"""PanGen 2.2.6: the Edit > Paint an area overlap.

panhead2016's screenshot (2026-12-20): Edit tab, Paint an area, an
area painted -- and the Wallpaper engine tiles (Qwen, FLUX Fill,
FLUX.2 Klein 9B, Krea 2, Full-frame, Ideogram 4.6, MOSS
AnyPaint) painted over the panel's OPTIONS fields and the
Generate button, the hint text showing through garbled between
the tiles.

The cause is in the left panel's layout pass
(LayoutComposerCore in windows/NativeApp.cs): the pass places
controls with a cursor and, at the end, hides every control it
did not place -- but only for the controls in its taskControls
sweep list.  The engine label and tiles are placed only by the
Wallpaper branch and were not in the list, so on every other
task they kept the Wallpaper pass's bounds and visibility and
painted over whatever the current task laid out in that band.
The image row's buttons (Pick photos / Choose folder / Paste
image / Clear image) were missing the same way: Image() places
them, Create never calls Image().

The fix completes the list.  The C# suite
(PaintOverlap226Tests) pins the class invariant against the
shipped source in both directions; these checks pin the same
members from here, the release's version, and the mocked
updater scenario.
"""
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "app"))
import wallpaper_app as w  # noqa: E402


def read(rel):
    return (ROOT / rel).read_text(encoding="utf-8")


class PaintOverlap226Tests(unittest.TestCase):
    def test_version(self):
        self.assertEqual(w.VERSION, "2.2.11")
        self.assertIn('Version = "2.2.11"', read("windows/Logic.cs"))

    def test_defect_class_members_are_swept(self):
        app = read("windows/NativeApp.cs")
        sweep = app[app.index("var taskControls"):app.index("_actionLabel.Visible = false;")]
        for name in ("_engineLabel", "_engineButtons", "_pickButton",
                     "_folderButton", "_pasteButton", "_clearInput"):
            self.assertIn(name, sweep, name)
        # The sweep itself is intact: what a pass did not place,
        # it hides.
        self.assertIn("if (!placed.Contains(c)", app)

    def test_updater_scenario(self):
        updates = read("windows/tests/UpdateTests.cs")
        self.assertIn('ReleaseJson(tag: "v2.2.6"', updates)
        self.assertIn('current: "2.2.5"', updates)


if __name__ == "__main__":
    unittest.main()
