using System.Windows;
using System.Windows.Threading;
using FlowiseTrace.App.Infrastructure;
using FlowiseTrace.App.ViewModels;
using FlowiseTrace.App.Views;

namespace FlowiseTrace.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) => args.SetObserved();

        ThemeManager.Initialize(this);
        var window = new MainWindow(new MainViewModel(AppServices.Create()));
        MainWindow = window;
        window.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // No stack traces or exception text in the UI; nothing is logged to disk.
        e.Handled = true;
        PromptWindow.Inform(MainWindow, "Unexpected error", $"The action could not be completed ({e.Exception.GetType().Name}).");
    }
}
