/**
 * @file
 * @brief Stellt Benachrichtigungen, Befehle und UI-Dispatcher bereit, ohne WPF in die ViewModels zu koppeln.
 */

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace Testumgebung.Presentation.Mvvm;

/// <summary>Basis für ViewModels mit Änderungsbenachrichtigung.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    protected void OnPropertiesChanged(params string[] names)
    {
        foreach (var name in names) OnPropertyChanged(name);
    }
}

/// <summary>Einfaches Command; <see cref="RaiseCanExecuteChanged"/> nach Zustandsänderungen aufrufen.</summary>
public sealed class RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null) : ICommand
{
    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute())
    {
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter)
    {
        if (CanExecute(parameter)) execute(parameter);
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Überführt Aufrufe aus Engine-Threads in den UI-Thread.</summary>
public interface IUiDispatcher
{
    void Post(Action action);
    /// <summary>Prüfsignal mit derselben Priorität wie Benutzereingaben.</summary>
    void PostInput(Action action) => Post(action);
    /// <summary>Anzeigeaktualisierung unterhalb der Eingabepriorität; einfache Hosts führen sofort aus.</summary>
    void PostBackground(Action action) => Post(action);
    /// <summary>Folgeauftrag nach einer kurzen Anzeigepause. Hosts ohne Ereignisschleife brauchen keine Pause.</summary>
    void PostBackground(Action action, TimeSpan delay) => PostBackground(action);
}

/// <summary>Führt sofort aus (Tests, Konsolen).</summary>
public sealed class ImmediateDispatcher : IUiDispatcher
{
    private readonly object _gate = new();
    private readonly Queue<Action> _background = new();
    private bool _draining;

    public static ImmediateDispatcher Instance { get; } = new();

    public void Post(Action action)
    {
        lock (_gate) action();
    }

    public void PostBackground(Action action)
    {
        lock (_gate)
        {
            _background.Enqueue(action);
            if (_draining) return;
            _draining = true;
            try { while (_background.TryDequeue(out var next)) next(); }
            finally { _draining = false; }
        }
    }
}

/// <summary>Nutzt den SynchronizationContext des UI-Threads (WPF: DispatcherSynchronizationContext).</summary>
public sealed class SynchronizationContextDispatcher(SynchronizationContext context) : IUiDispatcher
{
    public static IUiDispatcher FromCurrent()
        => SynchronizationContext.Current is { } ctx ? new SynchronizationContextDispatcher(ctx) : ImmediateDispatcher.Instance;

    public void Post(Action action) => context.Post(_ => action(), null);
}

/// <summary>Choice made before unsaved editor contents are replaced.</summary>
public enum UnsavedProjectDecision { Save, Discard, Cancel }

/// <summary>Dateiauswahl und Projektbestätigung – in WPF über Standarddialoge, in Tests ersetzt.</summary>
public sealed record NewProjectRequest(string Name, string? TemplatePath = null);

public interface IFileDialogService
{
    /// <summary>Ask before replacing a dirty editor project. Missing UI defaults to preserving the project.</summary>
    UnsavedProjectDecision AskSaveProjectChanges() => UnsavedProjectDecision.Cancel;
    NewProjectRequest? ChooseNewProject() => new("Neues Projekt");
    string? OpenProject();
    string? SaveProject(string suggestedName);
    void ShowError(string message);

    /// <summary>Datei mit der zugeordneten Anwendung öffnen (z. B. VI in LabVIEW).</summary>
    void OpenExternal(string path);

    /// <summary>Beliebige Datei wählen (Filter im Format „Text|*.ext|…“), z. B. für den Kurvenimport.</summary>
    string? OpenFile(string title, string filter) => null;
    string? OpenFolder(string title) => null;
    bool ConfirmReplace(string message) => false;

    /// <summary>Speicherort wählen (z. B. Konfigurationssicherung).</summary>
    string? SaveFile(string title, string filter, string suggestedName) => null;
}
