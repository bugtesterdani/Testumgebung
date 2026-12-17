using System.Windows;
using System.Windows.Controls;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

public partial class RunTraceStatusPanel : UserControl
{
    public RunTraceStatusPanel() => InitializeComponent();

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is StationViewModel station && station.CanOpenLastTrace)
            RunTraceViewerWindow.Open(Window.GetWindow(this), station.LastTraceFile);
    }
}
