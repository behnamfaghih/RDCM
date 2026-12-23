using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace RDCM;

public partial class App : System.Windows.Application
{
    private SingleInstanceGuard? _instanceGuard;
    private IDisposable? _connectRequests;
    private IDisposable? _fatalErrors;
    private DemoWorkspace? _demo;

    protected override void OnStartup(StartupEventArgs e)
    {
        // E3: from here on, an unhandled error is logged, explained once and followed by a clean exit.
        // FatalErrorHandler uses AppLog, which has no file sink until a window opts in.
        // A demo window can only attach its own temporary diagnostic log.
        _fatalErrors = new FatalErrorHandler(ShowFatalError, ExitAfterFatalError).Attach(Dispatcher);
        base.OnStartup(e);

        // F11: --demo opens fictional data in a new temporary folder; the user's own folder is never read or written.
        switch (DemoMode.Parse(e.Args))
        {
            case DemoRequestKind.Invalid:
                ChoiceDialog.ShowMessage(null, "Demo not started", DemoMode.InvalidMessage, ChoiceDialogKind.Warning);
                Shutdown();
                return;
            case DemoRequestKind.Demo:
                StartDemo();
                return;
        }

        // A6: only "--connect <id>" is read; other arguments are ignored, as before.
        var request = ConnectHandoff.Parse(e.Args);
        var dataDirectory = DataLocation.Folder;
        var instanceName = SingleInstanceGuard.NameFor(dataDirectory);
        int sessionId;
        using (var current = Process.GetCurrentProcess()) sessionId = current.SessionId;
        var pipeName = ConnectHandoff.PipeNameFor(instanceName, sessionId);
        _instanceGuard = new SingleInstanceGuard(instanceName);
        if (!_instanceGuard.IsFirstInstance)
        {
            // The running instance opens or selects the connection; only its identifier is handed over.
            var handedOver = request.Kind == StartupRequestKind.Connect && ConnectHandoff.TrySend(pipeName, request.ProfileId);
            var activated = SingleInstanceGuard.ActivateExistingInstance(skipDemoWindows: true);
            if (request.Kind == StartupRequestKind.Invalid)
            {
                ChoiceDialog.ShowMessage(null, "Connection not opened", ConnectHandoff.MalformedMessage, ChoiceDialogKind.Warning);
            }
            else if (request.Kind == StartupRequestKind.Connect && !handedOver)
            {
                ChoiceDialog.ShowMessage(null, "Connection not opened",
                    "RDPlex is already running but didn't accept the request. Switch to it from the taskbar and open the connection from its list.",
                    ChoiceDialogKind.Information);
            }
            else if (!activated)
            {
                ChoiceDialog.ShowMessage(null, "RDPlex is already running",
                    "Another RDPlex window is open for your account. Switch to it from the taskbar; only one window can manage your connections at a time.",
                    ChoiceDialogKind.Information);
            }
            Shutdown();
            return;
        }

        // TD-12: the Store package's first start copies the installer version's folder; a failed copy changes nothing.
        if (DataLocation.IsPackaged)
        {
            var copy = DataLocation.CopyInstallerData(DataLocation.InstallerFolder, dataDirectory,
                typeof(App).Assembly.GetName().Version?.ToString(3) ?? "", DateTimeOffset.UtcNow);
            if (copy.Outcome == DataMigrationOutcome.Failed)
            {
                ChoiceDialog.ShowMessage(null, "Connections not copied", DataLocation.CopyFailedMessage, ChoiceDialogKind.Error, copy.Error);
                Shutdown(FatalErrorHandler.ExitCode);
                return;
            }
        }

        var window = new MainWindow { JumpListPublisher = new ShellJumpListPublisher() };
        _connectRequests = ConnectHandoff.Listen(pipeName, profileId =>
            window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (window.IsLoaded) window.HandleConnectRequest(profileId);
            })));
        window.Show();
        if (request.Kind == StartupRequestKind.Connect)
        {
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => window.HandleConnectRequest(request.ProfileId)));
        }
        else if (request.Kind == StartupRequestKind.Invalid)
        {
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(window.ReportMalformedConnectRequest));
        }
    }

    // No --connect listener and no jump list: the demo never exchanges requests with a normal RDCM or touches the taskbar.
    private void StartDemo()
    {
        try
        {
            _demo = DemoWorkspace.Create();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceError("Demo creation failed ({0}).", exception.GetType().Name);
            ChoiceDialog.ShowMessage(null, "Demo not started", DemoMode.CreateFailedMessage, ChoiceDialogKind.Error);
            Shutdown(FatalErrorHandler.ExitCode);
            return;
        }
        // A new folder has a new name, so a demo always runs beside a normal RDCM rather than handing off to it.
        _instanceGuard = new SingleInstanceGuard(_demo.InstanceName);
        _demo.OpenWindow().Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _connectRequests?.Dispose();
        _instanceGuard?.Dispose();
        SettlingControls.WaitForAll();
        _demo?.Dispose();
        _fatalErrors?.Dispose();
        base.OnExit(e);
    }

    private void ShowFatalError(string title, string message, string details) =>
        ChoiceDialog.ShowMessage(MainWindow, title, message, ChoiceDialogKind.Error, details);

    // The main window skips its "sessions are still active" question, then closes as usual: sessions are ended and
    // preferences saved. Application.Shutdown closes every window.
    private void ExitAfterFatalError(int exitCode)
    {
        foreach (var window in Windows.OfType<MainWindow>()) window.PrepareForFatalExit();
        Shutdown(exitCode);
    }
}
