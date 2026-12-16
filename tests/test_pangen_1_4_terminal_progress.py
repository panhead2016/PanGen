"""PanGen 1.4: a failed generation's progress stops (no GPU claim).

The 1.3 bug: workers set status="error" but left the running progress
snapshot untouched, and the window rendered that snapshot unchanged --
an indeterminate stripe (upscale, background removal, a job that
failed before its first sampler plan) kept its animation timer
forever, and a sampler bar kept promising an ETA.
"""
import sys
import time
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
import wallpaper_app as w  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]


class TerminalProgressTests(unittest.TestCase):
    def setUp(self):
        self.job = "test14"
        w.JOBS[self.job] = {"status": "running", "message": "Working",
                            "results": []}
        self.addCleanup(w.JOBS.pop, self.job, None)

    def _running_snapshot(self, indeterminate=True, eta=51):
        w._set_job(self.job, progress={
            "phase": "upscaling", "percent": None if indeterminate else 42.5,
            "indeterminate": indeterminate, "eta_seconds": eta,
            "started_at": time.time() - 45, "elapsed_seconds": 3})

    def test_error_freezes_the_snapshot(self):
        self._running_snapshot()
        w._set_job(self.job, status="error", message="ComfyUI said no.")
        job = w.JOBS[self.job]
        self.assertEqual((job["status"], job["message"]),
                         ("error", "ComfyUI said no."))
        self.assertFalse(job["progress"]["indeterminate"])
        self.assertIsNone(job["progress"]["eta_seconds"])
        # Elapsed at the moment it ended, not its last step.
        self.assertGreaterEqual(job["progress"]["elapsed_seconds"], 44)

    def test_cancelled_and_done_are_terminal_too(self):
        self._running_snapshot(indeterminate=False)
        w._set_job(self.job, status="cancelled", message="Cancelled.")
        self.assertFalse(w.JOBS[self.job]["progress"]["indeterminate"])
        self.assertIsNone(w.JOBS[self.job]["progress"]["eta_seconds"])
        self.assertEqual(w.JOBS[self.job]["progress"]["percent"], 42.5)
        w.JOBS[self.job] = {"status": "running", "results": []}
        tracker = w.ProgressTracker(self.job)
        tracker.update("Working", {"indeterminate": True, "phase": "upscaling"})
        tracker.finish("Done.")
        w._set_job(self.job, status="done")
        progress = w.JOBS[self.job]["progress"]
        self.assertEqual((progress["percent"], progress["eta_seconds"],
                          progress["indeterminate"]), (100.0, 0, False))

    def test_late_updates_never_resurrect_a_terminal_job(self):
        self._running_snapshot()
        w._set_job(self.job, status="error", message="Boom.")
        w._set_job(self.job, message="Cancelling...",
                   progress={"indeterminate": True, "eta_seconds": 9})
        w._set_job(self.job, status="running")
        job = w.JOBS[self.job]
        self.assertEqual((job["status"], job["message"]), ("error", "Boom."))
        self.assertFalse(job["progress"]["indeterminate"])

    def test_running_progress_is_untouched(self):
        self._running_snapshot()
        self.assertTrue(w.JOBS[self.job]["progress"]["indeterminate"])
        self.assertEqual(w.JOBS[self.job]["progress"]["eta_seconds"], 51)

    def test_model_download_elapsed_stops_when_it_ends(self):
        w.MODEL_DOWNLOADS["dl14"] = {
            "status": "error", "started_at": time.time() - 600,
            "finished_at": time.time() - 540,
            "files": [{"bytes_done": 5, "bytes_total": 10}]}
        self.addCleanup(w.MODEL_DOWNLOADS.pop, "dl14", None)
        snap = w._model_job_snapshot("dl14")
        self.assertEqual(snap["elapsed_seconds"], 60)
        self.assertEqual(snap["percent"], 50.0)

    def test_version_and_native_terminal_rendering(self):
        self.assertEqual(w.VERSION, "1.7-beta.1")
        app = (ROOT / "windows/NativeApp.cs").read_text()
        logic = (ROOT / "windows/NativeLogic.cs").read_text()
        panels = (ROOT / "windows/NativePanels.cs").read_text()
        self.assertIn('Version = "1.7-beta.1"', (ROOT / "windows/Logic.cs").read_text())
        self.assertIn("1.7.0.0", (ROOT / "windows/LocalGenerator.csproj").read_text())
        # Gate, synthetic terminal endings, download stripe only running.
        self.assertIn("_jobGate.Begin()", app)
        self.assertIn('RenderTerminal("error", e.Message, last)', app)
        self.assertIn('RenderTerminal("stopped", stopped, last)', app)
        self.assertIn("!terminal && (indeterminate || percent == null)", logic)
        self.assertIn('downloadStatus == "running"', panels)
        notes = (ROOT / "CHANGELOG.md").read_text()
        self.assertIn("## 1.4", notes)
        self.assertNotIn("Dal"+"ton", notes)


if __name__ == "__main__":
    unittest.main()
