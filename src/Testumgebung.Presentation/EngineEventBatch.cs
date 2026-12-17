using System.Globalization;
using Testumgebung.Engine;

namespace Testumgebung.Presentation;

/// <summary>Nur transiente Anzeigen werden verdichtet. Jedes andere Ereignis bildet eine Ordnungsgrenze.</summary>
internal sealed class EngineEventBatch(bool backlog)
{
    private readonly List<object?> _items = [];
    private readonly Dictionary<(string Node, string Channel), int> _live = [];
    private int? _state;
    private int? _trace;
    private readonly Dictionary<string, int> _views = new(StringComparer.Ordinal);
    private Diagnostic? _diagnostic;
    private int _diagnosticCount;
    public void Add(object item)
    {
        if (item is Diagnostic diagnostic && backlog) { AddDiagnostic(diagnostic); return; }
        FlushDiagnostic();
        switch (item)
        {
            case LiveOutputReported live:
                AddLive(live);
                return;
            case StateChanged:
                Replace(ref _state, item);
                return;
            case TraceUpdated:
                Replace(ref _trace, item);
                return;
            case OperatorViewUpdated view:
                AddViewUpdate(view);
                return;
            default:
                Barrier();
                _items.Add(item);
                return;
        }
    }
    private void AddViewUpdate(OperatorViewUpdated next)
    {
        if (_views.TryGetValue(next.DisplayId, out var previous))
        {
            var before = (OperatorViewUpdated)_items[previous]!;
            if (next.Merge)
                next = next with { Json = TestRun.MergeViewObjects(before.Json, next.Json), Merge = before.Merge };
            _items[previous] = null;
        }
        _views[next.DisplayId] = _items.Count;
        _items.Add(next);
    }

    private void AddLive(LiveOutputReported next)
    {
        if (next.Update.Text.Length > 20000) next = next with { Update = next.Update with { Text = next.Update.Text[^20000..] } };
        var key = (next.NodeId, next.Update.Channel);
        if (_live.TryGetValue(key, out var index))
        {
            var before = ((LiveOutputReported)_items[index]!).Update;
            var update = next.Update;
            if (!update.Reset)
            {
                var text = before.Text + update.Text;
                next = next with { Update = update with
                {
                    Text = text.Length > 20000 ? text[^20000..] : text,
                    Percent = update.Percent ?? before.Percent,
                    Status = update.Status ?? before.Status,
                    Reset = before.Reset,
                } };
            }
            _items[index] = null;
        }
        _live[key] = _items.Count;
        _items.Add(next);
    }
    private void Replace(ref int? index, object item)
    {
        if (index is { } previous) _items[previous] = null;
        index = _items.Count;
        _items.Add(item);
    }
    private void AddDiagnostic(Diagnostic item)
    {
        if (_diagnostic is { } previous && (previous.NodeId != item.NodeId || previous.Message != item.Message || previous.RunId != item.RunId))
            FlushDiagnostic();
        Barrier();
        _diagnostic ??= item;
        _diagnosticCount++;
    }
    private void FlushDiagnostic()
    {
        if (_diagnostic is not { } item) return;
        _items.Add(_diagnosticCount == 1 ? item : item with { Message = item.Message + " (" + _diagnosticCount.ToString("N0", CultureInfo.GetCultureInfo("de-DE")) + "×)" });
        _diagnostic = null;
        _diagnosticCount = 0;
    }
    private void Barrier() { _live.Clear(); _views.Clear(); _state = null; _trace = null; }
    public IEnumerable<object> Items()
    {
        FlushDiagnostic();
        return _items.OfType<object>();
    }
}
