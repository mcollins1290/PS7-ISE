using System.Windows;

namespace PS7ISE;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            MessageBox.Show(ex.Exception.Message, "PowerShell 7 ISE", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        if (AppInfo.IsPortable) Updater.CleanUpOldPortableExe();
        Theme.Apply(Settings.Load().Theme);
        new MainWindow(e.Args).Show();
    }
}
