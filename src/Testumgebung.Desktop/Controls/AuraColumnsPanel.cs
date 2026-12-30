using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Testumgebung.Desktop.Themes;

namespace Testumgebung.Desktop.Controls;

/// <summary>Stacks the original children in normal mode. Aura groups these same controls into responsive columns.</summary>
public sealed class AuraColumnsPanel : StackPanel
{
    public static readonly DependencyProperty GroupProperty = DependencyProperty.RegisterAttached("Group", typeof(int),
        typeof(AuraColumnsPanel), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public static int GetGroup(DependencyObject child) => (int)child.GetValue(GroupProperty);
    public static void SetGroup(DependencyObject child, int value) => child.SetValue(GroupProperty, value);

    public static readonly DependencyProperty SingleColumnProperty = DependencyProperty.Register(nameof(SingleColumn), typeof(bool),
        typeof(AuraColumnsPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public bool SingleColumn { get => (bool)GetValue(SingleColumnProperty); set => SetValue(SingleColumnProperty, value); }

    public int MaxColumns { get; set; } = 2;
    public double MinimumColumnWidth { get; set; } = 350;
    private const double Gap = 12;
    private int _columns = 1;
    private bool _auraLayout;

    public AuraColumnsPanel() =>
        PropertyChangedEventManager.AddHandler(AuraState.Current, OnAuraChanged, nameof(AuraState.IsActive));

    private void OnAuraChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!AuraState.Current.IsActive) SingleColumn = false;
        InvalidateMeasure();
    }

    private int ColumnCount(double width) => SingleColumn
        ? 1 : Math.Clamp((int)((width + Gap) / (MinimumColumnWidth + Gap)), 1, MaxColumns);

    private static double ColumnWidth(double width, int columns) => Math.Max(0, (width - (columns - 1) * Gap) / columns);
    private int ColumnOf(UIElement child) => Math.Max(0, GetGroup(child)) % _columns;

    protected override Size MeasureOverride(Size constraint)
    {
        _auraLayout = AuraState.Current.IsActive && double.IsFinite(constraint.Width);
        if (!_auraLayout) return base.MeasureOverride(constraint);
        _columns = ColumnCount(constraint.Width);
        var width = ColumnWidth(constraint.Width, _columns);
        var heights = new double[_columns];
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
            heights[ColumnOf(child)] += child.DesiredSize.Height;
        }
        return new Size(constraint.Width, heights.Max());
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (!_auraLayout) return base.ArrangeOverride(arrangeSize);
        var width = ColumnWidth(arrangeSize.Width, _columns);
        var heights = new double[_columns];
        // Preserve the original order within a group but put the primary
        // group first when all forms are stacked in one responsive column.
        foreach (var child in InternalChildren.OfType<UIElement>().OrderBy(GetGroup))
        {
            int column = ColumnOf(child);
            child.Arrange(new Rect(column * (width + Gap), heights[column], width, child.DesiredSize.Height));
            heights[column] += child.DesiredSize.Height;
        }
        return arrangeSize;
    }
}
