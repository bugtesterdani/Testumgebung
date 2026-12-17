/**
 * @file
 * @brief WPF-Anbindung für Ergebnisansicht. Ereignisse und Bindings verbinden diese Ansicht mit ihrem Datenkontext.
 */

using System.Windows.Controls;
using System.Windows;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

public partial class ResultsView : UserControl
{
    public ResultsView() => InitializeComponent();
    private void OpenTrace_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.DataContext is ResultDocumentViewModel document)
            RunTraceViewerWindow.Open(Window.GetWindow(this), document.TraceFile);
    }
}
