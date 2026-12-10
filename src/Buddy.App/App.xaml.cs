using System.Windows;
using System.Windows.Threading;
using Buddy.App.Interop;
using Buddy.Core.Common;

namespace Buddy.App;

public partial class App : Application
{
    private SingleInstance? _single;
    private AppHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new SingleInstance("BuddyBot");
        if (!_single.IsFirst)
        {
            _single.SignalFirstInstance();
            Shutdown();
            return;
        }
        DispatcherUnhandledException += OnUnhandled;
        _host = new AppHost(e.Args);
        _host.Start();
        _single.ListenForActivation(() =>
        {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() => _host?.ShowPet());
        });
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true; // keep the companion alive; the error is logged
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }
}
