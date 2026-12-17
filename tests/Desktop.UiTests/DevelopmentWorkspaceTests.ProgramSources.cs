using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Testumgebung.Desktop.Views;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Programs;
using Testumgebung.Persistence.Releases;
using Testumgebung.Presentation.Releases;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyProgramSources(Dispatcher dispatcher)
    {
        var directory = Path.Combine(Path.GetTempPath(), "tu-sources-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var catalog = new FolderProgramCatalogStore(directory);
        Task.Run(async () =>
        {
            await catalog.UpgradeAsync(); await catalog.SaveAsync(ProgramCatalog.Empty with
            { Sources = [new("source", "AC-Prüfung", "Git", "https://example.invalid/program.git", "main", "program.tproj.json")] });
        }).GetAwaiter().GetResult();
        var hub = new ReleaseHub(new ReleaseService(new FolderReleaseStore(Path.Combine(directory, "releases"))) { ProgramCatalog = catalog });
        var shell = new ShellViewModel(project: SampleProjects.AcPruefung(), releases: hub); shell.Login();
        var view = new ReleasesView { DataContext = shell };
        var host = new Window { Content = view, Width = 1280, Height = 900, ShowInTaskbar = false, ShowActivated = false, Left = -10000, Top = -10000 };
        Exception? failure = null;
        host.Show(); Sta.Flush(dispatcher);
        dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(async () =>
        {
            var window = Application.Current.Windows.OfType<Window>().Single(w => w.Title == "Programmquellen & Versionen");
            try
            {
                await shell.ReleasesPage!.Sources.RefreshAsync();
                var panel = Assert.IsType<ProgramSourcesView>(window.Content); var model = shell.ReleasesPage.Sources;
                Assert.Single(model.Sources); Assert.Contains("bereit", model.SchemaText);
                Assert.Contains("Git", model.Providers); Assert.Contains("SVN", model.Providers);
                var line = Descendants(panel).OfType<TextBox>().Single(t => t.GetBindingExpression(TextBox.TextProperty)?.ResolvedSourcePropertyName == "Line");
                line.Text = "integration"; line.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
                Assert.Equal("integration", model.Line);
                await model.SaveSourceAsync(); Assert.Equal("integration", model.Selected!.Line);
                var credentialsFile = Path.Combine(directory, "local-credentials.json");
                var credentials = new SourceCredentialStore(credentialsFile, new RepositorySecretProtector());
                model.ConfigureAuthentication(credentials);
                Assert.Null(new RepositorySecretProtector().Unprotect("klar:must-not-be-accepted"));
                Descendants(panel).OfType<Expander>().Single(e => e.Header?.ToString() == "Lokale Repository-Anmeldung").IsExpanded = true;
                Sta.Flush(dispatcher);
                Exception? loginFailure = null;
                _ = dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    var login = Application.Current.Windows.OfType<SourceAuthenticationWindow>().Single();
                    try
                    {
                        Descendants(login).OfType<ComboBox>().Single().SelectedValue = Testumgebung.Persistence.Programs.SourceLoginMode.GitAccessToken;
                        var username = Descendants(login).OfType<TextBox>().Single();
                        username.Text = "fixture-user"; username.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
                        Descendants(login).OfType<CheckBox>().Single().IsChecked = true;
                        ((PasswordBox)login.FindName("Secret")).Password = "fixture-token";
                        login.UpdateLayout(); CaptureVisual(login, "repository-anmeldung.png");
                        Click(login, "Übernehmen");
                        Assert.Equal("", ((PasswordBox)login.FindName("Secret")).Password);
                    }
                    catch (Exception ex) { loginFailure = ex; login.Close(); }
                }));
                Click(panel, "Anmeldung einstellen …");
                Assert.Null(loginFailure);
                Assert.DoesNotContain("fixture-token", File.ReadAllText(credentialsFile));
                Assert.Equal("fixture-token", new SourceCredentialStore(credentialsFile, new RepositorySecretProtector()).Get(model.Selected!)!.Secret);
                Assert.Contains(Descendants(panel).OfType<Button>(), b => b.Content?.ToString() == "Anmeldedaten exportieren …");
                Assert.Contains(Descendants(panel).OfType<Button>(), b => b.Content?.ToString() == "Anmeldedaten importieren …");
                Assert.Contains(Descendants(panel).OfType<Button>(), b => b.Content?.ToString() == "Remote-Stand lokal exportieren …");
                var transferFile = Path.Combine(directory, "profile.tusourceauth");
                var transfer = new SourceTransferWindow(true, pass => model.ExportAuthentication(transferFile, pass), () => model.Status) { Owner = window };
                Exception? transferFailure = null;
                _ = dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    try
                    {
                        var pass = (PasswordBox)transfer.FindName("Password");
                        var confirmation = (PasswordBox)transfer.FindName("Confirmation");
                        pass.Password = "fixture transport password";
                        confirmation.Password = "different fixture password";
                        Click(transfer, "Übernehmen");
                        Assert.False(File.Exists(transferFile));
                        confirmation.Password = pass.Password;
                        Click(transfer, "Übernehmen");
                        Assert.Empty(pass.Password);
                        Assert.Empty(confirmation.Password);
                    }
                    catch (Exception ex) { transferFailure = ex; transfer.Close(); }
                }));
                Assert.True(transfer.ShowDialog());
                Assert.Null(transferFailure);
                Assert.True(File.Exists(transferFile));
                model.RemoveAuthentication();
                var import = new SourceTransferWindow(false, pass => model.ImportAuthentication(transferFile, pass), () => model.Status) { Owner = window };
                Exception? importFailure = null;
                _ = dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    try
                    {
                        var pass = (PasswordBox)import.FindName("Password");
                        var confirmation = (PasswordBox)import.FindName("Confirmation");
                        Assert.Equal(Visibility.Collapsed, confirmation.Visibility);
                        pass.Password = "incorrect transport password";
                        Click(import, "Übernehmen");
                        Assert.Null(credentials.Get(model.Selected!));
                        Assert.Contains("Transportpasswort", ((TextBlock)import.FindName("Error")).Text);
                        pass.Password = "fixture transport password";
                        Click(import, "Übernehmen");
                        Assert.Empty(pass.Password);
                    }
                    catch (Exception ex) { importFailure = ex; import.Close(); }
                }));
                Assert.True(import.ShowDialog());
                Assert.Null(importFailure);
                Assert.Equal("fixture-token", credentials.Get(model.Selected!)!.Secret);
                model.RemoveAuthentication();
                Assert.Null(credentials.Get(model.Selected!));
                window.UpdateLayout(); CaptureVisual(window, "programmquellen.png");
                var scroll = Descendants(panel).OfType<ScrollViewer>().Single(v => v.Content is StackPanel); scroll.ScrollToEnd(); Sta.Flush(dispatcher); window.UpdateLayout();
                Assert.True(scroll.VerticalOffset > 0);
                CaptureVisual(window, "programmquellen-platzzuordnung.png");
            }
            catch (Exception ex) { failure = ex; }
            finally { window.Close(); }
        }));
        try
        {
            var button = Descendants(view).OfType<Button>().Single(b => b.Content?.ToString() == "Programmquellen & Versionen …");
            typeof(Button).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(button, []);
            Assert.Null(failure);
        }
        finally
        {
            host.Close();
            hub.DisposeAsync().AsTask().GetAwaiter().GetResult();
            DeleteSourceFixture(dispatcher, directory);
        }
    }

    private static void DeleteSourceFixture(Dispatcher dispatcher, string directory)
    {
        // A final asynchronous catalogue refresh may still hold a short-lived
        // file handle after closing the dialog. Pump the dispatcher and retry
        // cleanup within a strict deadline; persistent locks still fail the test.
        for (var attempt = 0; ; attempt++)
        {
            try { Directory.Delete(directory, true); return; }
            catch (IOException) when (attempt < 20)
            {
                Sta.Flush(dispatcher);
                Thread.Sleep(100);
            }
        }
    }
}
