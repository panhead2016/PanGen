using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalGenerator;

// One binary, three jobs, decided by filename / argument (Logic.ModeFor):
//   "PanGen.exe"             the program launcher
//   "PanGen-Setup-1.7-beta.1.exe"   the GUI installer  (or --install)
//   --update "<folder>"      Setup's update mode: that install only,
//                            program only, then PanGen reopens
//   --uninstall              the uninstaller
// Setup copies itself into the install folder as "PanGen.exe",
// so the installed program and the installer can never drift apart.
internal static class Program
{
    private static void LogFatal(string where, object? error)
    {
        try
        {
            new FileLog(Paths.ExeDir, "pangen.log").Write(
                $"FATAL ({where}, {Logic.DisplayName}): {error}");
        }
        catch { /* logging a crash must never become a second crash */ }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // Every unhandled road lands in logs\pangen.log: a WinForms
        // handler, a background task nobody awaited, or the runtime
        // itself.  The window is not kept alive in a guessed state;
        // the log is what makes the next fix possible.
        Application.ThreadException += (_, e) =>
        {
            LogFatal("window", e.Exception);
            MessageBox.Show(
                "PanGen hit an unexpected problem and wrote it to logs\\pangen.log.\n\n"
                + e.Exception.Message,
                Logic.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.Exit(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogFatal("runtime", e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogFatal("background task", e.Exception);
            e.SetObserved();
        };
        try
        {
            switch (Logic.ModeFor(Paths.ExePath, args))
            {
                case RunMode.Installer:
                {
                    // One Setup at a time: two installers writing the
                    // same folder and racing the same downloads is a
                    // corruption story, not a convenience.
                    using var setup = new Mutex(initiallyOwned: false,
                        @"Local\PanGenSetup");
                    bool owned;
                    try { owned = setup.WaitOne(0); }
                    catch (AbandonedMutexException) { owned = true; }
                    if (!owned)
                    {
                        MessageBox.Show(
                            "PanGen Setup is already open. Finish or close that "
                            + "window first — your models, output and app-data are kept.",
                            Logic.DisplayName + " Setup",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return 0;
                    }
                    try
                    {
                        // One Setup mutex for both shapes, and it is
                        // not the app's single-instance mutex: the
                        // closing PanGen, this Setup and the relaunched
                        // PanGen can never block one another.
                        Application.Run(UpdateRequest.Parse(args) is { } update
                            ? new UpdateSetupForm(update)
                            : new InstallerForm());
                    }
                    finally { try { setup.ReleaseMutex(); } catch { } }
                    return 0;
                }
                case RunMode.Uninstaller: Application.Run(new UninstallerForm()); return 0;
                default: return Launcher.Run();
            }
        }
        catch (Exception e)
        {
            LogFatal("startup", e);
            MessageBox.Show(e.Message, Logic.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
