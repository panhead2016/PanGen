"""PanGen 2.2.5: the renumber crossover fix.

The December renumber's accepted cost was the updater staying
silent for old-line installs -- one manual install would cross
over.  But the Setup's own downgrade guard compared versions
numerically, so a folder installed as 2.7.2 read as NEWER than
the new-line Setup and the verdict refused it: the manual
crossover install itself was blocked, on a button that still
painted live, with the reason in a note scrolled out of view.

2.2.5 makes every installed/running-version comparison
renumber-aware (PanVersionRenumber, applied in the Setup
verdict, the updater's check and its prompt rule), greys the
installer's disabled Install button, and repeats a refusal in
a label docked above the footer buttons.  The logic itself is
pinned by the C# suites (InstallDetectionTests, UpdateTests);
these pins hold the wiring.
"""
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def read(rel):
    return (ROOT / rel).read_text(encoding="utf-8")


class RenumberFix225Tests(unittest.TestCase):
    def test_mapping_covers_the_published_renumber(self):
        logic = read("windows/UpdateLogic.cs")
        for old, new in [("2.2.0", "2.1.0"), ("2.3.0", "2.1.0"),
                         ("2.4.0", "2.1.0"), ("2.5.0", "2.1.0"),
                         ("2.6.0", "2.1.0"), ("2.4.1", "2.1.1"),
                         ("2.6.1", "2.1.2"), ("2.7.0", "2.2.0"),
                         ("2.7.1", "2.2.1"), ("2.7.2", "2.2.2")]:
            self.assertIn(f'(V("{old}"), V("{new}"))', logic)

    def test_both_compares_translate(self):
        logic = read("windows/UpdateLogic.cs")
        self.assertIn("running = PanVersionRenumber.ToCurrentLine(running);",
                      logic)
        self.assertIn("current = PanVersionRenumber.ToCurrentLine(current);",
                      logic)
        detection = read("windows/InstallDetection.cs")
        self.assertIn("PanVersionRenumber.ToCurrentLine(installed)", detection)
        self.assertIn("counted > setup", detection)

    def test_installer_greys_and_surfaces_refusal(self):
        installer = read("windows/Installer.cs")
        self.assertIn("GrayWhenDisabled = true", installer)
        self.assertIn("_refusalNote", installer)
        self.assertIn("Controls.Add(_refusalNote); Controls.Add(bottom);",
                      installer)
        native20 = read("windows/Native20.cs")
        self.assertIn("public bool GrayWhenDisabled;", native20)
        self.assertIn("!Enabled && GrayWhenDisabled", native20)
        # The main window's Generate does not opt in: its approved
        # disabled look is untouched by the installer fix.
        app = read("windows/NativeApp.cs")
        self.assertNotIn("GrayWhenDisabled", app)

    def test_regression_checks_pinned_in_csharp(self):
        detection = read("windows/tests/InstallDetectionTests.cs")
        self.assertIn('InstallDetection.Verdict("2.2.5", "2.7.2"', detection)
        self.assertIn('InstallDetection.Verdict("2.2.5", "2.2.6"', detection)
        updates = read("windows/tests/UpdateTests.cs")
        self.assertIn('current: "2.7.2"', updates)
        self.assertIn("IS offered 2.2.3", updates)


if __name__ == "__main__":
    unittest.main()
