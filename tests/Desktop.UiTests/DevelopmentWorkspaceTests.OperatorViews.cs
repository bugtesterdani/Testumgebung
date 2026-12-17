using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Testumgebung.Desktop.Views;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Persistence;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyOperatorViews(Dispatcher dispatcher)
    {
        var step = BlockCatalog.Default.Create(BlockCatalog.Wait, "html-step");
        var definition = new TestDefinition("HTML", "1", new("init", "Init"), new GroupDefinition("loop", "Loop").Add(step), new("end", "End"));
        definition.OperatorViews.Add(new("Fixture", [new("index.html", "<html/>"u8.ToArray())]));
        var shell = new ShellViewModel(project: new TestProject(definition));
        shell.Editor.SelectedNode = null;
        var page = new EditorView { DataContext = shell, Width = 1600, Height = 1000 };
        page.Measure(new Size(1600, 1000)); page.Arrange(new Rect(0, 0, 1600, 1000)); page.UpdateLayout();
        Sta.Flush(dispatcher);
        var combo = Descendants(page).OfType<ComboBox>().First(control => AutomationProperties.GetName(control) == "Programmweite HTML-Werkeransicht");
        combo.SelectedItem = "Fixture";
        Sta.Flush(dispatcher);
        Assert.Equal("Fixture", definition.ProgramOperatorView);
        var previewButton = Descendants(page).OfType<Button>().First(control => Equals(control.Content, "Vorschau"));
        previewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // No selected view / authenticated shell owner.
        var viewList = Descendants(page).OfType<ListBox>().First(control => AutomationProperties.GetName(control) == "HTML-Werkeransichten");
        viewList.SelectedIndex = 0;
        Sta.Flush(dispatcher);
        var model = Assert.IsType<OperatorViewsViewModel>(viewList.DataContext);
        Assert.Equal("index.html", Assert.Single(model.Files).Path);
        previewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // Selected view, but no developer window: remain in editor.
        var folder = Path.Combine(Path.GetTempPath(), "operator-view-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "index.html"), "<html>new</html>");
            model.Replace(folder);
            Sta.Flush(dispatcher);
            Assert.Equal("Fixture", definition.ProgramOperatorView);
            Assert.Equal("Fixture", combo.SelectedItem);
        }
        finally { Directory.Delete(folder, true); }
        shell.Editor.SelectedNode = shell.Editor.FindNode(step.Id);
        page.UpdateLayout(); Sta.Flush(dispatcher);
        var stepCombo = Descendants(page).OfType<ComboBox>().First(control => AutomationProperties.GetName(control) == "HTML-Werkeransicht des Schritts");
        stepCombo.SelectedItem = "Fixture";
        Sta.Flush(dispatcher);
        Assert.Equal("Fixture", step.OperatorView);
    }
}
