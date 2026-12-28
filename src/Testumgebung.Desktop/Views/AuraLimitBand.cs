using System.Windows;
using System.Windows.Media;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

/// <summary>Visual geometry only; PASS/FAIL is always the engine's existing rating.</summary>
public sealed class AuraLimitBand : FrameworkElement
{
    public static readonly DependencyProperty MeasurementProperty = DependencyProperty.Register(
        nameof(Measurement), typeof(MeasurementRow), typeof(AuraLimitBand),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public MeasurementRow? Measurement
    {
        get => (MeasurementRow?)GetValue(MeasurementProperty);
        set => SetValue(MeasurementProperty, value);
    }

    internal static (double Left, double Right, double Marker)? Geometry(MeasurementRow? row)
    {
        if (row?.NumericValue is not double value || !double.IsFinite(value)) return null;
        var low = row.LowLimit;
        var high = row.HighLimit;
        if (low is double l && high is double h) return TwoSided(value, l, h);
        if (low is double lower) return OneSided(value, lower, true);
        if (high is double upper) return OneSided(value, upper, false);
        return null;
    }

    private static (double, double, double)? TwoSided(double value, double low, double high)
    {
        if (!double.IsFinite(low) || !double.IsFinite(high) || low > high) return null;
        if (low == high) return (0.5, 0.5, value < low ? 0.1 : value > high ? 0.9 : 0.5);
        // Scale first so that even opposite-sign extreme finite bounds do not overflow.
        var scale = Math.Max(Math.Abs(low), Math.Abs(high));
        var range = high / scale - low / scale;
        if (range <= 0) return null;
        var position = (value / scale - low / scale) / range;
        return (0.25, 0.75, Math.Clamp(0.25 + 0.5 * position, 0, 1));
    }

    private static (double, double, double)? OneSided(double value, double limit, bool lower)
    {
        if (!double.IsFinite(limit)) return null;
        var scale = Math.Max(Math.Max(Math.Abs(value), Math.Abs(limit)), double.Epsilon);
        var position = 0.5 + 0.5 * (value / scale - limit / scale);
        return (lower ? 0.5 : 0, lower ? 1 : 0.5, Math.Clamp(position, 0, 1));
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (Geometry(Measurement) is not { } band || ActualWidth <= 0) return;
        var width = Math.Max(0, ActualWidth - 14);
        var y = ActualHeight / 2;
        Point At(double part) => new(7 + width * part, y);
        var muted = (Brush)FindResource("BorderBrush");
        var accent = (Brush)FindResource("PrimaryBrush");
        var text = (Brush)FindResource("TextBrush");
        dc.DrawLine(new Pen(muted, 2), At(0), At(1));
        dc.DrawLine(new Pen(accent, 3), At(band.Left), At(band.Right));
        if (band.Left == band.Right) dc.DrawEllipse(accent, null, At(band.Left), 3, 3);
        dc.DrawEllipse(text, null, At(band.Marker), 5, 5);
    }
}
