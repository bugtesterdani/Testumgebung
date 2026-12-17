using Microsoft.Win32;
using System.Windows;
using Testumgebung.Desktop.Views;
using Testumgebung.Persistence.Results;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop;

public partial class MainWindow
{
    private void OpenRunTrace_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellViewModel { IsDeveloper: true }) return;
        var dialog = new OpenFileDialog { Title = "Ablaufaufzeichnung öffnen", Filter = "Ablaufaufzeichnung (*.jsonl)|*.jsonl",
            InitialDirectory = RunTraceFiles.DefaultDirectory };
        if (dialog.ShowDialog(this) == true) RunTraceViewerWindow.Open(this, dialog.FileName);
    }
}
