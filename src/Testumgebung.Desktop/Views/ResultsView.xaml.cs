/**
 * @file
 * @brief WPF-Anbindung für Ergebnisansicht. Ereignisse und Bindings verbinden diese Ansicht mit ihrem Datenkontext.
 */

using System.Windows.Controls;
using System.Windows;
using System.Windows.Input;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

public partial class ResultsView : UserControl
{
    public ResultsView() => InitializeComponent();
    private void OnEventMouse(object sender, MouseButtonEventArgs args)
    {
        if (sender is not DataGrid grid || NavigationRowMenu.Shell(this) is not { } shell) return;
        OnResultRowMouse(grid, shell, args);
    }

    private static void OnResultRowMouse(DataGrid grid, ShellViewModel shell, MouseButtonEventArgs args)
    {
        if (grid.DataContext is not ResultDocumentViewModel document ||
            NavigationRowMenu.Row(grid, args) is not { DataContext: ResultEventRow entry } row) return;
        var run = document.Content.Run;
        if (args.ChangedButton == MouseButton.Right)
        {
            NavigationRowMenu.Open(row, shell, entry.NodeId, run.TestName, run.TestVersion, entry.Path,
                string.Join("\t", entry.Time, entry.Kind, entry.Path, entry.Value, entry.Unit, entry.Limits, entry.RatingText, entry.Message));
            args.Handled = true;
        }
        else if (args.ClickCount == 2 && shell.Session.CanDevelop && entry.NodeId is not null)
        {
            shell.ShowNodeInEditor(entry.NodeId, run.TestName, run.TestVersion, entry.Path);
            args.Handled = true;
        }
    }

    private void OpenTrace_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.DataContext is ResultDocumentViewModel document)
            RunTraceViewerWindow.Open(Window.GetWindow(this), document.TraceFile);
    }
}

