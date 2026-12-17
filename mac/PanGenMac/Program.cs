using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace PanGenMac;

public sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;

            // Development QA only: render the real UI to a PNG and exit.
            // On the build VM this is a Linux render of the same Avalonia UI;
            // macOS chrome, fonts, menus and dialogs will differ.
            var shot = Environment.GetEnvironmentVariable("PANGEN_QA_SHOT");
            if (!string.IsNullOrWhiteSpace(shot))
            {
                if (int.TryParse(Environment.GetEnvironmentVariable("PANGEN_QA_W"), out var qw)) window.Width = qw;
                if (int.TryParse(Environment.GetEnvironmentVariable("PANGEN_QA_H"), out var qh)) window.Height = qh;
                if (int.TryParse(Environment.GetEnvironmentVariable("PANGEN_QA_TAB"), out var tab))
                    window.SelectTab(tab);
                if (int.TryParse(Environment.GetEnvironmentVariable("PANGEN_QA_TASK"), out var task))
                    window.SelectTask(task);
                if (Environment.GetEnvironmentVariable("PANGEN_QA_INSPECT") == "1")
                    window.QaInspectFirst();
                window.Show();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    var size = new PixelSize((int)window.Width, (int)window.Height);
                    using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
                    bitmap.Render(window);
                    bitmap.Save(shot);
                    desktop.Shutdown();
                };
                timer.Start();
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}

public static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace()
            .StartWithClassicDesktopLifetime(args);
}
