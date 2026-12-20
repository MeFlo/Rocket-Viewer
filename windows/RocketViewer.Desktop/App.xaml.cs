using System.Globalization;
using System.Windows;

namespace RocketViewer;

public partial class App : Application
{
    private Mutex? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
        _instance = new Mutex(true, @"Local\RocketViewer.Windows", out bool firstInstance);
        if (!firstInstance)
        {
            MessageBox.Show("Rocket Viewer läuft bereits im Infobereich.", "Rocket Viewer");
            Shutdown();
            return;
        }

        MainWindow = new MainWindow(e.Args.Contains("--background"));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}
