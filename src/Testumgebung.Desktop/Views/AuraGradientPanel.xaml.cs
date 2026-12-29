using System.Windows;
using System.Windows.Controls;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

/// <summary>Visible only in Aura; lifecycle registration keeps normal curve rendering untouched.</summary>
public partial class AuraGradientPanel : UserControl
{
    private WaveformPlotViewModel? _registered;
    private Window? _window;

    public AuraGradientPanel()
    {
        InitializeComponent();
        Loaded += (_, _) => AttachWindow();
        Unloaded += (_, _) => DetachWindow();
        DataContextChanged += (_, _) => RefreshRegistration();
        IsVisibleChanged += (_, _) => RefreshRegistration();
    }

    private void AttachWindow()
    {
        _window = Window.GetWindow(this);
        if (_window is not null) _window.StateChanged += OnWindowStateChanged;
        RefreshRegistration();
    }

    private void DetachWindow()
    {
        if (_window is not null) _window.StateChanged -= OnWindowStateChanged;
        _window = null;
        Unregister();
    }

    private void OnWindowStateChanged(object? sender, EventArgs args) => RefreshRegistration();

    private void RefreshRegistration()
    {
        var next = IsLoaded && IsVisible && _window?.WindowState != WindowState.Minimized ? DataContext as WaveformPlotViewModel : null;
        if (ReferenceEquals(next, _registered)) return;
        Unregister();
        _registered = next;
        _registered?.SetAuraGradientVisible(this, true);
    }

    private void Unregister()
    {
        _registered?.SetAuraGradientVisible(this, false);
        _registered = null;
    }
}
