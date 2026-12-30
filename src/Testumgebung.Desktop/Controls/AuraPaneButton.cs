using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Testumgebung.Desktop.Themes;

namespace Testumgebung.Desktop.Controls;

/// <summary>Session-only presentation toggle for an existing grid pane. No content or commands are recreated.</summary>
public sealed class AuraPaneButton : Button
{
    public static readonly DependencyProperty PaneProperty = DependencyProperty.Register(nameof(Pane), typeof(FrameworkElement), typeof(AuraPaneButton));
    public static readonly DependencyProperty ExtentProperty = DependencyProperty.Register(nameof(Extent), typeof(DefinitionBase), typeof(AuraPaneButton));
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(nameof(Gap), typeof(DefinitionBase), typeof(AuraPaneButton));

    public FrameworkElement? Pane { get => (FrameworkElement?)GetValue(PaneProperty); set => SetValue(PaneProperty, value); }
    public DefinitionBase? Extent { get => (DefinitionBase?)GetValue(ExtentProperty); set => SetValue(ExtentProperty, value); }
    public DefinitionBase? Gap { get => (DefinitionBase?)GetValue(GapProperty); set => SetValue(GapProperty, value); }
    public double AuraSize { get; set; }
    public string PaneName { get; set; } = "";

    private GridLength? _normalSize;
    private GridLength _normalGap;
    private object? _normalVisibility;
    private BindingBase? _visibilityBinding;
    private bool _collapsed;

    public AuraPaneButton()
    {
        Loaded += (_, _) => Apply();
        Click += (_, _) => { if (AuraState.Current.IsActive) { _collapsed = !_collapsed; Apply(); } };
        PropertyChangedEventManager.AddHandler(AuraState.Current, OnAuraChanged, nameof(AuraState.IsActive));
    }

    private void OnAuraChanged(object? sender, PropertyChangedEventArgs args)
    {
        _collapsed = false;
        Apply();
    }

    private static GridLength SizeOf(DefinitionBase? definition) => definition switch
    {
        ColumnDefinition column => column.Width,
        RowDefinition row => row.Height,
        _ => new GridLength(0)
    };

    private static void SetSize(DefinitionBase? definition, GridLength size)
    {
        if (definition is ColumnDefinition column) column.Width = size;
        else if (definition is RowDefinition row) row.Height = size;
    }

    private void Apply()
    {
        if (Pane is not { } pane || Extent is not { } extent) return;
        if (!AuraState.Current.IsActive)
        {
            Restore(pane, extent);
            return;
        }

        if (_normalSize is null) Capture(pane, extent);
        SetSize(extent, _collapsed ? new GridLength(0) : AuraSize > 0 ? new GridLength(AuraSize) : _normalSize!.Value);
        SetSize(Gap, _collapsed ? new GridLength(0) : _normalGap);
        if (_collapsed) pane.Visibility = Visibility.Collapsed;
        else RestoreVisibility(pane);
        Content = PaneName + (_collapsed ? " zeigen" : " ausblenden");
    }

    private void Capture(FrameworkElement pane, DefinitionBase extent)
    {
        _normalSize = SizeOf(extent);
        _normalGap = SizeOf(Gap);
        _normalVisibility = pane.ReadLocalValue(VisibilityProperty);
        _visibilityBinding = BindingOperations.GetBindingBase(pane, VisibilityProperty);
    }

    private void Restore(FrameworkElement pane, DefinitionBase extent)
    {
        if (_normalSize is not { } normal) return;
        SetSize(extent, normal);
        SetSize(Gap, _normalGap);
        RestoreVisibility(pane);
        _normalSize = null;
        _normalVisibility = null;
        _visibilityBinding = null;
    }

    private void RestoreVisibility(FrameworkElement pane)
    {
        if (_visibilityBinding is { } binding) BindingOperations.SetBinding(pane, VisibilityProperty, binding);
        else if (_normalVisibility is Visibility visibility) pane.Visibility = visibility;
        else pane.ClearValue(VisibilityProperty);
    }
}
