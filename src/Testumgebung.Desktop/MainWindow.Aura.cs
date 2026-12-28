using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Testumgebung.Desktop.Themes;

namespace Testumgebung.Desktop;

public partial class MainWindow
{
    private readonly AuraClickSequence _auraClicks = new();
    private ResourceDictionary? _aura;

    private void OnLogoClick(object sender, MouseButtonEventArgs e)
        => RegisterAuraClick(Stopwatch.GetTimestamp());

    internal void RegisterAuraClick(long timestamp)
    {
        if (_aura is null && _auraClicks.Click(timestamp)) SetAura(true);
    }

    private void OnAuraOff(object sender, RoutedEventArgs e) => SetAura(false);

    private void SetAura(bool active)
    {
        _auraClicks.Reset();
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        if (active && _aura is null)
        {
            _aura = new ResourceDictionary { Source = new Uri("/Testumgebung.Desktop;component/Themes/Aura.xaml", UriKind.Relative) };
            dictionaries.Add(_aura);
            Closed += OnAuraWindowClosed;
        }
        else if (!active && _aura is not null)
        {
            dictionaries.Remove(_aura);
            _aura = null;
            Closed -= OnAuraWindowClosed;
        }
        AuraState.Current.SetActive(_aura is not null);
        AuraOffButton.Visibility = _aura is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnAuraWindowClosed(object? sender, EventArgs e) => SetAura(false);
}

internal sealed class AuraClickSequence
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(3);
    private readonly Queue<long> _clicks = new();

    internal bool Click(long timestamp)
    {
        _clicks.Enqueue(timestamp);
        while (Stopwatch.GetElapsedTime(_clicks.Peek(), timestamp) > Window) _clicks.Dequeue();
        if (_clicks.Count < 5) return false;
        Reset();
        return true;
    }

    internal void Reset() => _clicks.Clear();
}
