using System.Text;
using System.Text.Json;
using Testumgebung.Domain.Definitions;
using Testumgebung.Persistence;

namespace Testumgebung.Cli;

public static class OperatorViewCommand
{
    public static int Execute(string[] args)
    {
        try
        {
            var options = Parse(args);
            var serializer = new ProjectSerializer();
            var project = serializer.Load(options.Project);
            if (options.Import) Import(options, project, serializer);
            else Export(options, project);
            return 0;
        }
        catch (Exception ex) when (ex is ProjectFormatException or IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException)
        {
            Console.Error.WriteLine("Werkeransicht: " + ex.Message);
            return 2;
        }
    }

    private sealed record Options(bool Import, string Project, string Name, string Folder, bool Preview);

    private static Options Parse(string[] args)
    {
        if (args.Length < 2 || args[1] is not ("import" or "export"))
            throw new ArgumentException("werkeransicht import oder export erwartet.");
        var import = args[1] == "import";
        var fields = ReadOptions(args);
        var folderOption = import ? "--quelle" : "--ziel";
        var allowed = new HashSet<string>(["--projekt", "--ansicht", folderOption], StringComparer.Ordinal);
        if (!import) allowed.Add("--mit-vorschau");
        if (fields.Keys.Any(key => !allowed.Contains(key))) throw new ArgumentException("Unbekannte Option für werkeransicht.");
        return new(import, Required(fields, "--projekt"), Required(fields, "--ansicht"), Required(fields, folderOption), fields.ContainsKey("--mit-vorschau"));
    }

    private static Dictionary<string, string> ReadOptions(string[] args)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 2; i < args.Length; i++)
        {
            var key = args[i];
            if (!key.StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Option erwartet: {key}");
            var value = key == "--mit-vorschau" ? "true" : NextValue(args, ref i);
            if (!result.TryAdd(key, value)) throw new ArgumentException($"Doppelte Option: {key}");
        }
        return result;
    }

    private static string NextValue(string[] args, ref int index)
    {
        if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index]) || args[index].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException("Optionswert fehlt.");
        return args[index];
    }

    private static string Required(Dictionary<string, string> fields, string key)
        => fields.TryGetValue(key, out var value) ? value : throw new ArgumentException($"Option {key} fehlt.");

    private static void Import(Options options, TestProject project, ProjectSerializer serializer)
    {
        var existing = project.Definition.OperatorViews.FindIndex(view => OperatorViewValidation.SameName(view.Name, options.Name));
        var name = existing < 0 ? options.Name : project.Definition.OperatorViews[existing].Name;
        var view = OperatorViewFolders.Import(name, options.Folder);
        foreach (var warning in OperatorViewValidation.Validate(view).Where(item => item.IsWarning))
            Console.WriteLine("Warnung: " + warning);
        if (existing < 0) project.Definition.OperatorViews.Add(view);
        else project.Definition.OperatorViews[existing] = view;
        serializer.Save(project, options.Project);
    }

    private static void Export(Options options, TestProject project)
    {
        var view = project.Definition.OperatorViews.SingleOrDefault(view => OperatorViewValidation.SameName(view.Name, options.Name))
            ?? throw new ArgumentException($"Werkeransicht '{options.Name}' fehlt.");
        if (options.Preview && view.Files.Any(file => OperatorViewFolders.IsPreviewFile(file.Path)))
            throw new ArgumentException("Ansicht enthält reservierte Vorschau-Dateinamen.");
        OperatorViewFolders.Export(view, options.Folder);
        if (options.Preview) AddPreview(options.Folder);
    }

    private static void AddPreview(string directory)
    {
        foreach (var file in new[] { OperatorViewFolders.MockFile, OperatorViewFolders.LiveExampleFile })
            File.Copy(Path.Combine(AppContext.BaseDirectory, "preview", file), Path.Combine(directory, file));
        var index = Path.Combine(directory, "index.html");
        var html = File.ReadAllBytes(index);
        var marker = Encoding.UTF8.GetBytes(OperatorViewFolders.PreviewMarker);
        var offset = PreviewOffset(html);
        File.WriteAllBytes(index, [.. html.AsSpan(0, offset), .. marker, .. html.AsSpan(offset)]);
    }

    private static int PreviewOffset(byte[] html)
    {
        var offset = html.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var text = Encoding.UTF8.GetString(html, offset, html.Length - offset);
        if (!text.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase)) return offset;
        var end = text.IndexOf('>');
        return end < 0 ? offset : offset + Encoding.UTF8.GetByteCount(text[..(end + 1)]);
    }
}
