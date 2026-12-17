using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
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

    internal static void Open(Window? owner, string path)
    {
        if (owner?.DataContext is not ShellViewModel { IsDeveloper: true } shell || !File.Exists(path)) return;
        new RunTraceViewerWindow(path, shell) { Owner = owner }.Show();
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

    private async void Zip_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "ZIP (*.zip)|*.zip", FileName = Path.GetFileNameWithoutExtension(_model.FilePath) + ".zip" };
        if (dialog.ShowDialog(this) != true) return;
        if (string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(_model.FilePath), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Die Quelldatei darf nicht überschrieben werden.", "ZIP-Export");
            return;
        }
        try
        {
            await Task.Run(() =>
            {
                using var output = new FileStream(dialog.FileName, FileMode.Create, FileAccess.Write, FileShare.None);
                using var zip = new ZipArchive(output, ZipArchiveMode.Create);
                using var target = zip.CreateEntry(Path.GetFileName(_model.FilePath)).Open();
                RunTraceIndex.CopyCompletePrefix(_model.FilePath, target);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { MessageBox.Show(this, ex.Message, "ZIP-Export", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
}
