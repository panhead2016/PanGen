"""PanGen 2.2.4: a pure UI optimization pass.

The brief for this release (2026-12-19): "You don't have to
change anything just optimize the UI."  Nothing visual or
behavioural changes: the
results pane builds only the visible window of a History
restore up front (the layout reserves the deferred cards' grid
slots, so the pane's height and scrollbar are the full restored
length from the first frame), picture wells resample once per
size instead of once per repaint, tile hover checks coalesce
instead of running per mouse-move event, the indeterminate
stripe ticks at 4 Hz stepping four times further (same travel
speed), the results scrollbar repaints only its own strip, and
the History / Models / Settings dialogs are built on their
header buttons' first hover so the click only has to show them.
"""
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "app"))
import wallpaper_app as w  # noqa: E402


def read(rel):
    return (ROOT / rel).read_text(encoding="utf-8")


class UiOptimizationTests(unittest.TestCase):
    def test_version(self):
        self.assertEqual(w.VERSION, "2.2.13")
        self.assertIn('Version = "2.2.13"', read("windows/Logic.cs"))

    def test_restore_window_is_pure_logic(self):
        logic = read("windows/NativeLogic.cs")
        self.assertIn("RestoreWindowCards(int viewportHeight, int rowPitch, int cols)", logic)
        self.assertIn("Math.Clamp(rows * cols, 8, MaxCards)", logic)

    def test_restore_defers_past_the_window(self):
        app = read("windows/NativeApp.cs")
        self.assertIn("List<PendingRestored> _pendingRestored", app)
        self.assertIn("NativeResultCard.RestoreWindowCards(", app)
        self.assertIn("MaybeMaterializeRestored()", app)
        self.assertIn("MaterializeRestoredChunk()", app)
        # Removals still win over a deferred build.
        self.assertIn("Removals win over deferred builds (2.2.4)", app)
        # The layout reserves the deferred slots, in the layout key.
        self.assertIn("|p{pendingSlots}", app)

    def test_scroll_materialises(self):
        layout = read("windows/UiLayout.cs")
        self.assertIn("public event EventHandler? Scrolled;", layout)
        app = read("windows/NativeApp.cs")
        self.assertIn("_resultsScroll.Scrolled += ", app)
        # The panel's own repaint is its scrollbar strip only.
        self.assertIn("InvalidateBar()", layout)

    def test_picture_well_resamples_once(self):
        api = read("windows/NativeApi.cs")
        self.assertIn("private Bitmap? ScaledFor(Rectangle rect, Size well)", api)
        self.assertIn("if (!_transparent && ScaledFor(rect, ClientSize) is { } scaled)", api)
        # The direct draw still stands for transparent images.
        self.assertIn("g.DrawImage(_image, rect);", api)

    def test_hover_coalesces_not_repaints(self):
        api = read("windows/NativeApi.cs")
        self.assertIn("c.MouseMove += (_, _) => QueueHoverRefresh();", api)
        self.assertIn("private void QueueHoverRefresh()", api)
        # The H1 contract itself is untouched.
        self.assertIn("if (child.Visible) child.Invalidate();", api)
        self.assertIn("WindowFromPoint", api)

    def test_progress_stripe_throttled_same_speed(self):
        api = read("windows/NativeApi.cs")
        self.assertIn("Interval = 250", api)
        self.assertIn("Ui.Px(this, 25)", api)
        self.assertNotIn("Interval = 60", api)

    def test_dialogs_prewarm_on_hover(self):
        app = read("windows/NativeApp.cs")
        self.assertIn("PreWarmDialog(", app)
        self.assertIn("history.MouseEnter += ", app)
        self.assertIn("models.MouseEnter += ", app)
        self.assertIn("_settingsButton.MouseEnter += ", app)
        self.assertIn("private Form BuildSettingsDialog()", app)
        self.assertIn("private NativeHistoryDialog BuildHistoryDialog()", app)
        self.assertIn("private NativeModelsDialog BuildModelsDialog()", app)
        # A warm Models built around a stale download job is rebuilt.
        self.assertIn("_warmModelsJob != _downloadJob", app)


if __name__ == "__main__":
    unittest.main()
