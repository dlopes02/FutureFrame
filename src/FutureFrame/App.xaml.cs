using System.Windows;
using System.Windows.Threading;
using FutureFrame.Core;
using FutureFrame.Services;

namespace FutureFrame;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Whatever happens, never leave the user with a hidden or clipped cursor.
        AppDomain.CurrentDomain.UnhandledException += (_, _) => CursorGuard.RestoreAll();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CursorGuard.RestoreAll();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        base.OnStartup(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CursorGuard.RestoreAll();
        MessageBox.Show(e.Exception.Message, Core.Localization.Get("UnexpectedErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
