"""PanGen 2.2.7: the trio on one photo, Show explanations,
the Default prompt button's honest name, an empty prompt that
stays empty, and a prompt-card pair that stays centred.

Five small left-panel changes, all asked for on 2026-12-20.
(1) The Also make section -- the "iPhone + iPad + Ultrawide"
trio button and its checkboxes -- used to show only with a
batch queue loaded, which hid it from the one-photo-at-a-time
flow it was wanted for.  It now shows for the one loaded
photo too ("ALSO MAKE FOR THIS PHOTO"), and a single Extend
run with frames ticked sends the same frames a batch photo
owes: BatchOutputs is the one list both paths read, and the
single path sends one job per frame when the list has more
than the primary on it.  (2) A Settings toggle, "Show
explanations" (on by default): off, the Technical Detail
block and the Advanced note paragraphs are not placed; every
control stays.  (3) The button that loads the built-in
default prompt into the box is labelled "Default prompt",
not "Use background prompt".
"""
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "app"))
import wallpaper_app as w  # noqa: E402


def read(rel):
    return (ROOT / rel).read_text(encoding="utf-8")


class Panel227Tests(unittest.TestCase):
    def test_version(self):
        self.assertEqual(w.VERSION, "2.2.10")
        self.assertIn('Version = "2.2.10"', read("windows/Logic.cs"))

    def test_trio_section_for_one_photo(self):
        app = read("windows/NativeApp.cs")
        self.assertIn("bool also = (_batch.Count > 0 || _input != null)", app)
        self.assertIn('"ALSO MAKE FOR EACH PHOTO" : "ALSO MAKE FOR THIS PHOTO"',
                      app)
        # The single-photo run owes the batch list's frames and
        # sends one job per frame when there is more than one.
        self.assertIn("NativePayload.BatchOutputs(routeKind,", app)
        self.assertIn("frames.Count > 1", app)
        self.assertIn(
            "output: NativePayload.BatchJobOutput(routeKind, frames[i]),", app)

    def test_show_explanations(self):
        logic = read("windows/NativeLogic.cs")
        self.assertIn("public bool? ShowExplanations { get; set; }", logic)
        app = read("windows/NativeApp.cs")
        self.assertIn("_restored?.ShowExplanations ?? true", app)
        self.assertIn("ShowExplanations = _showExplanations,", app)
        self.assertIn('new PanToggle("Show explanations")', app)
        self.assertIn("_showExplanations = showExpl.On;", app)
        self.assertEqual(
            app.count(
                "_startWithEmptyPrompt, _showExplanations, "
                "HfTokenStore.Load(_root)"),
            2)
        # Off: the Advanced notes are not placed, and the whole
        # Technical Detail block's five shows go false together.
        self.assertIn("_advancedNote.Visible = generative && _showExplanations;",
                      app)
        self.assertIn(
            "showRoute = showSize = showModel = showEditModel "
            "= showBackend = false;",
            app)
        # The prose itself is still in the tree for the on state,
        # and the Advanced controls keep their full labels.
        self.assertIn("Auto steps: Qwen wallpaper 25 a stage", app)
        self.assertIn("Lanczos resize, NOT native 7680 generation", app)
        self.assertIn('NativeUi.Button("Auto — work it out from my prompt")',
                      app)

    def test_default_prompt_button(self):
        app = read("windows/NativeApp.cs")
        self.assertIn('NativeUi.Button("Default prompt")', app)
        self.assertNotIn('"Use background prompt"', app)
        self.assertIn("_prompt.Text = NativeTasks.BackgroundPrompt;", app)

    def test_updater_scenario(self):
        updates = read("windows/tests/UpdateTests.cs")
        self.assertIn('ReleaseJson(tag: "v2.2.8"', updates)
        self.assertIn('current: "2.2.6"', updates)

    def test_empty_prompt_lasts_the_session(self):
        # panhead2016, 2026-12-20: with "Start with an empty prompt"
        # on, switching size/task refilled the box from the
        # wallpaper prefill.  The prefill's in-session call
        # sites are gated on the toggle now; the function and
        # its explicit-action sites are untouched.
        app = read("windows/NativeApp.cs")
        self.assertIn(
            '_prompt.Text = task == "wallpaper" && !_startWithEmptyPrompt',
            app)
        self.assertIn(
            'if (CurrentTask() == "wallpaper" && !_startWithEmptyPrompt)',
            app)
        self.assertEqual(
            app.count(
                "_prompt.Text = NativeTasks.PrefillWallpaperPrompt("
                "_prompt.Text);"),
            2)
        logic = read("windows/NativeLogic.cs")
        self.assertIn(
            "public static string PrefillWallpaperPrompt(string? current)",
            logic)

    def test_prompt_card_pair_keeps_its_bounds(self):
        # PanButton is AutoSize; under larger font metrics the
        # Saved/Edit pair grew downward from its placed top and
        # sat low in the card.  The pair's autosize is off; its
        # placed bounds (centred in the 96-unit card) stand.
        app = read("windows/NativeApp.cs")
        self.assertIn("_promptSaved.AutoSize = false;", app)
        self.assertIn("_promptEdit.AutoSize = false;", app)
        self.assertIn("Put(_promptCard, x, y, width, D(96));", app)
        self.assertIn(
            "_promptSaved.SetBounds(width - D(330), D(18), D(134), D(60));",
            app)
        self.assertIn(
            "_promptEdit.SetBounds(width - D(180), D(18), D(156), D(60));",
            app)


if __name__ == "__main__":
    unittest.main()
