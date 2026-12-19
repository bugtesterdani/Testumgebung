using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Windows.Forms;
using System.Drawing;
using Testumgebung.Identity;

namespace Testumgebung.EntraBroker;

/// <summary>Administrative setup is separate from authentication and never runs in service mode.</summary>
internal sealed class BrokerSetupWindow : Form
{
    private readonly TextBox _tenant = new(), _client = new(), _callback = new() { Text = EntraBrokerProtocol.Origin };
    private readonly CertificatePanel _tls = new("HTTPS-Zertifikat für localhost"), _app = new("Entra-App-Zertifikat (RSA)");
    private readonly CheckBox _trust = new() { Text = "Ausgewähltem selbstsigniertem localhost-Zertifikat ausdrücklich vertrauen", AutoSize = true };
    private readonly CheckBox _useSecret = new() { Text = "Client-Secret statt App-Zertifikat verwenden", AutoSize = true };
    private readonly TextBox _secret = new() { UseSystemPasswordChar = true };
    private readonly CheckBox _service = new() { Text = "Als Windows-Dienst registrieren", AutoSize = true };
    private readonly CheckBox _automatic = new() { Text = "Dienst bei Windows-Start automatisch starten", AutoSize = true, Checked = true };
    private readonly TextBox _account = new();
    private readonly TextBox _result = new() { ReadOnly = true };
    private readonly Button _start = new() { Text = "Dienst jetzt starten", AutoSize = true, Enabled = false };

    private readonly bool _packaged;

