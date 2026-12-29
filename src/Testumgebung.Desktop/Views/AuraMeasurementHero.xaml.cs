using System.Windows;
using System.Windows.Controls;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

/// <summary>Displays the latest visible measurement supplied by the station, without changing its assessment.</summary>
public partial class AuraMeasurementHero : UserControl
{
    public static readonly DependencyProperty MeasurementProperty = DependencyProperty.Register(
        nameof(Measurement), typeof(MeasurementRow), typeof(AuraMeasurementHero),
        new PropertyMetadata(null, OnMeasurementChanged));

    public MeasurementRow? Measurement
    {
        get => (MeasurementRow?)GetValue(MeasurementProperty);
        set => SetValue(MeasurementProperty, value);
    }

    public MeasurementRow? DisplayedMeasurement => Readout.Content as MeasurementRow;

    public AuraMeasurementHero() => InitializeComponent();

    private static void OnMeasurementChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        => ((AuraMeasurementHero)sender).Readout.Content = e.NewValue;
}
