using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using LiveSplit.Options;
using LiveSplit.Linux.UI.Views;

namespace LiveSplit.Linux.UI;

public partial class App : Application
{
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
        }

        base.OnFrameworkInitializationCompleted();
    }
}
