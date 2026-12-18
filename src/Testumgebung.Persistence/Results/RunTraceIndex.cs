using System.Collections;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Testumgebung.Persistence.Results;

public sealed record TraceFilter(IReadOnlySet<string>? Kinds = null, string? Text = null, string? Path = null,
    string? Variable = null, string? Resource = null, string? Node = null, bool VariableHistory = false, string? VariableGroup = null, string? VariableGroupId = null);

public sealed record TraceRow(int Index, string Time, string Delta, string Kind, string Node, string Path, string Text, string Json,
    string Variable, string Resource, bool IsProblem, string VariableGroup = "", string VariableGroupId = "", string Program = "", string Version = "");

/// <summary>Index of complete UTF-8 lines; row objects are created only when requested.</summary>
public sealed class RunTraceIndex
{
    private readonly record struct Position(long Offset, int Length);
    private readonly List<Position> _positions = [];
    private readonly HashSet<string> _kinds = new(StringComparer.Ordinal);
    private string _program = "";
    private readonly List<(int Index, string Version)> _versions = [];
    public string FilePath { get; }
    public int Count => _positions.Count;
    public IReadOnlyCollection<string> Kinds => _kinds;
    private static readonly JsonSerializerOptions DisplayJson = new() { WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private RunTraceIndex(string path) => FilePath = path;
    private FileStream Open() => new(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static RunTraceIndex Build(string path, CancellationToken token = default, IProgress<double>? progress = null)
    {
        var index = new RunTraceIndex(path);
        using var stream = index.Open();
        var limit = stream.Length;
        var buffer = new byte[64 * 1024];
        long position = 0, lineStart = 0;
        while (position < limit)
        {
            token.ThrowIfCancellationRequested();
            var count = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, limit - position));
            if (count == 0) break;
            for (var i = 0; i < count; i++)
            {
                if (buffer[i] != (byte)'\n') continue;
                var length = position + i - lineStart;
                if (length is > 0 and <= int.MaxValue) index._positions.Add(new(lineStart, (int)length));
                lineStart = position + i + 1;
            }
            position += count;
            progress?.Report(limit == 0 ? 1 : (double)position / limit * 0.5);
        }
        // Discover event kinds without retaining JSON objects.
        using var scan = index.Open();
        for (var i = 0; i < index.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            using var document = index.Read(scan, i);
            if (document is not null) index.ScanMetadata(document.RootElement, i);
            if ((i & 4095) == 0) progress?.Report(0.5 + 0.5 * i / Math.Max(1, index.Count));
        }
        progress?.Report(1);
        return index;
    }

    private void ScanMetadata(JsonElement root, int index)
    {
        var kind = Field(root, "k");
        _kinds.Add(kind);
        if (index == 0 && kind == "header" && root.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object)
        {
            var previousVersion = StringField(metadata, "VersionBeforeSnapshot");
            if (metadata.TryGetProperty("Lauf", out var run)) metadata = run;
            _program = StringField(metadata, "Program");
            _versions.Add((index, previousVersion.Length == 0 ? StringField(metadata, "Version") : previousVersion));
        }
        if (kind == "VersionActivated") _versions.Add((index, StringField(Data(root), "ToVersion")));
    }

    private static string StringField(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private string VersionAt(int index) => _versions.LastOrDefault(version => version.Index <= index).Version ?? "";

    /// <summary>Copy a fixed snapshot ending at the last complete newline, even if a writer is still running.</summary>
    public static void CopyCompletePrefix(string path, Stream destination)
    {
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[64 * 1024];
        var length = LastCompleteOffset(source, buffer);
        source.Position = 0;
        while (length > 0)
        {
            var count = (int)Math.Min(length, buffer.Length);
            source.ReadExactly(buffer.AsSpan(0, count));
            destination.Write(buffer, 0, count);
            length -= count;
        }
    }

    public static void ExportZip(string source, string destination)
    {
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Die Quelldatei darf nicht überschrieben werden.", nameof(destination));
        using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create);
        using var entry = zip.CreateEntry(Path.GetFileName(source)).Open();
        CopyCompletePrefix(source, entry);
    }

