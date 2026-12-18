/**
 * @file
 * @brief WPF-Anbindung für Debugging. Ereignisse und Bindings verbinden diese Ansicht mit ihrem Datenkontext.
 */

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

public partial class DebugView : UserControl
{
    public DebugView() => InitializeComponent();

    private void OnShowPosition(object sender, RoutedEventArgs args)
    {
        if (DataContext is ShellViewModel shell && shell.SelectedStation.Debug.Pause is { } pause)
            shell.ShowDebugNodeInEditor(pause.NodeId, pause.Path);
    }

    private void OnTreeContextMouse(object sender, MouseButtonEventArgs args)
    {
        if (NodeContextMenu.IsInput(args.OriginalSource as DependencyObject)) return;
        args.Handled = NodeContextMenu.ShowTree(this, DebugTree, args.OriginalSource as DependencyObject, NodeContextLocation.Debug, keyboard: false);
    }

    private void OnTreeContextKey(object sender, KeyEventArgs args)
    {
        if (!NodeContextMenu.IsMenuKey(args) || NodeContextMenu.IsInput(args.OriginalSource as DependencyObject)) return;
        args.Handled = NodeContextMenu.ShowTree(this, DebugTree, args.OriginalSource as DependencyObject, NodeContextLocation.Debug, keyboard: true);
    }

    /// <summary>Wert beim Verlassen des Feldes übernehmen (Typprüfung im ViewModel).</summary>
    private void OnValueLostFocus(object sender, RoutedEventArgs eventArgs)
    {
        if ((sender as FrameworkElement)?.DataContext is DebugVariableRowViewModel row) row.Commit();
    }
}

