/**
 * @file
 * @brief WPF-Anbindung für Ergebnisansicht. Ereignisse und Bindings verbinden diese Ansicht mit ihrem Datenkontext.
 */

using System.Windows.Controls;
using System.ComponentModel;
using Testumgebung.Desktop.Themes;
using Testumgebung.Persistence.Results;
using System.Windows;
using System.Windows.Input;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

public partial class ResultsView : UserControl
{
    public ResultsView()
    {
        InitializeComponent();
        PropertyChangedEventManager.AddHandler(AuraState.Current, OnAuraSearchState, nameof(AuraState.IsActive));
    }

    private bool _auraSearchFiltered;

    private void OnAuraSearchState(object? sender, PropertyChangedEventArgs args)
    {
        if (AuraState.Current.IsActive) return;
        AuraResultSearch.Clear();
        if (_auraSearchFiltered && ResultFilesList.Items.CanFilter) ResultFilesList.Items.Filter = null;
        _auraSearchFiltered = false;
    }

    private void OnAuraResultSearch(object sender, TextChangedEventArgs args)
    {
        if (!AuraState.Current.IsActive || ResultFilesList is null || !ResultFilesList.Items.CanFilter) return;
        var query = AuraResultSearch.Text.Trim();
        ApplyAuraResultFilter(query);
    }

    private void ApplyAuraResultFilter(string query)
    {
        var selected = ResultFilesList.SelectedItem;
        _auraSearchFiltered = query.Length != 0;
        ResultFilesList.Items.Filter = _auraSearchFiltered
            ? item => MatchesAuraResult(item, selected, query)
            : null;
    }

    private static bool MatchesAuraResult(object item, object? selected, string query) =>
        ReferenceEquals(item, selected) || item is ResultFileInfo file && file.FileName.Contains(query, StringComparison.OrdinalIgnoreCase);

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

