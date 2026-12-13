using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Testumgebung.Desktop.Views;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyShutdownEditorKeyboard(ShellViewModel shell, SettingsView view, Dispatcher dispatcher)
    {
        if (shell.CanEnableDevelopmentLogin) shell.Session.EnableDevelopmentMode();
        shell.Login();
        Sta.Flush(dispatcher);
        Assert.True(shell.CanManage);
        shell.Page = ShellPage.Settings;
        var page = shell.StationsPage;
        page.ShutdownEnabled = true;
        page.AddShutdownStepCommand.Execute(null);
        var row = Assert.Single(page.ShutdownSteps);
        var window = Sta.ShowHost(view);
        try
        {
            var grid = Assert.IsType<DataGrid>(view.FindName("ShutdownSequenceGrid"));
            grid.BringIntoView();
            grid.SelectedItem = row;
            grid.ScrollIntoView(row, grid.Columns[2]);
            Sta.Flush(dispatcher);
            grid.UpdateLayout();
            var kind = Descendants(grid).OfType<ComboBox>().Single(combo => AutomationProperties.GetName(combo) == "Schrittart");
            Assert.True(kind.Focusable);
            Assert.True(kind.IsEnabled);
            Assert.Same(row, kind.DataContext);
            kind.Focus();
            kind.SelectedItem = ShutdownStepKind.Setzen;
            Sta.Flush(dispatcher);
            Assert.Equal(ShutdownStepKind.Setzen, row.Art);
            Assert.True(kind.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)));
            Assert.Same(row, grid.SelectedItem);
        }
        finally { window.Close(); }
    }
}
