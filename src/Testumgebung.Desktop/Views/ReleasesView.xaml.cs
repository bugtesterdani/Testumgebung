/**
 * @file
 * @brief WPF-Anbindung für Release-Verwaltung. Ereignisse und Bindings verbinden diese Ansicht mit ihrem Datenkontext.
 */

using System.Windows.Controls;

namespace Testumgebung.Desktop.Views;

public partial class ReleasesView : UserControl
{
    private void OnOpenSources(object sender, System.Windows.RoutedEventArgs eventArgs)
    {
        if (DataContext is not Testumgebung.Presentation.ViewModels.ShellViewModel { ReleasesPage: { } page }) return;
        _ = page.Sources.RefreshAsync();
        var aura = Testumgebung.Desktop.Themes.AuraState.Current.IsActive;
        var window = new System.Windows.Window
        {
            Title = "Programmquellen & Versionen", Width = aura ? 1180 : 850, Height = aura ? 700 : 780, MinWidth = 620, MinHeight = 500,
            Owner = System.Windows.Window.GetWindow(this), WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner,
            Content = new ProgramSourcesView { DataContext = page.Sources }
        };
        window.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "AuraToneFFFFFF");
        window.ShowDialog();
    }

    private void OnDifferenceMenu(object sender, System.Windows.Input.MouseButtonEventArgs args)
    {
        if (sender is not System.Windows.FrameworkElement { DataContext: Testumgebung.Persistence.DiffEntry row } target || DataContext is not Testumgebung.Presentation.ViewModels.ShellViewModel shell) return;
        args.Handled = NavigationRowMenu.HandleNode(target, shell, args, row.NodeId, row.Program, row.Version, row.NodePath,
            string.Join("\t", row.KindText, row.Area, row.Item, row.Detail));
    }

    public ReleasesView() => InitializeComponent();
}
