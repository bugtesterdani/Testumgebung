using Testumgebung.Domain.Definitions;

namespace Testumgebung.Persistence;

/// <summary>Folder import/export never follows reparse points or overwrites existing files.</summary>
public static class OperatorViewFolders
{
    // Reserved root files are development tooling, never project resources.
    public const string MockFile = "testumgebung-mock.js";
    public const string LiveExampleFile = "testumgebung-live-example.json";
    public const string PreviewMarker = "<!-- testumgebung-preview --><script src=\"testumgebung-mock.js\"></script><!-- /testumgebung-preview -->";

    public static bool IsPreviewFile(string relative) =>
        relative.Equals(MockFile, StringComparison.OrdinalIgnoreCase) || relative.Equals(LiveExampleFile, StringComparison.OrdinalIgnoreCase);

    public static OperatorViewDefinition Import(string name, string directory)
    {
        var root = Path.GetFullPath(directory);
        RejectLink(root);
        var hasPreview = File.Exists(Path.Combine(root, MockFile));
        var files = new List<OperatorViewFile>();
        long total = 0;
        foreach (var path in Enumerate(root))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (IsPreviewFile(relative)) continue;
            using var input = File.OpenRead(path);
            if (input.Length > OperatorViewValidation.MaximumFileBytes) throw new ProjectFormatException($"{relative}: Datei überschreitet 5 MB.");
            total += input.Length;
            if (total > OperatorViewValidation.MaximumViewBytes) throw new ProjectFormatException("Werkeransicht überschreitet 20 MB.");
            var bytes = new byte[(int)input.Length];
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1) throw new IOException($"{relative}: Datei wurde während des Imports geändert.");
            if (hasPreview && relative == "index.html") bytes = RemovePreviewMarker(bytes);
            files.Add(new(relative, bytes));
        }
        var view = new OperatorViewDefinition(name, files.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray());
        RequireValid(view);
        return view;
    }

    private static byte[] RemovePreviewMarker(byte[] bytes)
    {
        var marker = System.Text.Encoding.UTF8.GetBytes(PreviewMarker);
        var index = bytes.AsSpan().IndexOf(marker);
        if (index < 0) return bytes;
        return [.. bytes.AsSpan(0, index), .. bytes.AsSpan(index + marker.Length)];
    }

    private static IEnumerable<string> Enumerate(string root)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(root))
        {
            RejectLink(entry);
            if (Directory.Exists(entry))
            {
                foreach (var file in Enumerate(entry)) yield return file;
            }
            else yield return entry;
        }
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Verknüpfungen sind nicht erlaubt: {path}");
    }

    public static void Export(OperatorViewDefinition view, string directory)
    {
        RequireValid(view);
        var root = Path.GetFullPath(directory);
        if (Directory.Exists(root))
        {
            RejectLink(root);
            if (Directory.EnumerateFileSystemEntries(root).Any()) throw new IOException("Export benötigt einen leeren Zielordner.");
        }
        else Directory.CreateDirectory(root);
        foreach (var file in view.Files)
        {
            var target = Path.Combine(root, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(file.Data);
        }
    }

    public static void RequireValid(OperatorViewDefinition view)
    {
        var errors = OperatorViewValidation.Validate(view).Where(issue => !issue.IsWarning).ToArray();
        if (errors.Length != 0) throw new ProjectFormatException(string.Join(Environment.NewLine, errors.Select(issue => issue.ToString())));
    }
}
