using System.Text;
using System.Text.RegularExpressions;
using Testumgebung.Contracts;
using Testumgebung.Domain.Scopes;

namespace Testumgebung.Domain.Definitions;

/// <summary>Locally embedded, versioned HTML view; never a reference to a computer-specific directory.</summary>
public sealed record OperatorViewFile(string Path, byte[] Data);
public sealed record OperatorViewDefinition(string Name, IReadOnlyList<OperatorViewFile> Files);
public sealed record OperatorViewDiagnostic(string Path, string Message, bool IsWarning = false)
{
    public override string ToString() => string.IsNullOrEmpty(Path) ? Message : $"{Path}: {Message}";
}

public static partial class OperatorViewValidation
{
    public const string OpenBlockType = "werker.html.anzeigen";
    public const string WaitBlockType = "werker.html.warten";

    public static IEnumerable<string> ReferencedNames(StepDefinition step)
    {
        if (step.OperatorView is { Length: > 0 } assigned) yield return assigned;
        if (step.BlockType == OpenBlockType && step.Parameters.GetValueOrDefault("Ansicht") is { Length: > 0 } selected
            && !SameName(selected, step.OperatorView)) yield return selected;
    }

    public const int MaximumFileBytes = 5 * 1024 * 1024;
    public const int MaximumViewBytes = 20 * 1024 * 1024;
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".html", ".css", ".js", ".mjs", ".json", ".svg", ".png", ".jpg", ".jpeg", ".webp", ".gif", ".woff2", ".woff", ".ttf" };

    public static bool ValidName(string? name) => !string.IsNullOrWhiteSpace(name) && name == name.Trim();

    public static IReadOnlyList<OperatorViewDiagnostic> Validate(OperatorViewDefinition view)
    {
        var issues = new List<OperatorViewDiagnostic>();
        if (!ValidName(view.Name)) issues.Add(new("", "Name der Werkeransicht fehlt oder enthält äußere Leerzeichen."));
        if (view.Files is null) { issues.Add(new("", "Dateiliste fehlt.")); return issues; }
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var file in view.Files)
        {
            ValidateFile(file, paths, issues);
            total += file?.Data?.LongLength ?? 0;
        }
        if (!view.Files.Any(file => file?.Path == "index.html")) issues.Add(new("index.html", "Einstiegsdatei im Wurzelordner fehlt."));
        if (total > MaximumViewBytes) issues.Add(new("", "Werkeransicht überschreitet 20 MB."));
        foreach (var path in paths.Where(path => HasFileParent(path, paths)))
            issues.Add(new(path, "Datei- und Ordnerpfade überschneiden sich."));
        return issues;
    }

    private static void ValidateFile(OperatorViewFile? file, HashSet<string> paths, List<OperatorViewDiagnostic> issues)
    {
        if (file is null || !ValidPath(file.Path)) { issues.Add(new(file?.Path ?? "", "Ungültiger relativer Dateipfad.")); return; }
        if (!paths.Add(file.Path)) issues.Add(new(file.Path, "Dateipfad ist mehrfach vorhanden."));
        if (!Extensions.Contains(Path.GetExtension(file.Path))) issues.Add(new(file.Path, "Dateiendung ist nicht erlaubt."));
        if (file.Data is null) { issues.Add(new(file.Path, "Dateiinhalt fehlt.")); return; }
        if (file.Data.Length > MaximumFileBytes) issues.Add(new(file.Path, "Datei überschreitet 5 MB."));
        if (file.Data.Length <= MaximumFileBytes && HasExternalReference(file))
            issues.Add(new(file.Path, "Absoluter externer Verweis; Netzwerkzugriff wird in der HTML-Laufzeit blockiert.", true));
    }

    public static bool ValidPath(string? path)
        => !string.IsNullOrEmpty(path) && path.Split('/').All(ValidSegment);

    private static bool ValidSegment(string segment)
    {
        if (segment.Length == 0 || segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' ')) return false;
        if (segment.Any(c => char.IsControl(c) || "\\:<>|\"?*#%".Contains(c))) return false;
        return !ReservedName().IsMatch(segment);
    }

    private static bool HasFileParent(string path, HashSet<string> paths)
    {
        for (var index = path.IndexOf('/'); index >= 0; index = path.IndexOf('/', index + 1))
            if (paths.Contains(path[..index])) return true;
        return false;
    }

    private static bool HasExternalReference(OperatorViewFile file)
        => Path.GetExtension(file.Path).ToLowerInvariant() is ".html" or ".css" or ".js" or ".mjs"
            && ExternalReference().IsMatch(Encoding.UTF8.GetString(file.Data));

    [GeneratedRegex(@"(?:https?://|[""'`(=]\s*//[A-Za-z0-9]|(?<!:)//[A-Za-z0-9][A-Za-z0-9.-]*(?:[/:?]|\.[A-Za-z]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExternalReference();

    [GeneratedRegex(@"^(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedName();

    public static bool SameName(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<string> Errors(TestDefinition definition)
        => StructuralErrors(definition).Concat(BlockErrors(definition));

    // Invalid resources and explicit H1 assignments are format errors.
    // H3 block settings, like other editable parameters, are checked before execution,
    // not on deserialization of an unfinished project.
    public static IEnumerable<string> StructuralErrors(TestDefinition definition)
    {
        foreach (var view in definition.OperatorViews)
            foreach (var issue in Validate(view).Where(issue => !issue.IsWarning))
                yield return $"Werkeransicht '{view.Name}': {issue}";
        foreach (var duplicate in definition.OperatorViews.GroupBy(view => view.Name, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
            yield return $"Werkeransicht '{duplicate.Key}' ist mehrfach vorhanden.";
        if (Missing(definition, definition.ProgramOperatorView))
            yield return $"Programm: Werkeransicht '{definition.ProgramOperatorView}' fehlt.";
        foreach (var step in definition.AllNodes().OfType<StepDefinition>().Where(step => Missing(definition, step.OperatorView)))
            yield return $"Schritt '{step.Name}' ({step.Id}): Werkeransicht '{step.OperatorView}' fehlt.";
    }

    private static IEnumerable<string> BlockErrors(TestDefinition definition)
    {
        foreach (var step in definition.AllNodes().OfType<StepDefinition>())
        {
            if (step.BlockType == OpenBlockType)
            {
                var selected = step.Parameters.GetValueOrDefault("Ansicht");
                if (string.IsNullOrWhiteSpace(selected))
                    yield return $"Schritt '{step.Name}' ({step.Id}): Werkeransicht auswählen.";
                else if (!SameName(selected, step.OperatorView) && Missing(definition, selected))
                    yield return $"Schritt '{step.Name}' ({step.Id}): Werkeransicht '{selected}' fehlt.";
            }
            if (step.BlockType == WaitBlockType)
                foreach (var error in WaitMappingErrors(definition, step)) yield return error;
        }
    }

    private static IEnumerable<string> WaitMappingErrors(TestDefinition definition, StepDefinition step)
    {
        var scope = MappingScope(definition, step.Id);
        var targets = (step.Parameters.GetValueOrDefault("Zuordnung") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('=', 2)[0].Trim()).Distinct(StringComparer.Ordinal);
        foreach (var target in targets)
            if (!scope.TryLookup(target, out _, out _))
                yield return $"Schritt '{step.Name}' ({step.Id}): Zielvariable '{target}' ist nicht erreichbar.";
        var received = step.Parameters.GetValueOrDefault("Erhalten")?.Trim();
        if (!string.IsNullOrEmpty(received) && (!scope.TryLookup(received, out var variable, out _) || variable.Type != VarType.Bool))
            yield return $"Schritt '{step.Name}' ({step.Id}): Zielvariable '{received}' muss eine erreichbare Boolvariable sein.";
    }

    // Model the same lexical scopes as execution, including the isolated
    // port scope of a reusable block. Use defaults: project validation must
    // not evaluate or reject unrelated variable initializers here.
    private static Scope MappingScope(TestDefinition definition, string nodeId)
    {
        Scope? scope = null;
        if (definition.OwningGroupBlock(nodeId) is { } block)
        {
            scope = new Scope(block.Name, null, isInterfaceBoundary: true);
            foreach (var port in block.Ports)
                DefineMappingVariable(scope, port.Name, port.Type);
        }
        foreach (var group in definition.AncestorsOf(nodeId))
        {
            scope = new Scope(group.Name, scope, group.IsInterfaceBoundary);
            foreach (var variable in group.Variables)
                DefineMappingVariable(scope, variable.Name, variable.Type);
        }
        return scope ?? new Scope("Werkeransicht", null);
    }

    private static void DefineMappingVariable(Scope scope, string name, VarType type)
    {
        if (!Scope.IsSystemVariable(name) && !name.Contains('/') && !scope.TryGetLocal(name, out _))
            scope.Define(name, type);
    }

    private static bool Missing(TestDefinition definition, string? name)
        => !string.IsNullOrEmpty(name) && !definition.OperatorViews.Any(view => SameName(view.Name, name));

    public static IEnumerable<string> Warnings(TestDefinition definition)
    {
        foreach (var view in definition.OperatorViews)
        {
            foreach (var issue in Validate(view).Where(issue => issue.IsWarning)) yield return $"Werkeransicht '{view.Name}': {issue}";
            if (Uses(definition, view.Name).Count != 0 && !HasBridgeReference(view))
                yield return $"Werkeransicht '{view.Name}': Keine JavaScript-Brückenfunktion gefunden.";
        }
    }

    private static bool HasBridgeReference(OperatorViewDefinition view)
        => view.Files.Any(file => Path.GetExtension(file.Path).ToLowerInvariant() is ".html" or ".js" or ".mjs"
            && Encoding.UTF8.GetString(file.Data).Contains("testumgebung.", StringComparison.Ordinal));

    public static IReadOnlyList<string> Uses(TestDefinition definition, string name)
    {
        var uses = new List<string>();
        if (SameName(definition.ProgramOperatorView, name)) uses.Add("Programmweite Ansicht");
        uses.AddRange(definition.AllNodes().OfType<StepDefinition>().Where(step => ReferencedNames(step).Any(reference => SameName(reference, name)))
            .Select(step => $"{step.Name} ({step.Id})"));
        return uses;
    }
}
