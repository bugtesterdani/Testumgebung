using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace Testumgebung.Desktop;

/// <summary>Capture at PreviewKeyDown; defer until child controls have had their normal ESC handling.</summary>
public sealed class EscapeAbortBehavior : IDisposable
{
    private readonly Window _window;
    private readonly Func<Action?> _captureAbort;
    private readonly Func<bool> _foreground;
    private bool _disposed;
    private sealed record PendingEscape(int Timestamp, Action Abort);
    private PendingEscape? _pending;
    public EscapeAbortBehavior(Window window, Func<Action?> captureAbort, Func<bool>? foreground = null)
    {
        _window = window;
        _captureAbort = captureAbort;
        _foreground = foreground ?? (() => window.IsActive && EscapeKeyHook.IsApplicationForeground);
        window.PreviewKeyDown += Preview;
        window.AddHandler(Keyboard.KeyDownEvent, (KeyEventHandler)Bubble, true);
        window.Closed += Closed;
    }
    private void Preview(object sender, KeyEventArgs args)
    {
        _pending = null;
        if (args.Key != Key.Escape || args.Handled || args.IsRepeat || !_window.IsEnabled || !_foreground() || HasOpenPopup(_window)) return;
        var abort = _captureAbort();
        if (abort is not null) _pending = new(args.Timestamp, abort);
    }
    private void Bubble(object sender, KeyEventArgs args)
    {
        var pending = _pending;
        _pending = null;
        if (args.Key != Key.Escape || args.Handled || args.IsRepeat || pending is null || pending.Timestamp != args.Timestamp) return;
        // WPF creates a separate KeyEventArgs for KeyDown. Observe its handled state, not the preview object.
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_disposed && !args.Handled && _window.IsEnabled && _foreground() && !HasOpenPopup(_window)) pending.Abort();
        }));
    }
    private static bool HasOpenPopup(Window window)
    {
        return HasPopupAncestor(Mouse.Captured as DependencyObject) || Descendants(window).Any(IsOpenPopup) || PresentationSource.CurrentSources.OfType<HwndSource>().Any(source =>
            source.Dispatcher.CheckAccess() && source.RootVisual is FrameworkElement { IsVisible: true } root && root.GetType().Name == "PopupRoot");
    }
    /// <summary>Capture targets may live outside the main window's logical tree.</summary>
    internal static bool HasPopupAncestor(DependencyObject? target)
    {
        for (var node = target; node is not null; node = Parent(node))
            if (IsOpenPopup(node)) return true;
        return false;
    }
    private static bool IsOpenPopup(DependencyObject node) => node is Popup { IsOpen: true } or
        ComboBox { IsDropDownOpen: true } or ContextMenu { IsOpen: true } or MenuItem { IsSubmenuOpen: true } or
        FrameworkElement { ContextMenu.IsOpen: true };
    private static DependencyObject? Parent(DependencyObject node) => LogicalTreeHelper.GetParent(node) ??
        (node is Visual or Visual3D ? VisualTreeHelper.GetParent(node) : null);
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var pending = new Stack<DependencyObject>();
        var seen = new HashSet<DependencyObject>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            if (!seen.Add(node)) continue;
            yield return node;
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) pending.Push(child);
            if (node is not (Visual or Visual3D)) continue;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) pending.Push(VisualTreeHelper.GetChild(node, i));
        }
    }
    private void Closed(object? sender, EventArgs args) => Dispose();
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pending = null;
        _window.PreviewKeyDown -= Preview;
        _window.RemoveHandler(Keyboard.KeyDownEvent, (KeyEventHandler)Bubble);
        _window.Closed -= Closed;
    }
}
