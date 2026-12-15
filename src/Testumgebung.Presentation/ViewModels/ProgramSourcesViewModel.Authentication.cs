using Testumgebung.Persistence.Programs;
using Testumgebung.Presentation.Releases;

namespace Testumgebung.Presentation.ViewModels;

public sealed record SourceLoginChoice(SourceLoginMode Mode, string Title);

public sealed partial class ProgramSourcesViewModel
{
    private SourceCredentialStore _authentication = new();
    private SourceLoginMode _loginMode;
    private bool _waitingForLogin;
    public SourceLoginMode LoginMode { get => _loginMode; set { if (SetProperty(ref _loginMode, value)) OnPropertyChanged(nameof(LoginNeedsSecret)); } }
    public bool LoginNeedsSecret => LoginMode is SourceLoginMode.GitAccessToken or SourceLoginMode.GitDeployToken or SourceLoginMode.SvnPassword;
    public string LoginUsername { get; set; } = "";
    public bool RememberLogin { get; set; }
    public string LoginStatus { get; private set; } = "Vorhandene Client-Anmeldung";
    public Func<Task<bool>>? RequestAuthentication { get; set; }
    public IReadOnlyList<SourceLoginChoice> LoginChoices => Selected?.Provider == "SVN"
        ? [new(SourceLoginMode.External, "Vorhandene Client-Anmeldung"), new(SourceLoginMode.SvnWindows, "Angemeldeter Windows-Benutzer (HTTPS/Negotiate)"), new(SourceLoginMode.SvnPassword, "SVN-Benutzername und Passwort (HTTPS)")]
        : [new(SourceLoginMode.External, "Vorhandene Client-Anmeldung / SSH"), new(SourceLoginMode.GitAccessToken, "Git Access Token (HTTPS)"), new(SourceLoginMode.GitDeployToken, "Git Deploy Token (HTTPS)")];
    public void ConfigureAuthentication(SourceCredentialStore store)
    {
        _authentication = store;
        ApplySourceClients();
        LoadAuthentication();
    }
    private void ApplySourceClients()
        => _hub.Service.SourceProviders = new ProgramSourceClientSettings(GitClient.Trim(), SvnClient.Trim()).Providers(_authentication.Get);
    private void LoadAuthentication()
    {
        try
        {
            var credentials = Selected is null ? null : _authentication.Get(Selected);
            LoginMode = credentials?.Mode ?? SourceLoginMode.External; LoginUsername = credentials?.Username ?? "";
            RememberLogin = Selected is not null && _authentication.IsRemembered(Selected);
            LoginStatus = LoginChoices.FirstOrDefault(sourceLoginChoice => sourceLoginChoice.Mode == LoginMode)?.Title ?? "Zugangsmethode prüfen";
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { LoginStatus = ex.Message; }
        OnPropertiesChanged(nameof(LoginChoices), nameof(LoginMode), nameof(LoginUsername), nameof(RememberLogin), nameof(LoginStatus));
    }
    public bool SaveAuthentication(string secret)
    {
        try
        {
            Require();
            if (_busy && !_waitingForLogin) throw new InvalidOperationException("Laufenden Abruf zuerst beenden.");
            var source = Selected ?? throw new InvalidOperationException("Zuerst eine Programmquelle auswählen und speichern.");
            var old = secret.Length == 0 && LoginNeedsSecret ? _authentication.Get(source) : null;
            if (secret.Length == 0 && old?.Mode == LoginMode && old.Username == LoginUsername) secret = old.Secret;
            _authentication.Save(source, new(LoginMode, LoginUsername.Trim(), secret), RememberLogin);
            LoadAuthentication(); Status = RememberLogin ? "Zugangsdaten lokal für dieses Windows-Konto geschützt gespeichert." : "Zugangsmethode nur für diese Sitzung übernommen.";
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Status = ex.Message; return false; }
    }
    public void RemoveAuthentication()
    {
        try { Require(); if (_busy) return; if (Selected is { } source) _authentication.Remove(source); LoadAuthentication(); Status = "Lokales Zugangsprofil entfernt. Vorhandene Client-Anmeldung wird verwendet."; }
        catch (Exception ex) when (ex is not OperationCanceledException) { Status = ex.Message; }
    }
    public bool ExportAuthentication(string path, string password)
    {
        try
        {
            var source = TransferSource();
            var credentials = _authentication.Get(source) ?? throw new InvalidOperationException("Für diese Quelle ist keine lokale Anmeldung hinterlegt.");
            var encrypted = SourceCredentialTransfer.Export(source, credentials, password);
            File.WriteAllBytes(path, encrypted);
            Status = "Anmeldedaten verschlüsselt exportiert. Datei und Transportpasswort getrennt weitergeben.";
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Status = ex.Message; return false; }
    }

    public bool ImportAuthentication(string path, string password)
    {
        try
        {
            var source = TransferSource();
            using var input = File.OpenRead(path);
            if (input.Length > SourceCredentialTransfer.MaximumFileBytes) throw new IOException("Exportdatei ist zu groß.");
            var bytes = new byte[(int)input.Length];
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1) throw new IOException("Exportdatei wurde während des Lesens verändert.");
            var credentials = SourceCredentialTransfer.Import(source, bytes, password);
            _authentication.Save(source, credentials, true);
            LoadAuthentication();
            Status = "Anmeldedaten importiert und für dieses Windows-Konto geschützt gespeichert. Verbindung kann jetzt geprüft werden.";
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Status = ex.Message; return false; }
    }