    private static long LastCompleteOffset(FileStream source, byte[] buffer)
    {
        var offset = source.Length;
        while (offset > 0)
        {
            var count = (int)Math.Min(offset, buffer.Length);
            offset -= count;
            source.Position = offset;
            source.ReadExactly(buffer.AsSpan(0, count));
            var newline = Array.LastIndexOf(buffer, (byte)'\n', count - 1, count);
            if (newline >= 0) return offset + newline + 1;
        }
        return 0;
    }

    private JsonDocument? Read(FileStream stream, int index)
    {
        var position = _positions[index];
        // Malformed external input must not allocate a huge individual object.
        if (position.Length > 8 * 1024 * 1024) return null;
        var bytes = new byte[position.Length];
        stream.Position = position.Offset;
        try
        {
            stream.ReadExactly(bytes);
            return JsonDocument.Parse(bytes);
        }
        catch (JsonException) { return null; }
        catch (EndOfStreamException) { return null; }
    }

    private static string Field(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText() : "";

    private static JsonElement Data(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) ? data : root;

    private static DateTimeOffset? Time(JsonElement root)
        => DateTimeOffset.TryParse(Field(root, "t"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    private static bool Contains(string value, string? search)
        => string.IsNullOrWhiteSpace(search) || value.Contains(search, StringComparison.OrdinalIgnoreCase);

    private static bool Matches(JsonElement root, TraceFilter filter)
    {
        var kind = Field(root, "k");
        var data = Data(root);
        if (filter.Kinds is { Count: > 0 } kinds && !kinds.Contains(kind)) return false;
        if (!Contains(StringField(root, "path"), filter.Path) || !Contains(Field(data, "Resource"), filter.Resource)) return false;
        if (!string.IsNullOrWhiteSpace(filter.Node) && !string.Equals(StringField(root, "node"), filter.Node, StringComparison.Ordinal)) return false;
        if (filter.VariableHistory && kind != "variable") return false;
        if (!VariableMatches(data, filter)) return false;
        return string.IsNullOrWhiteSpace(filter.Text) || Contains(JsonSerializer.Serialize(root, DisplayJson), filter.Text);
    }

    private static bool VariableMatches(JsonElement data, TraceFilter filter)
    {
        if (string.IsNullOrWhiteSpace(filter.Variable)) return true;
        if (filter.VariableHistory) return SameVariable(data, filter);
        if (Contains(Field(data, "Name"), filter.Variable)) return true;
        return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("Values", out var values) &&
            values.ValueKind == JsonValueKind.Object && values.EnumerateObject().Any(property => Contains(property.Name, filter.Variable));
    }

    private static bool SameVariable(JsonElement data, TraceFilter filter)
        => string.Equals(Field(data, "Name"), filter.Variable, StringComparison.Ordinal) && SameVariableOwner(data, filter);

    private static bool SameVariableOwner(JsonElement data, TraceFilter filter)
    {
        if (filter.VariableGroupId is { Length: > 0 } id)
            return string.Equals(GroupIdentity(data), id, StringComparison.Ordinal);
        // Old recordings lack an ID. Keep their display-name fallback, but do not merge them with identified groups.
        if (filter.VariableGroupId is not null && GroupIdentity(data).Length != 0) return false;
        return string.IsNullOrEmpty(filter.VariableGroup) || string.Equals(Field(data, "Group"), filter.VariableGroup, StringComparison.Ordinal);
    }

    private static string GroupIdentity(JsonElement data)
        => data.ValueKind == JsonValueKind.Object && data.TryGetProperty("GroupId", out var id) && id.ValueKind == JsonValueKind.String
            ? id.GetString() ?? "" : "";

    public TraceRows Filter(TraceFilter filter, CancellationToken token = default, IProgress<double>? progress = null)
    {
        if (filter == new TraceFilter()) return new(this, null);
        var selected = new List<int>();
        using var stream = Open();
        for (var i = 0; i < Count; i++)
        {
            token.ThrowIfCancellationRequested();
            using var document = Read(stream, i);
            if (document is not null && Matches(document.RootElement, filter)) selected.Add(i);
            if ((i & 4095) == 0) progress?.Report((double)i / Math.Max(1, Count));
        }
        progress?.Report(1);
        return new(this, selected.ToArray());
    }

    internal int NextProblem(int[]? selected, int after, CancellationToken token)
    {
        using var stream = Open();
        var count = selected?.Length ?? Count;
        for (var i = after + 1; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            using var document = Read(stream, selected?[i] ?? i);
            if (document is null) continue;
            var root = document.RootElement;
            var data = Data(root);
            if (IsProblem(Field(root, "k"), data, Field(data, "Message") + " " + Field(data, "Status"))) return i;
        }
        return -1;
    }

    public TraceRow Row(int index)
    {
        using var stream = Open();
        using var document = Read(stream, index);
        if (document is null) return new(index, "", "", "Ungültige Zeile", "", "", "", "", "", "", false);
        var root = document.RootElement;
        var data = Data(root);
        var time = Time(root);
        using var previous = index > 0 ? Read(stream, index - 1) : null;
        var delta = previous is not null && time is { } current && Time(previous.RootElement) is { } before
            ? (current - before).TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture) + " ms" : "";
        var kind = Field(root, "k");
        var json = JsonSerializer.Serialize(root, DisplayJson);
        var summary = Field(data, "Message");
        if (summary.Length == 0) summary = Field(data, "Text");
        if (summary.Length == 0) summary = JsonSerializer.Serialize(data);
        if (summary.Length > 500) summary = summary[..500] + "…";
        return new(index, Field(root, "t"), delta, kind, StringField(root, "node"), StringField(root, "path"), summary, json,
            Field(data, "Name"), Field(data, "Resource"), IsProblem(kind, data, summary), Field(data, "Group"), GroupIdentity(data), _program, VersionAt(index));
    }

    private static bool IsProblem(string kind, JsonElement data, string text)
        => kind is "OperatorAbortRequested" or "ExitGroupAborted" || Field(data, "Rating") is "Error" or "Fail" ||
            Contains(text, "Notabschaltung") || Contains(text, "ERROR") || Contains(text, "FAIL");
}

/// <summary>Read-only non-generic IList supports WPF list virtualization without enumerating all row objects.</summary>
public sealed class TraceRows(RunTraceIndex index, int[]? selected) : IList
{
    public int Count => selected?.Length ?? index.Count;
    public event Action<string>? ReadFailed;
    public object? this[int item] { get => ReadRow(selected?[item] ?? item); set => throw new NotSupportedException(); }

    private TraceRow ReadRow(int rowIndex)
    {
        try { return index.Row(rowIndex); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Lazy access happens on the UI thread, outside the viewer's background-work error handler.
            var message = "Aufzeichnungsdatei nicht verfügbar: " + ex.Message;
            ReadFailed?.Invoke(message);
            return new(rowIndex, "", "", "Datei nicht verfügbar", "", "", message, "", "", "", false);
        }
    }
    public bool IsReadOnly => true;
    public bool IsFixedSize => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;
    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int item, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int item) => throw new NotSupportedException();
    public bool Contains(object? value) => IndexOf(value) >= 0;
    public int IndexOf(object? value) => value is TraceRow row
        ? selected is null ? row.Index : Array.BinarySearch(selected, row.Index) is var position && position >= 0 ? position : -1
        : -1;
    public void CopyTo(Array array, int start) { for (var i = 0; i < Count; i++) array.SetValue(this[i], start + i); }
    public IEnumerator GetEnumerator() { for (var i = 0; i < Count; i++) yield return this[i]; }
    public int NextProblem(int after, CancellationToken token = default) => index.NextProblem(selected, after, token);
}
