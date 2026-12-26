using System.IO;
using System.Windows;

namespace WindowsDock;

public partial class App : Application
{
    private Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        _singleInstance = new Mutex(true, @"Local\WindowsDock.SingleInstance", out bool created);
        if (!created)
        {
            Shutdown();
            return;
        }

        // Keep the dock alive on unexpected errors; record them for debugging.
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                Directory.CreateDirectory(DockConfig.Directory);
                File.AppendAllText(Path.Combine(DockConfig.Directory, "error.log"),
                    $"[{DateTime.Now:u}] {args.Exception}{Environment.NewLine}");
            }
            catch { /* nothing more we can do */ }
            args.Handled = true;
        };

        base.OnStartup(e);
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
