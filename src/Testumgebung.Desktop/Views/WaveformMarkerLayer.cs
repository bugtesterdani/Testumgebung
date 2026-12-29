using System.Windows;
using System.Windows.Media;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

/// <summary>One visual per plot; batch marker shapes into frozen geometries.</summary>
public sealed class WaveformMarkerLayer : FrameworkElement
{
    public static readonly DependencyProperty RenderVersionProperty = DependencyProperty.Register(
        nameof(RenderVersion), typeof(int), typeof(WaveformMarkerLayer),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool GradientPalette { get; set; }

    public int RenderVersion { get => (int)GetValue(RenderVersionProperty); set => SetValue(RenderVersionProperty, value); }

    public WaveformMarkerLayer() => DataContextChanged += (_, _) => InvalidateVisual();

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        if (DataContext is not WaveformPlotViewModel vm) return;
        foreach (var group in vm.SampleMarkers.GroupBy(marker => marker.ColorIndex))
            context.DrawGeometry(SeriesBrush(group.Key, GradientPalette), WhitePen, DotGeometry(group));
        context.DrawGeometry(Brushes.Gray, WhitePen, SuppressionGeometry(vm.SuppressionMarkers));
        context.DrawGeometry(null, ViolationPen, ViolationGeometry(vm.ViolationMarkers));
    }

    private static readonly Testumgebung.Desktop.Converters.SeriesBrushConverter BrushConverter = new();

    private static Brush SeriesBrush(int index, bool gradient)
    {
        var value = BrushConverter.Convert(index, typeof(Brush), gradient ? "aura-gradient" : null!, System.Globalization.CultureInfo.InvariantCulture);
        return (Brush)value;
    }

    private static readonly Pen WhitePen = FrozenPen(Brushes.White, 0.7);
    private static readonly Pen ViolationPen = FrozenPen(new SolidColorBrush(Color.FromArgb(179, 178, 34, 34)), 2, new DashStyle([3d, 3d], 0));

    private static Pen FrozenPen(Brush brush, double width, DashStyle? dash = null)
    {
        var pen = new Pen(brush, width);
        if (dash is not null) pen.DashStyle = dash;
        pen.Freeze();
        return pen;
    }

    private static Geometry DotGeometry(IEnumerable<PlotSampleMarker> markers)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
            foreach (var marker in markers)
            {
                ctx.BeginFigure(new(marker.X - 3, marker.Y), true, true);
                ctx.ArcTo(new(marker.X + 3, marker.Y), new(3, 3), 0, false, SweepDirection.Clockwise, true, false);
                ctx.ArcTo(new(marker.X - 3, marker.Y), new(3, 3), 0, false, SweepDirection.Clockwise, true, false);
            }
        geometry.Freeze();
        return geometry;
    }

    private static Geometry SuppressionGeometry(IEnumerable<PlotSuppressionMarker> markers)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
            foreach (var marker in markers)
            {
                ctx.BeginFigure(new(marker.X, marker.Y - 5), true, true);
                ctx.LineTo(new(marker.X + 5, marker.Y), true, false);
                ctx.LineTo(new(marker.X, marker.Y + 5), true, false);
                ctx.LineTo(new(marker.X - 5, marker.Y), true, false);
            }
        geometry.Freeze();
        return geometry;
    }

    private static Geometry ViolationGeometry(IEnumerable<PlotViolationMarker> markers)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
            foreach (var marker in markers)
            {
                ctx.BeginFigure(new(marker.X, 0), false, false);
                ctx.LineTo(new(marker.X, WaveformPlotViewModel.PlotHeight), true, false);
            }
        geometry.Freeze();
        return geometry;
    }
}
