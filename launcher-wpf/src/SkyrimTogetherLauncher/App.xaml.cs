using System.Windows;
using System.Windows.Threading;

namespace SkyrimTogetherLauncher;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show($"Произошла ошибка: {e.Exception.Message}", "SkyrimX Coop", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
