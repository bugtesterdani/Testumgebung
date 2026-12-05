using System.Windows.Threading;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Desktop;

/// <summary>Engine-Anzeigen laufen unter Input; höchstens ein Timer je ausstehendem Pumpenauftrag.</summary>
public sealed class WpfUiDispatcher(Dispatcher dispatcher) : IUiDispatcher
{
    public void Post(Action action) => dispatcher.BeginInvoke(DispatcherPriority.Normal, action);
    public void PostInput(Action action) => dispatcher.BeginInvoke(DispatcherPriority.Input, action);
    public void PostBackground(Action action) => dispatcher.BeginInvoke(DispatcherPriority.Background, action);
    public void PostBackground(Action action, TimeSpan delay)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = delay };
        timer.Tick += Tick;
        timer.Start();
        void Tick(object? sender, EventArgs args)
        {
            timer.Stop();
            timer.Tick -= Tick;
            action();
        }
    }
}
