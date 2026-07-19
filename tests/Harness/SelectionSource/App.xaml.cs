using System.Windows;

namespace SelectionSource;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var noSelection = e.Args.Contains("--no-selection", StringComparer.Ordinal);
        new MainWindow(noSelection).Show();
    }
}