    private ProgramSource TransferSource()
    {
        Require();
        if (_busy) throw new InvalidOperationException("Laufenden Abruf zuerst beenden.");
        var source = Selected ?? throw new InvalidOperationException("Zuerst eine Programmquelle auswählen und speichern.");
        if (!Sources.Contains(source)) throw new InvalidOperationException("Zuerst die gespeicherte Programmquelle auswählen.");
        return source;
    }

    private CancellationTokenSource? _sourceOperation;
    public void CancelSourceOperation() => _sourceOperation?.Cancel();
    private async Task RunSourceAsync(Func<CancellationToken, Task> work)
    {
        using var cancellation = _sourceOperation = new CancellationTokenSource();
        try { await work(cancellation.Token); } finally { _sourceOperation = null; }
    }
    /// <summary>Read-only remote snapshot into a new local folder; never modifies or publishes a release.</summary>
    public Task ExportRemoteSourceAsync(string parentDirectory) => Execute(() => RunSourceAsync(async token =>
    {
        Require();
        var source = Selected ?? throw new InvalidOperationException("Quelle auswählen und speichern.");
        if (!Sources.Contains(source)) throw new InvalidOperationException("Zuerst die gespeicherte Programmquelle auswählen.");
        using var snapshot = await _hub.Service.SourceProviders.Get(source.Provider).ExportAsync(source, Revision.Trim(), token);
        _ = new Testumgebung.Persistence.ProjectSerializer().Load(snapshot.ProjectFile);
        var archive = SourceArchive.Build(snapshot);
        token.ThrowIfCancellationRequested();
        var target = Path.Combine(Path.GetFullPath(parentDirectory), "Testumgebung-Quelle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        using var stream = new MemoryStream(archive);
        using var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read);
        System.IO.Compression.ZipFileExtensions.ExtractToDirectory(zip, target);
        LocalProject = Path.Combine(target, source.ProjectPath);
        OnPropertyChanged(nameof(LocalProject));
        Status = $"Remote-Stand {snapshot.Version.Revision} lokal exportiert: {target}. Keine Freigabe oder Platzzuordnung geändert.";
    }));

    public Task TestConnectionAsync() => Execute(() => RunSourceAsync(async token =>
    {
        Require(); var source = Selected ?? throw new InvalidOperationException("Quelle auswählen und speichern.");
        using var snapshot = await _hub.Service.SourceProviders.Get(source.Provider).ExportAsync(source, Revision.Trim(), token);
        _ = new Testumgebung.Persistence.ProjectSerializer().Load(snapshot.ProjectFile);
        Status = $"Verbindung und Projektdatei geprüft: {source.Name}, Revision {snapshot.Version.Revision}. Keine Freigabe erstellt.";
    }));
}