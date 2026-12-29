using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Testumgebung.Domain.Definitions;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

/// <summary>Optional program view over the native station layout. The native view remains the fallback.</summary>
public sealed class HtmlOperatorOverlay : DockPanel
{
    private ContentControl _surface = new();
    private sealed class Renderer(ContentControl surface, IOperatorViewHost host, HtmlOperatorBridge bridge)
    {
        public ContentControl Surface { get; } = surface;
        public IOperatorViewHost Host { get; } = host;
        public HtmlOperatorBridge Bridge { get; } = bridge;
        public bool Failed { get; set; }
    }
    private readonly Dictionary<string, Renderer> _renderers = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _updates = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private string? _activeId;
    private readonly Grid _body = new();
    private readonly DockPanel _bar = new() { Margin = new Thickness(0, 0, 0, 4) };
    private readonly Func<FrameworkElement> _createPrompt;
    private readonly Func<FrameworkElement> _createSafety;
    private FrameworkElement? _prompt;
    private HtmlOperatorInformationPanel? _information;
    private FrameworkElement? _safety;
    private bool _safetyOnly;
    private readonly HashSet<OperatorContentViewModel> _observedContents = [];
    private readonly Func<ContentControl, IOperatorViewHost> _createHost;
    private readonly TextBlock _failure = new() { Text = "HTML-Ansicht nicht verfügbar", VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _reload = new() { Content = "Ansicht neu laden", Margin = new Thickness(8, 0, 0, 0) };
    private UIElement? _parent;
    private StationViewModel? _station;
    private OperatorViewDefinition? _definition;


    public HtmlOperatorOverlay() : this(surface => new WebViewOperatorHost(surface)) { }

    public HtmlOperatorOverlay(Func<ContentControl, IOperatorViewHost> createHost,
        Func<FrameworkElement>? createPrompt = null, Func<FrameworkElement>? createSafety = null)
    {
        _createHost = createHost ?? throw new ArgumentNullException(nameof(createHost));
        _createPrompt = createPrompt ?? (() => new HtmlOperatorPromptPanel());
        _createSafety = createSafety ?? (() => new StartupSafetyPanel());
        Visibility = Visibility.Collapsed;
        var bar = _bar;
        bar.SetResourceReference(Panel.BackgroundProperty, SystemColors.ControlBrushKey);
        var abort = new Button { Content = "Werkerabbruch", Padding = new Thickness(12, 4, 12, 4) };
        abort.SetBinding(Button.CommandProperty, new Binding(nameof(StationViewModel.AbortCommand)));
        SetDock(abort, Dock.Right);
        bar.Children.Add(abort);
        SetDock(_reload, Dock.Right);
        bar.Children.Add(_reload);
        var state = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 4, 8, 4) };
        var name = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 16, 0) };
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(StationViewModel.Name)));
        var status = new TextBlock { Margin = new Thickness(0, 0, 16, 0) };
        status.SetBinding(TextBlock.TextProperty, new Binding(nameof(StationViewModel.StatusText)));
        state.Children.Add(name);
        state.Children.Add(status);
        state.Children.Add(new RunTraceStatusPanel { Margin = new Thickness(0, 0, 12, 0) });
        state.Children.Add(_failure);
        bar.Children.Add(state);
        SetDock(bar, Dock.Top);
        Children.Add(bar);
        Children.Add(_body);
        _reload.Click += (_, _) => { if (_activeId is not null) RemoveRenderer(_activeId); Refresh(); };
        _updates.Tick += (_, _) => PublishRenderers();
        Loaded += (_, _) =>
        {
            _parent = VisualTreeHelper.GetParent(this) as UIElement;
            if (_parent is not null) _parent.IsVisibleChanged += ParentVisibilityChanged;
            Attach(DataContext as StationViewModel);
        };
        Unloaded += (_, _) =>
        {
            if (_parent is not null) _parent.IsVisibleChanged -= ParentVisibilityChanged;
            _parent = null;
            Attach(null);
        };
        DataContextChanged += (_, e) => { if (IsLoaded) Attach(e.NewValue as StationViewModel); };
        AddHandler(Keyboard.PreviewKeyDownEvent, (KeyEventHandler)OnPreviewKeyDown, true);
    }

    private void ParentVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => Refresh();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.IsRepeat || !_surface.IsEnabled || !IsRendererKey(e) ||
            _station is not { CanAbort: true } station) return;
        e.Handled = true; // prevent the parent WPF EscapeAbortBehavior from also aborting
        station.RequestAbort();
    }

    private bool IsRendererKey(KeyEventArgs e)
        => _surface.IsKeyboardFocusWithin
            || _surface.Content is IKeyboardInputSink sink && sink.HasFocusWithin()
            || e.OriginalSource is Visual source && _surface.IsAncestorOf(source);

    private void Attach(StationViewModel? station)
    {
        if (ReferenceEquals(_station, station)) return;
        if (_station is not null)
        {
            _station.PropertyChanged -= StationChanged;
            _station.Contents.CollectionChanged -= ContentsChanged;
        }
        ObserveContents([]);
        CloseHost();
        _station = station;
        _definition = null;
        _safetyOnly = false;
        if (station is not null)
        {
            station.PropertyChanged += StationChanged;
            station.Contents.CollectionChanged += ContentsChanged;
            ObserveContents(station.Contents);
        }
        Refresh();
    }

    private void ContentsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        ObserveContents(_station?.Contents ?? []);
        Refresh();
    }

    private void ObserveContents(IEnumerable<OperatorContentViewModel> contents)
    {
        var current = contents.ToHashSet();
        foreach (var old in _observedContents.Except(current).ToArray())
        {
            old.PropertyChanged -= ContentChanged;
            _observedContents.Remove(old);
        }
        foreach (var added in current.Except(_observedContents))
        {
            added.PropertyChanged += ContentChanged;
            _observedContents.Add(added);
        }
    }

    private void ContentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OperatorContentViewModel.IsAwaiting)) Refresh();
    }
    private void StationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StationViewModel.CurrentHtmlOperatorDisplay) or nameof(StationViewModel.IsRunning)
            or nameof(StationViewModel.StartupBlocked) or nameof(StationViewModel.EmergencyBlocked)
            or nameof(StationViewModel.IsAborting) or nameof(StationViewModel.ActiveContent))
            Refresh();
    }

    private void Refresh()
    {
        var station = _station;
        if (station is null || _parent?.IsVisible != true)
        {
            ResetNativeDisplay();
            return;
        }
        if (station.StartupBlocked || station.EmergencyBlocked)
        {
            if (_definition is not null || _safetyOnly) ShowSafetyOnly();
            else ResetNativeDisplay();
            return;
        }
        _safetyOnly = false;
        var display = station.CurrentHtmlOperatorDisplay;
        if (display is null || station.IsAborting)
        {
            ResetNativeDisplay();
            return;
        }
        _definition = display.Definition;
        var active = station.HtmlOperatorDisplays.Select(item => item.DisplayId).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _renderers.Keys.Where(id => !active.Contains(id)).ToArray()) RemoveRenderer(id);
        _activeId = display.DisplayId;
        DisplayProgram(station, display);
    }

    private void DisplayProgram(StationViewModel station, HtmlOperatorDisplay display)
    {
        Background = null;
        _bar.Visibility = Visibility.Visible;
        if (_safety is not null) _safety.Visibility = Visibility.Collapsed;
        Visibility = Visibility.Visible;
        var renderer = GetRenderer(station, display);
        _surface = renderer.Surface;
        foreach (var (id, item) in _renderers)
        {
            var visible = id == display.DisplayId && !item.Failed;
            item.Surface.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!item.Failed) item.Host.SetVisible(visible);
        }
        _failure.Visibility = _reload.Visibility = renderer.Failed ? Visibility.Visible : Visibility.Collapsed;
        _body.Visibility = renderer.Failed ? Visibility.Collapsed : Visibility.Visible;
        if (renderer.Failed)
        {
            UpdatePrompt([]);
            UpdateInformation([]);
            return;
        }

        UpdatePrompt(station.Contents.Where(content => content.IsAwaiting &&
            !renderer.Bridge.CanHandlePrompt(content)).ToArray());
        UpdateInformation(station.Contents.Where(content => !content.Prompt.WaitForAnswer && !content.IsAwaiting).ToArray());
        PublishRenderers();
    }

    private Renderer GetRenderer(StationViewModel station, HtmlOperatorDisplay display)
    {
        if (_renderers.TryGetValue(display.DisplayId, out var existing)) return existing;
        // The layout wrapper must not intercept tab focus intended for the browser.
        var surface = new ContentControl { Focusable = false, IsTabStop = false };
        _body.Children.Insert(0, surface);
        var host = _createHost(surface);
        var bridge = new HtmlOperatorBridge(station, display.DisplayId, host.SendJson);
        var renderer = new Renderer(surface, host, bridge);
        _renderers.Add(display.DisplayId, renderer);
        host.Failed += (_, e) => HandleFailure(display.DisplayId, renderer, e.Reason);
        host.MessageReceived += (_, e) =>
        {
            if (!_renderers.TryGetValue(display.DisplayId, out var current) || !ReferenceEquals(current, renderer) || renderer.Failed) return;
            bridge.Receive(e.Json);
            Refresh();
        };
        _updates.Start();
        _ = OpenAsync(display, renderer);
        return renderer;
    }

    private void PublishRenderers()
    {
        foreach (var (id, renderer) in _renderers.ToArray())
        {
            if (renderer.Failed) continue;
            try { renderer.Bridge.Publish(); }
            catch (Exception error) { HandleFailure(id, renderer, error.Message); }
        }
    }

    private void UpdatePrompt(IReadOnlyList<OperatorContentViewModel> pending)
    {
        var visible = pending.Count != 0;
        if (visible && _prompt is null)
        {
            _prompt = _createPrompt();
            _body.Children.Add(_prompt);
        }
        if (_prompt is not null) SetContentLayer(_prompt, pending);
        _surface.IsEnabled = !visible;
    }

    private void UpdateInformation(IReadOnlyList<OperatorContentViewModel> information)
    {
        if (information.Count != 0 && _information is null)
        {
            _information = new HtmlOperatorInformationPanel();
            SetDock(_information, Dock.Bottom);
            Children.Insert(1, _information);
        }
        if (_information is not null) SetContentLayer(_information, information);
    }

    private static void SetContentLayer(FrameworkElement layer, IReadOnlyList<OperatorContentViewModel> contents)
    {
        if (layer.DataContext is not IReadOnlyList<OperatorContentViewModel> previous || !previous.SequenceEqual(contents))
            layer.DataContext = contents;
        layer.Visibility = contents.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowSafetyOnly()
    {
        CloseHost();
        _definition = null;
        _safetyOnly = true;
        Background = SystemColors.WindowBrush;
        _bar.Visibility = Visibility.Collapsed;
        _surface.Visibility = Visibility.Collapsed;
        UpdatePrompt([]);
        UpdateInformation([]);
        if (_safety is null)
        {
            _safety = _createSafety();
            _body.Children.Add(_safety);
        }
        _safety.Visibility = Visibility.Visible;
        _body.Visibility = Visibility.Visible;
        Visibility = Visibility.Visible;
    }

    private void ResetNativeDisplay()
    {
        CloseHost();
        _definition = null;
        _safetyOnly = false;
        _bar.Visibility = Visibility.Visible;
        if (_safety is not null) _safety.Visibility = Visibility.Collapsed;
        UpdatePrompt([]);
        UpdateInformation([]);
        Background = null;
        Visibility = Visibility.Collapsed;
    }

    private async Task OpenAsync(HtmlOperatorDisplay display, Renderer renderer)
    {
        try
        {
            await renderer.Host.OpenAsync(display.Definition);
            renderer.Bridge.BeginReadyWindow();
        }
        catch (Exception e) { HandleFailure(display.DisplayId, renderer, e.Message); }
    }

    private void HandleFailure(string id, Renderer renderer, string reason)
    {
        if (!_renderers.TryGetValue(id, out var current) || !ReferenceEquals(current, renderer) || renderer.Failed) return;
        renderer.Failed = true;
        renderer.Host.Dispose();
        _station?.LogHtmlOperatorViewFailure(reason);
        Refresh();
    }

    private void RemoveRenderer(string id)
    {
        if (!_renderers.Remove(id, out var renderer)) return;
        if (!renderer.Failed) renderer.Host.Dispose();
        _body.Children.Remove(renderer.Surface);
        if (_renderers.Count == 0) _updates.Stop();
    }

    private void CloseHost()
    {
        foreach (var id in _renderers.Keys.ToArray()) RemoveRenderer(id);
        _activeId = null;
    }
}
