namespace Testumgebung.Instruments;

/// <summary>Keep released numeric board identifiers quarantined until every old native operation has returned.</summary>
internal sealed class UlBoardRegistry
{
    private sealed class Board { internal int Leases; internal bool Closing, Released; }
    private readonly object _gate = new();
    private readonly Dictionary<int, Board> _boards = [];
    internal bool Contains(int board) { lock (_gate) return _boards.ContainsKey(board); }
    internal void Add(int board) { lock (_gate) _boards.Add(board, new()); }
    internal IDisposable Acquire(int board)
    {
        lock (_gate)
        {
            if (!_boards.TryGetValue(board, out var state) || state.Closing || state.Released)
                throw new InstrumentException("UL-Board durch Notabschaltung geschlossen.");
            state.Leases++;
            return new Lease(() => ReleaseLease(board, state));
        }
    }
    private void ReleaseLease(int board, Board state)
    {
        lock (_gate)
        {
            state.Leases--;
            if (state.Leases == 0 && state.Released) _boards.Remove(board);
        }
    }
    internal bool BeginClose(int board)
    {
        lock (_gate)
        {
            if (!_boards.TryGetValue(board, out var state) || state.Released) return false;
            if (state.Closing) throw new InstrumentException("UL-Boardfreigabe läuft bereits.");
            state.Closing = true;
            return true;
        }
    }
    internal void EndClose(int board, bool success)
    {
        lock (_gate)
        {
            var state = _boards[board];
            state.Closing = false;
            state.Released = success;
            if (success && state.Leases == 0) _boards.Remove(board);
        }
    }
    private sealed class Lease(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
