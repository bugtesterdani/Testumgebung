using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Desktop.Views;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyDutResultSymbols(Dispatcher dispatcher)
    {
        var shell = new ShellViewModel();
        var station = shell.SelectedStation;
        var view = new OperatorView { DataContext = shell, Width = 1280, Height = 900 };
        view.Measure(new Size(1280, 900));
        view.Arrange(new Rect(0, 0, 1280, 900));
        var symbol = Assert.IsType<TextBlock>(view.FindName("DutResultSymbol"));
        var neutral = Assert.IsType<SolidColorBrush>(view.FindResource("TextBrush"));
        foreach (var aborted in new[] { false, true, false })
        foreach (var rating in new[] { ResultRating.NResult, ResultRating.Pass, ResultRating.Fail, ResultRating.Error })
        {
            // Only the test sets display inputs; production ratings and their formatting stay untouched.
            typeof(StationViewModel).GetProperty(nameof(StationViewModel.DutRating))!.SetValue(station, rating);
            typeof(StationViewModel).GetProperty(nameof(StationViewModel.DutWerror))!.SetValue(station, aborted);
            Sta.Flush(dispatcher);
            Assert.Equal(!aborted && rating == ResultRating.Pass ? "+" : "-", symbol.Text);
            Assert.Equal(neutral.Color, Assert.IsType<SolidColorBrush>(symbol.Foreground).Color);
            Assert.Equal(rating, station.DutRating);
            Assert.Equal(aborted ? "ABORT" : rating.ToDisplay(), station.DutResultText);
            Assert.Equal(station.DutResultText, AutomationProperties.GetName(symbol));
        }
    }
}
