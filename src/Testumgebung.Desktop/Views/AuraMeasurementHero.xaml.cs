using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

/// <summary>Displays the most recently added/replaced visible measurement, without changing its assessment or the list.</summary>
public partial class AuraMeasurementHero : UserControl
{
    public static readonly DependencyProperty MeasurementsProperty = DependencyProperty.Register(
        nameof(Measurements), typeof(IList<MeasurementRow>), typeof(AuraMeasurementHero),
        new PropertyMetadata(null, OnMeasurementsChanged));

    public IList<MeasurementRow>? Measurements
    {
        get => (IList<MeasurementRow>?)GetValue(MeasurementsProperty);
        set => SetValue(MeasurementsProperty, value);
    }

    public MeasurementRow? DisplayedMeasurement => Readout.Content as MeasurementRow;

    public AuraMeasurementHero() => InitializeComponent();

    private static void OnMeasurementsChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var hero = (AuraMeasurementHero)sender;
        if (e.OldValue is INotifyCollectionChanged old)
            CollectionChangedEventManager.RemoveHandler(old, hero.OnCollectionChanged);
        if (e.NewValue is INotifyCollectionChanged next)
            CollectionChangedEventManager.AddHandler(next, hero.OnCollectionChanged);
        hero.Readout.Content = hero.Measurements?.LastOrDefault();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Replace &&
            e.NewItems is { Count: > 0 })
            Readout.Content = e.NewItems[e.NewItems.Count - 1];
        else if (DisplayedMeasurement is null || Measurements?.Contains(DisplayedMeasurement) != true)
            Readout.Content = Measurements?.LastOrDefault();
    }
}
