using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using Testumgebung.Persistence.Results;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

public partial class RunTraceViewerWindow : Window
{
    private readonly RunTraceViewerViewModel _model;
    private readonly ShellViewModel _shell;
    private RunTraceViewerWindow(string path, ShellViewModel shell)
    {
        InitializeComponent();
        _shell = shell;
        _model = new(path);
        DataContext = _model;
        _shell.PropertyChanged += RightsChanged;
        Loaded += async (_, _) => await _model.LoadAsync();
        Closed += (_, _) => { _shell.PropertyChanged -= RightsChanged; _model.Dispose(); };
    }

    internal static ShellViewModel? DeveloperShell(Window? owner)
        => owner?.DataContext is ShellViewModel shell && shell.IsDeveloper ? shell : null;

    internal static void Open(Window? owner, string? path)
    {
        var shell = DeveloperShell(owner);
        if (shell is null || !File.Exists(path)) return;
        new RunTraceViewerWindow(path!, shell) { Owner = owner }.Show();
    }

    private void OnTraceMenu(object sender, System.Windows.Input.MouseButtonEventArgs args)
    {
        if (NavigationRowMenu.Row(RowsGrid, args) is not { DataContext: TraceRow row } container) return;
        args.Handled = NavigationRowMenu.HandleNode(container, _shell, args, row.Node, row.Program, row.Version, row.Path, row.Json, () => { WindowState = WindowState.Minimized; Owner?.Activate(); });
        if (args.Handled) container.IsSelected = true;
    }

    private void RightsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_shell.IsDeveloper) Close();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await _model.LoadAsync();
    private void Cancel_Click(object sender, RoutedEventArgs e) => _model.Cancel();
    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        var index = await _model.NextProblemAsync(RowsGrid.SelectedIndex);
        if (index >= 0)
        {
            RowsGrid.SelectedIndex = index;
            RowsGrid.ScrollIntoView(RowsGrid.SelectedItem);
        }
    }
    private async void Step_Click(object sender, RoutedEventArgs e) => await _model.OnlyStepAsync();
    private async void Variable_Click(object sender, RoutedEventArgs e) => await _model.VariableHistoryAsync();
    private async void Filter_Click(object sender, RoutedEventArgs e) => await _model.ApplyFilterAsync();
    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        _model.TextFilter = _model.PathFilter = _model.VariableFilter = _model.ResourceFilter = _model.NodeFilter = "";
        foreach (var kind in _model.Kinds) kind.Selected = false;
        await _model.ApplyFilterAsync();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (RowsGrid.SelectedItems.Count > 10_000)
        {
            MessageBox.Show(this, "Für sehr große Auswahlen bitte ZIP-Export verwenden.", "Ablaufaufzeichnung");
            return;
        }
        var rows = RowsGrid.SelectedItems.OfType<TraceRow>().Select(row => row.Json);
        var text = string.Join(Environment.NewLine, rows);
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.ExternalException ex) { MessageBox.Show(this, ex.Message, "Zwischenablage"); }
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(Path.GetDirectoryName(_model.FilePath)!) { UseShellExecute = true }); }
        catch (Win32Exception ex) { MessageBox.Show(this, ex.Message, "Ordner öffnen"); }
    }

    private void Zip_Click(object sender, RoutedEventArgs e)
    {
        var destination = SelectZipDestination();
        if (destination is not null) _ = _model.ExportZipAsync(destination);
    }

    private string? SelectZipDestination()
    {
        var dialog = new SaveFileDialog { Filter = "ZIP (*.zip)|*.zip", FileName = Path.GetFileNameWithoutExtension(_model.FilePath) + ".zip" };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}
