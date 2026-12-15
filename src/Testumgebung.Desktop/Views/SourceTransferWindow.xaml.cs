using System.Windows;


namespace Testumgebung.Desktop.Views;

public partial class SourceTransferWindow : Window
{
    private readonly Func<string, bool> _transfer;
    private readonly bool _export;
    private readonly Func<string?> _failureMessage;
    public SourceTransferWindow(bool export, Func<string, bool> transfer, Func<string?> failureMessage)
    {
        InitializeComponent();
        _export = export;
        _transfer = transfer;
        _failureMessage = failureMessage;
        Title = export ? "Anmeldedaten exportieren" : "Anmeldedaten importieren";
        Heading.Text = Title;
        Hint.Text = export
            ? "Wähle ein starkes Transportpasswort (mindestens 14 Zeichen). Übermittle Passwort und Datei getrennt."
            : "Die bestehende lokale Anmeldung der ausgewählten Quelle wird nach erfolgreicher Prüfung ersetzt und für dieses Windows-Konto geschützt gespeichert.";
        ConfirmLabel.Visibility = Confirmation.Visibility = export ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => Password.Focus();
        Closed += (_, _) => { Password.Clear(); Confirmation.Clear(); };
    }
    private void OnApply(object sender, RoutedEventArgs e)
    {
        if (Password.Password.Length < 14 || (_export && Password.Password != Confirmation.Password))
        {
            Error.Text = "Transportpasswort mit mindestens 14 Zeichen eingeben und beim Export identisch wiederholen.";
            return;
        }
        if (_transfer(Password.Password)) DialogResult = true;
        else Error.Text = _failureMessage() ?? "Übertragung fehlgeschlagen.";
    }
}
