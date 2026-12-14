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
        var window = Sta.ShowHost(view);
        try
        {
            VerifyHardwareWatchdogEditor(shell, view, dispatcher);
            page.ShutdownEnabled = true;
            page.AddShutdownStepCommand.Execute(null);
            var row = Assert.Single(page.ShutdownSteps);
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

    private static void VerifyHardwareWatchdogEditor(ShellViewModel shell, SettingsView view, Dispatcher dispatcher)
    {
        var checkbox = Assert.IsType<CheckBox>(view.FindName("HardwareWatchdogCheck"));
        Assert.False(checkbox.IsChecked);
        var outputs = Assert.IsType<TextBox>(view.FindName("HardwareWatchdogOutputsBox"));
        Assert.False(outputs.IsEnabled);
        checkbox.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        Sta.Flush(dispatcher);
        Assert.True(shell.StationsPage.HardwareWatchdogActive);
        Assert.True(outputs.IsEnabled);
        outputs.SetCurrentValue(TextBox.TextProperty, "daq=Dev1/port1/line0");
        outputs.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        Assert.Equal("daq", Assert.Single(shell.StationsPage.Draft.Sicherheit.HardwareWatchdog.Herzschlag).Geraet);
        checkbox.SetCurrentValue(CheckBox.IsCheckedProperty, false);
        Sta.Flush(dispatcher);
        Assert.False(outputs.IsEnabled);
        shell.StationsPage.DiscardCommand.Execute(null);
    }

    private static void VerifyOutputLimitControls(ShellViewModel shell, Dispatcher dispatcher)
    {
        var page = shell.StationsPage;
        var row = page.Rows.FirstOrDefault(item => item.CanEditOutputLimit);
        // A fresh development project may have no assignments yet.
        if (row is null)
        {
            page.AddResourceCommand.Execute(null);
            row = page.Rows.First(item => item.CanEditOutputLimit);
        }
        var view = new StationsView { DataContext = shell };
        var window = Sta.ShowHost(view);
        try
        {
            var grid = Assert.IsType<DataGrid>(view.FindName("ResourcesGrid"));
            grid.SelectedItem = row;
            var limitColumn = grid.Columns.Single(column => Equals(column.Header, "Max. Ein [s]"));
            grid.ScrollIntoView(row, limitColumn); Sta.Flush(dispatcher); grid.UpdateLayout();
            var box = Descendants(grid).OfType<TextBox>().Single(item =>
                AutomationProperties.GetName(item) == "Maximale Einschaltdauer in Sekunden" && ReferenceEquals(item.DataContext, row));
            Assert.True(box.IsEnabled && box.Focusable);
            box.Text = "3";
            box.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Assert.Equal(3, row.Assignment.MaxEinschaltdauer);
            var thresholdColumn = grid.Columns.Single(column => Equals(column.Header, "Ein wenn >"));
            grid.ScrollIntoView(row, thresholdColumn); Sta.Flush(dispatcher); grid.UpdateLayout();
            var threshold = Descendants(grid).OfType<TextBox>().Single(item =>
                AutomationProperties.GetName(item) == "Ein wenn größer als Schwelle" && ReferenceEquals(item.DataContext, row));
            threshold.Text = "1";
            threshold.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Assert.Equal(1, row.Assignment.EinWenn);
        }
        finally { window.Close(); }
    }
}