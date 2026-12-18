using Testumgebung.Presentation.Mvvm;
using Testumgebung.Persistence.Releases;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class ShellViewModel
{
    public event Action<string>? EditorNodeRevealed;
    public string? PendingEditorNodeId { get; private set; }
    public void AcknowledgeEditorReveal(string id) { if (PendingEditorNodeId == id) PendingEditorNodeId = null; }
    public string NavigationVersionLabel { get; private set; } = "";

    private RelayCommand? _openNavigationVersionCommand;
    public RelayCommand? OpenNavigationVersionCommand
    {
        get => _openNavigationVersionCommand;
        private set => SetProperty(ref _openNavigationVersionCommand, value);
    }

    public void ShowNodeInEditor(string? nodeId, string program, string version, string path)
    {
        if (!Session.CanDevelop || string.IsNullOrEmpty(nodeId)) return;
        OpenNavigationVersionCommand = null;
        PendingEditorNodeId = null;
        Page = ShellPage.Editor;
        if (Editor.ProjectName == program && Editor.FindNode(nodeId) is not null)
        {
            Editor.Notice = Editor.Version == version ? null : $"Ergebnis aus Version {version}, Editor zeigt {Editor.Version}.";
            Editor.Reveal(nodeId);
            PendingEditorNodeId = nodeId;
            EditorNodeRevealed?.Invoke(nodeId);
            return;
        }

        Editor.Notice = $"Schritt '{path}' ist im geladenen Projekt nicht vorhanden. Das Ergebnis stammt aus {program} {version}.";
        if (ReleasesPage is null || Releases?.All.Any(r => r.ProjectName == program && r.Version == version && r.State is ReleaseState.Released or ReleaseState.Archived) != true) return;
        NavigationVersionLabel = $"Version {version} öffnen";
        OnPropertyChanged(nameof(NavigationVersionLabel));
        OpenNavigationVersionCommand = new RelayCommand(() => _ = OpenNavigationVersionAsync(nodeId, program, version, path),
            () => Session.CanDevelop && !Stations.Any(station => station.IsRunning));
    }

    private async Task OpenNavigationVersionAsync(string nodeId, string program, string version, string path)
    {
        if (!Session.CanDevelop || Stations.Any(station => station.IsRunning) || ReleasesPage is not { } releases) return;
        releases.SelectedProgramName = program;
        releases.Selected = releases.Releases.FirstOrDefault(r => r.Version == version && r.State is ReleaseState.Released or ReleaseState.Archived);
        if (releases.Selected is null || !await releases.LoadInEditorAsync()) return;
        _ui.Post(() => ShowNodeInEditor(nodeId, program, version, path));
    }

    /// <summary>The debug tree is backed by the editor's nodes, not the station's last run.</summary>
    public void ShowDebugTreeNodeInEditor(string nodeId, string path)
        => ShowNodeInEditor(nodeId, Editor.ProjectName, Editor.Version, path);

    /// <summary>The paused position belongs to the station's running program.</summary>
    public void ShowDebugNodeInEditor(string nodeId, string path)
    {
        var station = SelectedStation;
        ShowNodeInEditor(nodeId, station.RunningProgram.Length == 0 ? Editor.ProjectName : station.RunningProgram,
            station.RunningVersion.Length == 0 ? Editor.Version : station.RunningVersion, path);
    }
}
