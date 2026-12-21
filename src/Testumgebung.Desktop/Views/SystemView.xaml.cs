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

    private void OnExportOperatorLicenseRequest(object sender, RoutedEventArgs args)
    {
        if (DataContext is not ShellViewModel { CanManage: true } shell) return;
        try
        {
            var request = OperatorRdpLicense.Request(shell.SelectedStation.Name);
            var dialog = new SaveFileDialog { Filter = "Lizenzanforderung (*.tureq)|*.tureq", FileName = "Testumgebung.tureq" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true)
                File.WriteAllBytes(dialog.FileName, OperatorLicenseCodec.WriteRequest(request));
        }
        catch (Exception error) when (OperatorRdpLicense.IsExpected(error)) { ShowLicenseError(error); }
    }

    private void OnImportOperatorLicense(object sender, RoutedEventArgs args)
    {
        if (DataContext is not ShellViewModel { CanManage: true } shell) return;
        var dialog = new OpenFileDialog { Filter = "Testumgebung-Lizenz (*.tulic)|*.tulic", CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            OperatorRdpLicense.Import(dialog.FileName, shell.SelectedStation.Name);
            MessageBox.Show("Lizenz für den nächsten Lauf installiert.", "RDP-HTML-Lizenz", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception error) when (OperatorRdpLicense.IsExpected(error)) { ShowLicenseError(error); }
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
