using System.Collections.ObjectModel;
using Testumgebung.Persistence.Results;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Presentation.ViewModels;

public sealed class TraceKindChoice(string name) : ObservableObject
{
    private bool _selected;
    public string Name { get; } = name;
    public bool Selected { get => _selected; set => SetProperty(ref _selected, value); }
}

public sealed class RunTraceViewerViewModel : ObservableObject, IDisposable
{
    private RunTraceIndex? _index;
    private TraceRows? _rows;
    private TraceRow? _selected;
    private CancellationTokenSource? _work;
    private string? _error;
    private bool _busy;
    private double _progress;
    private string _text = "", _path = "", _variable = "", _resource = "", _node = "";
    private bool _history;
    private string? _historyGroup, _historyGroupId;

    public RunTraceViewerViewModel(string filePath) => FilePath = filePath;
    public string FilePath { get; }
    public ObservableCollection<TraceKindChoice> Kinds { get; } = [];
    public TraceRows? Rows
    {
        get => _rows;
        private set
        {
            if (ReferenceEquals(_rows, value)) return;
            if (_rows is not null) _rows.ReadFailed -= RowReadFailed;
            if (value is not null) value.ReadFailed += RowReadFailed;
            SetProperty(ref _rows, value);
        }
    }

    private void RowReadFailed(string message) => Error = message;
    public TraceRow? Selected { get => _selected; set => SetProperty(ref _selected, value); }
    public bool Busy { get => _busy; private set => SetProperty(ref _busy, value); }
    public double Progress { get => _progress; private set => SetProperty(ref _progress, value); }
    public string? Error { get => _error; private set => SetProperty(ref _error, value); }
    public string TextFilter { get => _text; set => SetProperty(ref _text, value); }
    public string PathFilter { get => _path; set => SetProperty(ref _path, value); }
    public string VariableFilter { get => _variable; set { if (SetProperty(ref _variable, value)) { _history = false; _historyGroup = _historyGroupId = null; } } }
    public string ResourceFilter { get => _resource; set => SetProperty(ref _resource, value); }
    public string NodeFilter { get => _node; set => SetProperty(ref _node, value); }

    private TraceFilter CurrentFilter()
    {
        var kinds = Kinds.Where(kind => kind.Selected).Select(kind => kind.Name).ToHashSet(StringComparer.Ordinal);
        return new(kinds.Count == 0 ? null : kinds, Empty(TextFilter), Empty(PathFilter), Empty(VariableFilter),
            Empty(ResourceFilter), Empty(NodeFilter), _history, _historyGroup, _historyGroupId);
    }

    private static string? Empty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    public async Task LoadAsync()
    {
        if (Busy) return;
        var filter = CurrentFilter();
        await WorkAsync(async (token, progress) =>
        {
            var index = await Task.Run(() => RunTraceIndex.Build(FilePath, token, progress), token);
            var rows = await Task.Run(() => index.Filter(filter, token, progress), token);
            _index = index;
            Kinds.Clear();
            foreach (var name in index.Kinds.Order(StringComparer.Ordinal))
                Kinds.Add(new(name) { Selected = filter.Kinds?.Contains(name) == true });
            Rows = rows;
            Selected = null;
        });
    }

    public async Task ApplyFilterAsync()
    {
        if (Busy || _index is not { } index) return;
        var filter = CurrentFilter();
        await WorkAsync(async (token, progress) =>
        {
            Rows = await Task.Run(() => index.Filter(filter, token, progress), token);
            Selected = null;
        });
    }

    public Task OnlyStepAsync()
    {
        if (Selected is { Node.Length: > 0 } selected) NodeFilter = selected.Node;
        return ApplyFilterAsync();
    }

    public Task VariableHistoryAsync()
    {
        if (Selected is { Variable.Length: > 0 } selected)
        {
            TextFilter = PathFilter = ResourceFilter = NodeFilter = "";
            foreach (var kind in Kinds) kind.Selected = false;
            VariableFilter = selected.Variable;
            _history = true;
            _historyGroup = selected.VariableGroup;
            _historyGroupId = selected.VariableGroupId;
        }
        return ApplyFilterAsync();
    }

    public async Task<int> NextProblemAsync(int after)
    {
        if (Busy || Rows is not { } rows) return -1;
        var next = -1;
        await WorkAsync(async (token, _) => next = await Task.Run(() => rows.NextProblem(after, token), token));
        return next;
    }

    public async Task ExportZipAsync(string destination)
    {
        if (Busy) return;
        await WorkAsync(async (token, _) => await Task.Run(() => RunTraceIndex.ExportZip(FilePath, destination), token));
    }

    private async Task WorkAsync(Func<CancellationToken, IProgress<double>, Task> work)
    {
        using var cancellation = new CancellationTokenSource();
        _work = cancellation;
        Busy = true;
        Error = null;
        Progress = 0;
        var progress = new Progress<double>(value => { if (ReferenceEquals(_work, cancellation)) Progress = value; });
        try { await work(cancellation.Token, progress); Progress = 1; }
        catch (OperationCanceledException) { Error = "Abgebrochen."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Error = ex.Message; }
        finally { _work = null; Busy = false; }
    }

    public void Cancel() => _work?.Cancel();
    public void Dispose()
    {
        Cancel();
        if (_rows is not null) _rows.ReadFailed -= RowReadFailed;
    }
}
