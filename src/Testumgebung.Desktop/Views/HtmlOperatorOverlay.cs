using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Testumgebung.Domain.Definitions;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

/// <summary>Optional program view over the native station layout. The native view remains the fallback.</summary>
public sealed class HtmlOperatorOverlay : DockPanel
{
    private readonly ContentControl _surface = new();
    private readonly Func<ContentControl, IOperatorViewHost> _createHost;
    private readonly TextBlock _failure = new() { Text = "HTML-Ansicht nicht verfügbar", VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _reload = new() { Content = "Ansicht neu laden", Margin = new Thickness(8, 0, 0, 0) };
    private UIElement? _parent;
    private StationViewModel? _station;
    private OperatorViewDefinition? _definition;
    private IOperatorViewHost? _host;
    private bool _failed;
    private int _revision;

    public HtmlOperatorOverlay() : this(surface => new WebViewOperatorHost(surface)) { }

    public HtmlOperatorOverlay(Func<ContentControl, IOperatorViewHost> createHost)
    {
        _createHost = createHost ?? throw new ArgumentNullException(nameof(createHost));
        Visibility = Visibility.Collapsed;
        var bar = new DockPanel { Background = SystemColors.ControlBrush, Margin = new Thickness(0, 0, 0, 4) };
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
        state.Children.Add(_failure);
        bar.Children.Add(state);
        SetDock(bar, Dock.Top);
        Children.Add(bar);
        Children.Add(_surface);
        _reload.Click += (_, _) => { _failed = false; _definition = null; Refresh(); };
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
        if (e.Key != Key.Escape || e.IsRepeat || !IsRendererKey(e) ||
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
        CloseHost();
        _station = station;
        _definition = null;
        _failed = false;
        if (station is not null)
        {
            station.PropertyChanged += StationChanged;
            station.Contents.CollectionChanged += ContentsChanged;
        }
        Refresh();
    }

    private void ContentsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => Refresh();
    private void StationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StationViewModel.CurrentHtmlOperatorView) or nameof(StationViewModel.IsRunning)
            or nameof(StationViewModel.StartupBlocked) or nameof(StationViewModel.EmergencyBlocked)
            or nameof(StationViewModel.IsAborting) or nameof(StationViewModel.ActiveContent))
            Refresh();
    }

    private void Refresh()
    {
        // The station safety and native operator interaction always take priority.
        var station = _station;
        var definition = station?.CurrentHtmlOperatorView;
        if (definition is null || station is null || _parent?.IsVisible != true || station.StartupBlocked || station.EmergencyBlocked || station.IsAborting)
        {
            CloseHost();
            _definition = null;
            _failed = false;
            Visibility = Visibility.Collapsed;
            return;
        }

        if (!ReferenceEquals(definition, _definition))
        {
            CloseHost();
            _definition = definition;
            _failed = false;
        }
        // Until the H3 dialog protocol exists, all native dialogs retain their existing layout.
        if (station.Contents.Count != 0)
        {
            _host?.SetVisible(false);
            Visibility = Visibility.Collapsed;
            return;
        }
        Visibility = Visibility.Visible;
        _failure.Visibility = _reload.Visibility = _failed ? Visibility.Visible : Visibility.Collapsed;
        _surface.Visibility = _failed ? Visibility.Collapsed : Visibility.Visible;
        if (_failed) return;
        if (_host is not null) { _host.SetVisible(true); return; }
        var host = _host = _createHost(_surface);
        var revision = ++_revision;
        host.Failed += (_, e) => HandleFailure(host, revision, e.Reason);
        _ = OpenAsync(host, definition, revision);
    }

    private async Task OpenAsync(IOperatorViewHost host, OperatorViewDefinition definition, int revision)
    {
        try { await host.OpenAsync(definition); }
        catch (Exception e) { HandleFailure(host, revision, e.Message); }
    }

    private void HandleFailure(IOperatorViewHost host, int revision, string reason)
    {
        if (revision != _revision || !ReferenceEquals(host, _host)) return;
        CloseHost();
        _failed = true;
        _station?.LogHtmlOperatorViewFailure(reason);
        Refresh();
    }

    private void CloseHost()
    {
        ++_revision;
        var host = _host;
        _host = null;
        host?.Dispose();
    }
}
