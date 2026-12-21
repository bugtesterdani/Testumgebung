/**
 * @file
 * @brief Initialisiert die WPF-Anwendung und verbindet Plattformdienste mit den unabhängigen Fachmodulen.
 */

using System.Windows;
using System.Windows.Threading;

namespace Testumgebung.Desktop;

public partial class App : Application
{
    internal static Func<Task<IReadOnlyList<string>>>? EmergencySafeState;
    // The UI fixture supplies consent without touching a real user receipt.
    internal Func<bool> LicenseTermsConsent { get; set; } = ThirdPartyTerms.Accept;

    protected override void OnStartup(StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (!LicenseTermsConsent()) { Shutdown(); return; }
        base.OnStartup(e);
        new Thread(() =>
        {
            try
            {
                var setup = new Testumgebung.Persistence.Stations.StationSetupStore(Testumgebung.Persistence.Stations.StationSetupStore.DefaultPath).Load();
                Testumgebung.Persistence.Results.RunTraceFiles.Cleanup(Testumgebung.Persistence.Results.RunTraceFiles.DefaultDirectory,
                    setup?.Diagnose?.Ablaufaufzeichnung ?? new());
                Testumgebung.Persistence.Results.RunTraceFiles.Cleanup(Testumgebung.Persistence.Results.RunTraceFiles.DiagnosisDirectory,
                    setup?.Diagnose?.Ablaufaufzeichnung ?? new());
            }
            catch (Exception) { /* Diagnose darf den Start nicht verhindern. */ }
        }) { IsBackground = true, Name = "Ablaufaufzeichnung aufräumen" }.Start();
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandled;
        TaskScheduler.UnobservedTaskException += OnUnobservedTask;
        SessionEnding += OnSessionEnding;
        // OPC-UA-Meldeweg über den OPC-Foundation-Stack (nur in der Windows-Anwendung verfügbar)
        Testumgebung.Presentation.Settings.ResultServices.OpcUaFactory = options => new OpcUaNotifier(options);
        // Realer OPC-UA-Client für Geräte vom Typ „OPC UA“ (Lesen/Schreiben/Methoden/Abonnements)
        Testumgebung.Instruments.Communication.OpcUaDevice.ClientFactory = (resource, options) => new OpcUaClient(resource, options);
        var htmlRuntimeAvailable = Views.WebViewOperatorHost.RuntimeAvailable();
        Testumgebung.Presentation.ViewModels.OperatorViewRuntime.IsAvailable = () => htmlRuntimeAvailable;
        Testumgebung.Presentation.ViewModels.OperatorViewRuntime.StationRefusal = Licensing.OperatorRdpLicense.Current.Refusal;
        Testumgebung.Presentation.ViewModels.OperatorViewRuntime.GraphicsRefusal = Licensing.OperatorRdpLicense.GraphicsRefusal;
        Testumgebung.Presentation.ViewModels.OperatorViewRuntime.MayIntroduceHtmlDuringRun = Licensing.OperatorRdpLicense.IsConsoleSession;
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        ShutdownMode = ShutdownMode.OnLastWindowClose;
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs eventArgs)
    {
        FaultLog.Queue(eventArgs.Exception);
        eventArgs.Handled = true;
        // Nach einem unbekannten UI-Fehler keinen weiteren Prüfablauf mehr zulassen.
        if (Current.MainWindow is MainWindow window) window.CloseAfterFault();
        else Current.Shutdown(-1);
        // No modal dialog: it could indefinitely postpone the bounded shutdown.
    }

    private static void OnDomainUnhandled(object sender, UnhandledExceptionEventArgs args)
        => Testumgebung.Presentation.RuntimeShutdown.Emergency(SafeStateForEmergency,
            error => FaultLog.Write(error), NormalizeException(args.ExceptionObject));

    private static Exception NormalizeException(object cause)
        => cause as Exception ?? new Exception(Convert.ToString(cause, System.Globalization.CultureInfo.InvariantCulture));

    private static Task<IReadOnlyList<string>> SafeStateForEmergency()
    {
        var callback = Volatile.Read(ref EmergencySafeState);
        return callback is null ? Task.FromResult<IReadOnlyList<string>>([]) : callback();
    }

    private static void OnUnobservedTask(object? sender, UnobservedTaskExceptionEventArgs args)
    {
        try { FaultLog.Queue(args.Exception); }
        catch { /* Protokollfehler darf die Anwendung nicht beenden. */ }
        finally { args.SetObserved(); }
    }

    private static void OnSessionEnding(object sender, SessionEndingCancelEventArgs args)
    {
        if (Current.MainWindow is MainWindow window) window.EndSession();
        else Testumgebung.Presentation.RuntimeShutdown.Emergency(
            SafeStateForEmergency, error => FaultLog.Write(error));
        args.Cancel = false;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandled;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTask;
        SessionEnding -= OnSessionEnding;
        DispatcherUnhandledException -= OnUnhandled;
        EmergencySafeState = null;
        base.OnExit(e);
    }
}
