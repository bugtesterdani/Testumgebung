/**
 * @file
 * @brief WPF-Anbindung für Systemprüfung. Ereignisse und Bindings verbinden diese Ansicht mit ihrem Datenkontext.
 */

using Microsoft.Win32;
using Testumgebung.Desktop.Licensing;
using Testumgebung.OperatorLicensing;
using Testumgebung.Presentation.ViewModels;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Testumgebung.Presentation.Pilot;

namespace Testumgebung.Desktop.Views;

public partial class SystemView : UserControl
{
    public SystemView() => InitializeComponent();

    private string? ManagedStation =>
        DataContext is ShellViewModel { CanManage: true } shell ? shell.SelectedStation.Name : null;

    private void OnExportOperatorLicenseRequest(object sender, RoutedEventArgs args)
        => RunLicenseFileAction(ManagedStation, SelectLicenseRequestPath, ExportLicenseRequest, ShowLicenseError);

    private void OnImportOperatorLicense(object sender, RoutedEventArgs args)
        => RunLicenseFileAction(ManagedStation, SelectLicenseImportPath, ImportLicense, ShowLicenseError);

    private string? SelectLicenseRequestPath()
    {
        var dialog = new SaveFileDialog { Filter = "Lizenzanforderung (*.tureq)|*.tureq", FileName = "Testumgebung.tureq" };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }

    private string? SelectLicenseImportPath()
    {
        var dialog = new OpenFileDialog { Filter = "Testumgebung-Lizenz (*.tulic)|*.tulic", CheckFileExists = true };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }

    private static void ExportLicenseRequest(string path, string station)
        => File.WriteAllBytes(path, OperatorLicenseCodec.WriteRequest(OperatorRdpLicense.Current.Request(station)));

    private static void ImportLicense(string path, string station)
    {
        OperatorRdpLicense.Current.Import(path, station);
        MessageBox.Show("Lizenz für den nächsten Lauf installiert.", "RDP-HTML-Lizenz", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    internal static void RunLicenseFileAction(string? station, Func<string?> selectPath, Action<string, string> action, Action<Exception> reportError)
    {
        if (station is null) return;
        try
        {
            if (selectPath() is { } path) action(path, station);
        }
        catch (Exception error) when (OperatorRdpLicense.IsExpected(error)) { reportError(error); }
    }

    private static void ShowLicenseError(Exception error)
        => MessageBox.Show(error.Message, "RDP-HTML-Lizenz", MessageBoxButton.OK, MessageBoxImage.Warning);

    private void OnOpenConfigurationFolder(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: BackupSource source }) return;
        try
        {
            OpenFolder(source.Path);
        }
        catch (IOException error) { ShowFolderError(error); }
        catch (System.ComponentModel.Win32Exception error) { ShowFolderError(error); }
    }

    private static void OpenFolder(string file)
    {
        var folder = Path.GetDirectoryName(file);
        if (!Directory.Exists(folder))
            throw new IOException("Der Konfigurationsordner wurde noch nicht angelegt.");
        Process.Start(new ProcessStartInfo(folder!) { UseShellExecute = true });
    }

    private static void ShowFolderError(Exception error)
    {
        MessageBox.Show($"Der Ordner konnte nicht geöffnet werden. {error.Message}", "Konfiguration", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