    internal static void Run(bool packaged)
    {
        try { BrokerSetup.RequireAdministrator(); }
        catch (InvalidOperationException)
        {
            var executable = Environment.ProcessPath;
            if (executable is null || Path.GetFileName(executable).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("Bitte die veröffentlichte Broker-EXE als Administrator starten.");
                return;
            }
            try
            {
                using var process = Process.Start(new ProcessStartInfo(executable, packaged ? "--setup-msix" : "--setup") { UseShellExecute = true, Verb = "runas" });
            }
            catch (Win32Exception ex) { Console.Error.WriteLine("Einrichtung nicht gestartet: " + ex.Message); }
            return;
        }

        // The Web SDK entry point is not STA; use a dedicated STA for native dialogs.
        var thread = new Thread(() =>
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var window = new BrokerSetupWindow(packaged);
            Application.Run(window);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    private BrokerSetupWindow(bool packaged)
    {
        _packaged = packaged;
        Text = "Testumgebung – Entra-Anmeldedienst einrichten";
        Width = 900; Height = 820;
        MinimumSize = new Size(720, 600);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScroll = true;
        var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(12) };
        Controls.Add(table);
        Add(table, new Label { Text = "Einrichtung für Administratoren. Vorhandene Anmeldedienste zuerst beenden. Zertifikate und Schlüssel werden im Windows-Computerspeicher abgelegt, nicht im Prüfplatzordner.", AutoSize = true, MaximumSize = new Size(800, 0) });
        AddField(table, "Mandanten-ID (Tenant)", _tenant);
        AddField(table, "Anwendungs-ID (Client)", _client);
        AddField(table, "Registrierter HTTPS-Rückruf", _callback);
        Add(table, _tls); Add(table, _trust);
        Add(table, _useSecret); Add(table, _app);
        AddField(table, "Client-Secret (leer = vorhandenen geschützten Wert behalten)", _secret);
        Add(table, _service); Add(table, _automatic);
        AddField(table, @"Separates Windows-Standardkonto (z. B. PCNAME\EntraBroker) ohne Dienst", _account);
        var apply = new Button { Text = "Einrichtung übernehmen", AutoSize = true };
        apply.Click += (_, _) => ApplySetup();
        _start.Click += (_, _) => StartSetupService();
        var copy = new Button { Text = "TLS-SHA-256 kopieren", AutoSize = true };
        copy.Click += (_, _) => { if (_result.Text.Length > 0) Clipboard.SetText(_result.Text); };
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange([apply, _start, copy]);
        Add(table, buttons);
        AddField(table, "SHA-256 für die Testumgebung (Zugang und Rechte)", _result);
        _service.Checked = !_packaged && BrokerSetup.ServiceExists();
        _service.Enabled = !_packaged;
        if (_packaged)
        {
            _service.Text = "Windows-Dienst: separates Broker-ZIP verwenden";
            _start.Visible = false;
        }
        _service.CheckedChanged += (_, _) => UpdateMode();
        _useSecret.CheckedChanged += (_, _) => UpdateMode();
        LoadExisting();
        UpdateMode();
    }

    private static void Add(TableLayoutPanel table, Control control)
    {
        control.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
        table.Controls.Add(control);
    }

    private static void AddField(TableLayoutPanel table, string label, Control field)
    {
        Add(table, new Label { Text = label, AutoSize = true, Margin = new Padding(3, 8, 3, 0) });
        Add(table, field);
    }

    private void UpdateMode()
    {
        _app.Enabled = !_useSecret.Checked;
        _secret.Enabled = _useSecret.Checked;
        _account.Enabled = !_service.Checked;
        _automatic.Enabled = _service.Checked;
    }

    private void LoadExisting()
    {
        try
        {
            var file = Path.Combine(BrokerSetup.ConfigDirectory, "broker.json");
            if (!File.Exists(file) || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(BrokerSetup.ConfigDirectory) & FileAttributes.ReparsePoint) != 0) return;
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var settings = document.RootElement.GetProperty("EntraBroker");
            string? Value(string name) => settings.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            _tenant.Text = Value("TenantId") ?? "";
            _client.Text = Value("ClientId") ?? "";
            _callback.Text = Value("Callback") ?? EntraBrokerProtocol.Origin;
            _tls.UseFingerprint(Value("TlsCertificateSha256") ?? "");
            var app = Value("AppCertificateSha256") ?? "";
            _app.UseFingerprint(app);
            _useSecret.Checked = app.Length == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        { MessageBox.Show(this, "Bestehende Konfiguration konnte nicht gelesen werden. Bitte Angaben prüfen: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void ApplySetup()
    {
        if (MessageBox.Show(this, (_packaged ? "Geschützte Broker-Konfiguration für den MSIX-Standalone-Betrieb einrichten bzw. aktualisieren?" : "Broker-Dateien und geschützte Konfiguration in den festen Windows-Ordnern einrichten bzw. aktualisieren?") +
                (_trust.Checked ? "\nDas ausgewählte selbstsignierte localhost-Zertifikat darf ausdrücklich dem Computerkonto als vertrauenswürdig hinzugefügt werden." : ""),
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        try
        {
            UseWaitCursor = true;
            var request = new SetupRequest(_tenant.Text.Trim(), _client.Text.Trim(), _callback.Text.Trim(), _tls.Choice,
                _useSecret.Checked ? null : _app.Choice, _secret.Text, _trust.Checked, _service.Checked, _automatic.Checked, _account.Text.Trim(), _packaged);
            _result.Text = BrokerSetup.Apply(request);
            _start.Enabled = _service.Checked;
            MessageBox.Show(this, "Einrichtung abgeschlossen. TLS-Fingerabdruck in der Testumgebung hinterlegen. " +
                (_service.Checked ? "Dienst bei Bedarf jetzt starten." : _packaged ? "MSIX unter dem angegebenen Standardkonto installieren und den Startmenüeintrag Entra-Broker starten verwenden." : "Broker unter dem angegebenen Standardkonto aus dem Installationsordner mit --standalone starten."),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Einrichtung nicht abgeschlossen", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { UseWaitCursor = false; _secret.Clear(); _tls.ClearPassword(); _app.ClearPassword(); }
    }

    private void StartSetupService()
    {
        try { BrokerSetup.StartService(); MessageBox.Show(this, "Dienst gestartet.", Text); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Dienststart fehlgeschlagen", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private sealed class CertificatePanel : GroupBox
    {
        private readonly TextBox _fingerprint = new() { ReadOnly = true }, _certificate = new() { ReadOnly = true },
            _key = new() { ReadOnly = true }, _password = new() { UseSystemPasswordChar = true };

        internal CertificatePanel(string title)
        {
            Text = title; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
            var content = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(6) };
            Controls.Add(content);
            AddField(content, "Vorhandenes Zertifikat im Computerkonto (SHA-256)", _fingerprint);
            var store = new Button { Text = "Aus Zertifikatsspeicher wählen …", AutoSize = true };
            store.Click += (_, _) => SelectStore(); Add(content, store);
            AddField(content, "Zertifikatdatei PFX / P12 / PEM / CRT", _certificate);
            var certificate = new Button { Text = "Zertifikatdatei auswählen …", AutoSize = true };
            certificate.Click += (_, _) => { if (Choose(_certificate, "Zertifikate|*.pfx;*.p12;*.pem;*.crt")) { _fingerprint.Clear(); _key.Clear(); } };
            Add(content, certificate);
            AddField(content, "Private-Key-Datei (PEM/KEY; nur bei PEM/CRT)", _key);
            var key = new Button { Text = "Private Key auswählen …", AutoSize = true };
            key.Click += (_, _) => Choose(_key, "Private Keys|*.pem;*.key"); Add(content, key);
            AddField(content, "PFX-/PEM-Kennwort (falls erforderlich)", _password);
        }

        internal CertificateChoice Choice => new(_fingerprint.Text, _certificate.Text, _key.Text, _password.Text);
        internal void UseFingerprint(string value) { _fingerprint.Text = value; _certificate.Clear(); _key.Clear(); }
        internal void ClearPassword() => _password.Clear();

        private static bool Choose(TextBox box, string filter)
        {
            using var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true };
            if (dialog.ShowDialog() != DialogResult.OK) return false;
            box.Text = dialog.FileName;
            return true;
        }

        private void SelectStore()
        {
            try
            {
                using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
                store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                var certificates = store.Certificates;
                try
                {
                    var choices = new X509Certificate2Collection();
                    foreach (var certificate in certificates.OfType<X509Certificate2>().Where(c => c.HasPrivateKey)) choices.Add(certificate);
                    var selected = X509Certificate2UI.SelectFromCollection(choices, "Broker-Zertifikat", "Vorhandenes Zertifikat mit privatem Schlüssel auswählen", X509SelectionFlag.SingleSelection);
                    if (selected.Count == 1) UseFingerprint(selected[0].GetCertHashString(HashAlgorithmName.SHA256));
                }
                finally { foreach (var certificate in certificates) certificate.Dispose(); }
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Zertifikatsauswahl", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
    }
}
