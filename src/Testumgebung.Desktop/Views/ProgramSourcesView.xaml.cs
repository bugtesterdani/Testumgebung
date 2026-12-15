using System.Windows;
using System.Windows.Controls;
using Testumgebung.Presentation.ViewModels;
namespace Testumgebung.Desktop.Views;
public partial class ProgramSourcesView : UserControl
{
    public ProgramSourcesView()
    {
        InitializeComponent();
        Loaded += (_, _) => { if (DataContext is ProgramSourcesViewModel model) model.RequestAuthentication = PromptAuthentication; };
        Unloaded += (_, _) => { if (DataContext is ProgramSourcesViewModel model) { model.RequestAuthentication = null; model.CancelSourceOperation(); } };
    }
    private Task<bool> PromptAuthentication()
    {
        if (DataContext is not ProgramSourcesViewModel model) return Task.FromResult(false);
        var window = new SourceAuthenticationWindow(model) { Owner = Window.GetWindow(this) };
        return Task.FromResult(window.ShowDialog() == true);
    }
    private async void OnLogin(object sender, RoutedEventArgs eventArgs) => await PromptAuthentication();
    private async void OnTestConnection(object sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is ProgramSourcesViewModel model) await model.TestConnectionAsync();
    }
    private void OnExportLogin(object sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is not ProgramSourcesViewModel model) return;
        var picker = new Microsoft.Win32.SaveFileDialog { Filter = "Verschlüsselte Anmeldedaten (*.tusourceauth)|*.tusourceauth", DefaultExt = ".tusourceauth", AddExtension = true };
        var owner = Window.GetWindow(this);
        if (picker.ShowDialog(owner) != true) return;
        new SourceTransferWindow(true, password => model.ExportAuthentication(picker.FileName, password), () => model.Status) { Owner = owner }.ShowDialog();
    }
    private void OnImportLogin(object sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is ProgramSourcesViewModel model) PickLoginImportFile(model);
    }
    private void PickLoginImportFile(ProgramSourcesViewModel model)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Verschlüsselte Anmeldedaten (*.tusourceauth)|*.tusourceauth" };
        var owner = Window.GetWindow(this);
        if (picker.ShowDialog(owner) == true) ShowLoginImportDialog(model, owner, picker.FileName);
    }
    private static void ShowLoginImportDialog(ProgramSourcesViewModel model, Window owner, string path)
    {
        var dialog = new SourceTransferWindow(false, password => model.ImportAuthentication(path, password), () => model.Status) { Owner = owner };
        if (dialog.ShowDialog() == true) OfferConnectionTest(model, owner);
    }
    private static void OfferConnectionTest(ProgramSourcesViewModel model, Window owner)
    {
        if (MessageBox.Show(owner, "Importierte Anmeldung jetzt am Repository prüfen?", "Repository-Anmeldung", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            _ = model.TestConnectionAsync();
    }
    private void OnRemoveLogin(object sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is ProgramSourcesViewModel model) model.RemoveAuthentication();
    }
    private async void OnExportRemoteSource(object sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is not ProgramSourcesViewModel model) return;
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Zielordner für den lokalen Remote-Export" };
        if (picker.ShowDialog(Window.GetWindow(this)) == true) await model.ExportRemoteSourceAsync(picker.FolderName);
    }
    private void OnCancelConnection(object sender, RoutedEventArgs eventArgs)
    {
        if (DataContext is ProgramSourcesViewModel model) model.CancelSourceOperation();
    }
}