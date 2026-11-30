using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using LiveSplit.Options;
using LiveSplit.Linux.UI.Views;
using System.Runtime.InteropServices;

namespace LiveSplit.Linux.UI;

public partial class App : Application
{
    private PosixSignalRegistration _sigterm;
    private volatile bool _closeRequested;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Never let an exception thrown from a UI event handler (menu click, dialog, etc.) take the whole timer down.
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Error(e.Exception);
            e.Handled = true;
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new TimerWindow(
                Program.InitialSplitsPath,
                Program.InitialLayoutPath,
                Program.InitialAutoSplitterPath);

            // SIGTERM (a launcher closing LiveSplit, as HLSR does before it starts it for another game) closes the window
            // as its close button does, so unsaved splits are asked about - as taskkill without /F does on Windows. A
            // second SIGTERM, or one before the window exists, ends the process as by default.
            _sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                if (_closeRequested || desktop.MainWindow == null)
                    return;
                _closeRequested = true;
                context.Cancel = true;
                Dispatcher.UIThread.Post(() => desktop.MainWindow?.Close());
            });
        }

        base.OnFrameworkInitializationCompleted();
    }
}
