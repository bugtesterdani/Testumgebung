using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using Microsoft.Win32;
using Testumgebung.OperatorLicensing;

namespace Testumgebung.LicenseSigner;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    private void ExportPublicCertificate(object sender, RoutedEventArgs args)
    {
        Execute(() =>
        {
            var dialog = new SaveFileDialog
            {
                Title = "Öffentliches Prüfzertifikat exportieren",
                Filter = "Öffentliches X.509-Zertifikat (*.cer)|*.cer",
                FileName = "operator-license-public.cer",
                DefaultExt = ".cer",
                AddExtension = true
            };
            if (dialog.ShowDialog(this) != true) return;
            using var rsa = SigningKey.OpenOrCreate();
            var request = new CertificateRequest("CN=Testumgebung RDP-Lizenzsignierer", rsa,
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            var now = DateTimeOffset.UtcNow;
            using var certificate = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(20));
            File.WriteAllBytes(dialog.FileName, certificate.Export(X509ContentType.Cert));
            Status.Text = "Öffentliches Prüfzertifikat exportiert. Nur diese CER-Datei für den Build verwenden.";
        });
    }

    private void SignRequest(object sender, RoutedEventArgs args)
    {
        Execute(() =>
        {
            var requestFile = new OpenFileDialog
            {
                Title = "Prüfplatzanforderung öffnen",
                Filter = "Testumgebung-Anforderung (*.tureq)|*.tureq",
                CheckFileExists = true
            };
            if (requestFile.ShowDialog(this) != true) return;
            var request = OperatorLicenseCodec.ReadRequest(ReadBounded(requestFile.FileName));
            var approval = MessageBox.Show(this,
                $"Prüfplatz: {request.StationId}\nInstallation: {request.InstallationId}\n\n"
                + "HTML-Werkeransicht über RDP für diesen Prüfplatz unbefristet freischalten?",
                "Lizenz ausstellen", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (approval != MessageBoxResult.Yes) return;
            var id = Guid.NewGuid().ToString("N");
            var output = new SaveFileDialog
            {
                Title = "Signierte Lizenz speichern",
                Filter = "Testumgebung-Lizenz (*.tulic)|*.tulic",
                FileName = $"rdp-html-{id}.tulic",
                DefaultExt = ".tulic",
                AddExtension = true
            };
            if (output.ShowDialog(this) != true) return;
            using var rsa = SigningKey.OpenOrCreate();
            var grant = new LicenseGrant(OperatorLicenseCodec.SchemaVersion, id, request.InstallationId, request.StationId,
                [OperatorLicenseCodec.RdpHtmlFeature], null);
            File.WriteAllBytes(output.FileName, OperatorLicenseCodec.Sign(grant, rsa));
            Status.Text = $"Lizenz für Prüfplatz „{request.StationId}“ signiert. Lizenzdatei am Prüfplatz importieren.";
        });
    }

    private static byte[] ReadBounded(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length is <= 0 or > OperatorLicenseCodec.MaxFileBytes)
            throw new InvalidDataException("Die Anforderungsdatei hat eine ungültige Größe.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Die Anforderungsdatei wurde beim Lesen verändert.");
        return bytes;
    }

    private void Execute(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException
            or System.Text.Json.JsonException or FormatException or ArgumentException)
        {
            Status.Text = $"Vorgang fehlgeschlagen: {error.Message}";
        }
    }
}
