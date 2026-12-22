using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Testumgebung.Domain.Definitions;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

/// <summary>Isolated renderer transport. The caller owns the native UI and the test run.</summary>
public sealed class WebViewOperatorHost(ContentControl surface) : IOperatorViewHost
{
    private static Task<CoreWebView2Environment>? _environment;
    private WebView2CompositionControl? _view;
    private bool _disposed;
    private bool _visibleRequested;

    public static bool RuntimeAvailable()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (Exception) { return false; }
    }

    public bool IsRuntimeAvailable => RuntimeAvailable();
    public event EventHandler<OperatorViewMessageEventArgs>? MessageReceived;
    public event EventHandler<OperatorViewFailureEventArgs>? Failed;

    private static Task<CoreWebView2Environment> EnvironmentAsync()
    {
        if (_environment is { IsFaulted: false, IsCanceled: false }) return _environment;
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Testumgebung", "WebView2");
        // One shared browser environment; each open uses a distinct InPrivate profile.
        return _environment = CoreWebView2Environment.CreateAsync(userDataFolder: directory,
            options: new CoreWebView2EnvironmentOptions("--disable-background-networking"));
    }

    public async Task OpenAsync(OperatorViewDefinition definition, CancellationToken cancellationToken = default)
    {
        surface.Dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        Close();
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsRuntimeAvailable) throw new InvalidOperationException("Microsoft Edge WebView2 Runtime fehlt.");
        // CompositionControl initializes Direct3D on Loaded, outside the awaited browser task.
        // Fail closed to the native display when WPF reports no hardware rendering tier.
        if (RenderCapability.Tier == 0)
            throw new InvalidOperationException("Keine Direct3D-Grafikbeschleunigung für HTML-Ansicht verfügbar.");
        var resources = new OperatorViewResources(definition);
        _visibleRequested = true;
        var view = CreateInputControl();
        _view = view;
        surface.Content = view;
        try
        {
            var environment = await EnvironmentAsync();
            if (!ReferenceEquals(view, _view)) return;
            cancellationToken.ThrowIfCancellationRequested();
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.ProfileName = "operator-" + Guid.NewGuid().ToString("N");
            options.IsInPrivateModeEnabled = true;
            await view.EnsureCoreWebView2Async(environment, options);
            if (!ReferenceEquals(view, _view)) return;
            cancellationToken.ThrowIfCancellationRequested();
            var core = view.CoreWebView2;
            Configure(core, environment, resources, view);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(OperatorViewBridgeScript.Source);
            if (!ReferenceEquals(view, _view)) return;
            cancellationToken.ThrowIfCancellationRequested();
            core.Navigate(resources.EntryPoint.AbsoluteUri);
            view.Visibility = _visibleRequested ? Visibility.Visible : Visibility.Hidden;
        }
        catch
        {
            if (ReferenceEquals(view, _view)) Close();
            throw;
        }
    }

    internal static WebView2CompositionControl CreateInputControl()
    {
        var control = new WebView2CompositionControl
        {
            Visibility = Visibility.Hidden,
            AllowExternalDrop = false,
            Focusable = true,
            IsTabStop = true,
        };
        ObserveClickRelease(control);
        control.GotKeyboardFocus += OnGotKeyboardFocus;
        return control;
    }

    private static void ObserveClickRelease(WebView2CompositionControl control)
    {
        // The native window can reclaim keyboard focus while WPF is still
        // completing the click. Retry once after release, never on a refresh.
        var settle = new DispatcherTimer(DispatcherPriority.Input, control.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(100),
        };
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            if (CanRecoverPointerFocus(control.IsVisible && control.IsEnabled, control.IsMouseOver,
                    Mouse.LeftButton == MouseButtonState.Released, Window.GetWindow(control)?.IsActive == true))
                EnterBrowser(control, FocusNavigationDirection.First);
        };
        control.AddHandler(UIElement.PreviewMouseDownEvent, (MouseButtonEventHandler)((_, _) => settle.Stop()), true);
        control.AddHandler(UIElement.PreviewMouseUpEvent, (MouseButtonEventHandler)((_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left) settle.Start();
        }), true);
        control.Unloaded += (_, _) => settle.Stop();
    }

    internal static bool CanRecoverPointerFocus(bool inputEnabled, bool pointerOverBrowser, bool buttonReleased, bool windowActive)
        => inputEnabled && pointerOverBrowser && buttonReleased && windowActive;

    private static void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        => FocusOnKeyboardNavigation((IKeyboardInputSink)sender, e.NewFocus, Mouse.LeftButton, Keyboard.Modifiers);

    // Keep the WPF input snapshot separate from the decision so both keyboard
    // directions and mouse interference can be tested without physical input.
    internal static void FocusOnKeyboardNavigation(IKeyboardInputSink browser, object? newFocus,
        MouseButtonState leftButton, ModifierKeys modifiers)
    {
        if (ReferenceEquals(newFocus, browser) && leftButton == MouseButtonState.Released)
            EnterBrowser(browser, (modifiers & ModifierKeys.Shift) != 0
                ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next);
    }

    // WPF's logical focus alone doesn't move focus into the composition controller.
    // The SDK's public TabInto enters the native browser; HasFocusWithin avoids
    // resetting the DOM caret or switching to the first field on later clicks.
    internal static bool EnterBrowser(IKeyboardInputSink browser, FocusNavigationDirection direction)
        => browser.HasFocusWithin() || browser.TabInto(new TraversalRequest(direction));

    private void Configure(CoreWebView2 core, CoreWebView2Environment environment,
        OperatorViewResources resources, WebView2CompositionControl view)
    {
        var settings = core.Settings;
        settings.AreDefaultContextMenusEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.AreDevToolsEnabled = Environment.GetCommandLineArgs().Contains("--development", StringComparer.Ordinal);

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            var response = resources.Respond(e.Request.Uri, e.Request.Method);
            // The WebView2 response reads the stream asynchronously; transfer ownership to it.
            e.Response = environment.CreateWebResourceResponse(response.Body, response.StatusCode,
                response.ReasonPhrase, response.Headers);
        };
        core.NavigationStarting += (_, e) => e.Cancel = !resources.IsLocal(e.Uri);
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.PermissionRequested += (_, e) =>
        {
            e.State = CoreWebView2PermissionState.Deny;
            e.SavesInProfile = false;
        };
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.WebMessageReceived += (_, e) =>
        {
            if (ReferenceEquals(view, _view) && resources.IsLocal(e.Source))
                MessageReceived?.Invoke(this, new OperatorViewMessageEventArgs(e.WebMessageAsJson));
        };
        core.ProcessFailed += (_, e) => ScheduleFailure(view, e.ProcessFailedKind.ToString());
        core.NavigationCompleted += (_, e) =>
        {
            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                ScheduleFailure(view, e.WebErrorStatus.ToString());
        };
    }

    private void ScheduleFailure(WebView2CompositionControl view, string reason)
    {
        // Avoid disposing COM objects from inside the WebView2 callback.
        _ = surface.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            if (!ReferenceEquals(view, _view)) return;
            Close();
            Failed?.Invoke(this, new OperatorViewFailureEventArgs(reason));
        }));
    }

    public void SendJson(string json)
    {
        surface.Dispatcher.VerifyAccess();
        _view?.CoreWebView2?.PostWebMessageAsJson(json);
    }

    public void SetVisible(bool visible)
    {
        surface.Dispatcher.VerifyAccess();
        _visibleRequested = visible;
        if (_view is not null) _view.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
    }

    public void Close()
    {
        surface.Dispatcher.VerifyAccess();
        var view = _view;
        _view = null;
        if (ReferenceEquals(surface.Content, view)) surface.Content = null;
        try { view?.Dispose(); }
        catch (System.Runtime.InteropServices.COMException error)
        {
            System.Diagnostics.Trace.TraceWarning($"WebView2 shutdown: {error.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Close();
        _disposed = true;
    }
}
