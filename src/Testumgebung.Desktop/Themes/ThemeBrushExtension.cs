using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;

namespace Testumgebung.Desktop.Themes;

// Session-only presentation state. No station, project or application-settings references.
public sealed class AuraState : INotifyPropertyChanged
{
    internal static AuraState Current { get; } = new();
    public bool IsActive { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void SetActive(bool active)
    {
        if (IsActive == active) return;
        IsActive = active;
        PropertyChanged?.Invoke(this, new(nameof(IsActive)));
    }
}

// Keeps the original converter contract (including frozen brushes) and refreshes the
// existing bindings when the theme changes, without refreshing or replacing ViewModels.
[MarkupExtensionReturnType(typeof(object))]
public sealed class ThemeBrushExtension(string path) : MarkupExtension
{
    public IValueConverter? Converter { get; set; }
    public object? ConverterParameter { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new MultiBinding { Mode = BindingMode.OneWay, Converter = new ThemeBrushConverter(Converter, ConverterParameter) };
        binding.Bindings.Add(new Binding(path));
        binding.Bindings.Add(new Binding(nameof(AuraState.IsActive)) { Source = AuraState.Current });
        return binding.ProvideValue(serviceProvider);
    }

    private sealed class ThemeBrushConverter(IValueConverter? converter, object? parameter) : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameterUnused, CultureInfo culture)
        {
            if (values[0] == DependencyProperty.UnsetValue) return DependencyProperty.UnsetValue;
            var normal = converter is not null ? converter.Convert(values[0], targetType, parameter, culture)
                : values[0] is string color ? (Brush)new BrushConverter().ConvertFromString(color)! : Brushes.Transparent;
            if (values[1] is not true || normal is not SolidColorBrush solid) return normal;
            var rgb = solid.Color.ToString()[3..];
            return Application.Current?.TryFindResource("Block" + rgb) as Brush
                ?? Application.Current?.TryFindResource("Tone" + rgb) as Brush
                ?? normal;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameterUnused, CultureInfo culture)
            => [Binding.DoNothing, Binding.DoNothing];
    }
}
