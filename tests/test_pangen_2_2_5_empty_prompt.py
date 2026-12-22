"""PanGen 2.2.5: Start with an empty prompt, and an honest name
for an empty prompt box.

Two small changes, both about the prompt box at launch.  (1) A
Settings toggle, "Start with an empty prompt": on, the restored
session's words are not loaded and the box opens empty -- the
open, drop a photo, Generate flow no longer starts with
deleting yesterday's prompt.  Off (the default), the restore is
exactly what it always was.  Launch only: a History rerun still
lands its own prompt in the box.  (2) The prompt card no longer
calls an empty box "No prompt yet": on Wallpaper with
auto-describe on it says the captioner will write the prompt,
and anything else is plainly "Empty".  Toggling auto-describe
in Settings re-lays the card out behind the dialog, so the name
follows the choice.
"""
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "app"))
import wallpaper_app as w  # noqa: E402


def read(rel):
    return (ROOT / rel).read_text(encoding="utf-8")


class EmptyPrompt225Tests(unittest.TestCase):
    def test_version(self):
        self.assertEqual(w.VERSION, "2.2.12")
        self.assertIn('Version = "2.2.12"', read("windows/Logic.cs"))

    def test_toggle_lives_in_ui_state(self):
        logic = read("windows/NativeLogic.cs")
        self.assertIn("public bool? StartWithEmptyPrompt { get; set; }", logic)
        app = read("windows/NativeApp.cs")
        self.assertIn("_restored?.StartWithEmptyPrompt ?? false", app)
        self.assertIn("StartWithEmptyPrompt = _startWithEmptyPrompt,", app)

    def test_settings_toggle(self):
        app = read("windows/NativeApp.cs")
        self.assertIn('new PanToggle("Start with an empty prompt")', app)
        self.assertIn("_startWithEmptyPrompt = emptyPrompt.On;", app)
        # The warm-Settings state records it too, in both places
        # that build the tuple (ShowSettings and the builder).
        self.assertEqual(
            app.count("_startWithEmptyPrompt, _showExplanations, HfTokenStore.Load(_root)"), 2)

    def test_launch_restore_honours_toggle(self):
        app = read("windows/NativeApp.cs")
        # The closed session's words are not loaded into the slots.
        self.assertIn("if (_restored != null && !_startWithEmptyPrompt)", app)
        # And the box itself is blanked after the restore ran.
        self.assertIn("if (_startWithEmptyPrompt)", app)
        # History rerun is untouched: it still sets the box directly.
        self.assertIn("if (prompt != null) _prompt.Text = prompt;", app)

    def test_empty_box_name(self):
        logic = read("windows/NativeLogic.cs")
        self.assertIn("EmptyPromptName(bool autoDescribeApplies)", logic)
        self.assertIn('"Empty — auto-describe will write the prompt"', logic)
        app = read("windows/NativeApp.cs")
        self.assertIn(
            'NativeTasks.EmptyPromptName(task == "wallpaper" && _autoDescribe)',
            app)
        self.assertNotIn('"No prompt yet"', app)
        # The card re-lays out when Settings closes, so the name
        # follows an auto-describe change made in the dialog.
        self.assertIn("using (d) d.ShowDialog(this);\n        // The prompt card",
                      app)

    def test_updater_scenario(self):
        updates = read("windows/tests/UpdateTests.cs")
        self.assertIn('ReleaseJson(tag: "v2.2.5"', updates)
        self.assertIn('current: "2.2.4"', updates)


if __name__ == "__main__":
    unittest.main()
