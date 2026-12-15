using Testumgebung.Domain.Definitions;
using Testumgebung.Domain.Code;
using Testumgebung.Engine.Blocks;

namespace Testumgebung.Persistence;

/// <summary>Portable group-library exchange using the same versioned project format and embedded view files.</summary>
public static class GroupBlockTransfer
{
    public static string Export(TestDefinition source, string groupId)
    {
        var root = source.GroupLibrary.SingleOrDefault(block => block.Id == groupId)
            ?? throw new ArgumentException("Gruppenbaustein fehlt.");
        var prefix = "transfer-" + Guid.NewGuid().ToString("N");
        var subset = new TestDefinition(root.Id, root.Version, new(prefix + "-init", "Init"), new(prefix + "-loop", "Loop"), new(prefix + "-end", "Finalization"));
        CollectGroups(source, root, subset.GroupLibrary);
        var steps = subset.GroupLibrary.SelectMany(block => block.Body.Descendants().OfType<StepDefinition>()).ToArray();
        foreach (var id in steps.Where(step => step.BlockType == BlockCatalog.LibraryBlock).Select(step => step.Parameters.GetValueOrDefault("Baustein")).Distinct())
            subset.Library.Add(source.Library.SingleOrDefault(block => block.Id == id) ?? throw new ProjectFormatException($"Codebaustein '{id}' fehlt."));
        if (subset.Library.Count != 0 || steps.Any(step => step.BlockType == BlockCatalog.Code)) subset.Assemblies.AddRange(source.Assemblies);
        foreach (var name in steps.Select(step => step.OperatorView).Where(name => !string.IsNullOrEmpty(name)).Distinct(StringComparer.OrdinalIgnoreCase))
            subset.OperatorViews.Add(source.OperatorViews.SingleOrDefault(view => OperatorViewValidation.SameName(view.Name, name))
                ?? throw new ProjectFormatException($"Werkeransicht '{name}' fehlt."));
        return new ProjectSerializer().Serialize(new(subset));
    }

    private static void CollectGroups(TestDefinition source, GroupBlockDefinition root, List<GroupBlockDefinition> groups)
    {
        if (groups.Any(block => block.Id == root.Id)) return;
        groups.Add(root);
        foreach (var id in root.Body.Descendants().OfType<StepDefinition>().Where(step => step.BlockType == BlockCatalog.GroupBlock)
            .Select(step => step.Parameters.GetValueOrDefault("Baustein")))
            CollectGroups(source, source.GroupLibrary.SingleOrDefault(block => block.Id == id)
                ?? throw new ProjectFormatException($"Gruppenbaustein '{id}' fehlt."), groups);
    }

    /// <summary>All conflicts are resolved before modifying the target. Declined view replacement leaves the target unchanged.</summary>
    public static GroupBlockDefinition Import(TestDefinition target, string json, Func<string, bool> confirmReplace)
    {
        var package = new ProjectSerializer().Deserialize(json).Definition;
        var root = package.GroupLibrary.SingleOrDefault(block => block.Id == package.Name)
            ?? throw new ProjectFormatException("Gruppenbaustein-Export enthält keinen Hauptbaustein.");
        EnsureNoBlockConflicts(target, package);
        var views = new List<OperatorViewDefinition>(target.OperatorViews);
        foreach (var incoming in package.OperatorViews)
            MergeView(views, incoming, confirmReplace);
        var assemblies = new List<ManagedAssembly>(target.Assemblies);
        foreach (var assembly in package.Assemblies)
            MergeAssembly(assemblies, assembly);
        target.OperatorViews.Clear(); target.OperatorViews.AddRange(views);
        target.Assemblies.Clear(); target.Assemblies.AddRange(assemblies);
        target.Library.AddRange(package.Library);
        target.GroupLibrary.AddRange(package.GroupLibrary);
        return root;
    }

    private static void EnsureNoBlockConflicts(TestDefinition target, TestDefinition package)
    {
        foreach (var group in package.GroupLibrary)
        {
            if (target.GroupLibrary.Any(block => block.Id == group.Id)) throw new ProjectFormatException($"Gruppenbaustein '{group.Id}' existiert bereits.");
            foreach (var node in group.Body.Descendants().Prepend(group.Body))
                if (target.Find(node.Id) is not null) throw new ProjectFormatException($"Knoten-ID '{node.Id}' existiert bereits.");
        }
        foreach (var block in package.Library)
            if (target.Library.Any(existing => existing.Id == block.Id)) throw new ProjectFormatException($"Codebaustein '{block.Id}' existiert bereits.");
    }

    private static void MergeView(List<OperatorViewDefinition> views, OperatorViewDefinition incoming, Func<string, bool> confirm)
    {
        var index = views.FindIndex(view => OperatorViewValidation.SameName(view.Name, incoming.Name));
        if (index < 0) { views.Add(incoming); return; }
        if (SameFiles(views[index], incoming)) return;
        if (!confirm($"Werkeransicht '{incoming.Name}' existiert bereits mit anderem Inhalt. Ersetzen? Auch vorhandene Verwendungen nutzen dann diesen Stand."))
            throw new ProjectFormatException($"Import abgebrochen: Namenskonflikt bei Werkeransicht '{incoming.Name}'.");
        views[index] = incoming;
    }

    private static bool SameFiles(OperatorViewDefinition first, OperatorViewDefinition second)
        => first.Files.Count == second.Files.Count && first.Files.All(file => second.Files.Any(other => file.Path == other.Path && file.Data.AsSpan().SequenceEqual(other.Data)));

    private static void MergeAssembly(List<ManagedAssembly> assemblies, ManagedAssembly incoming)
    {
        var existing = assemblies.FirstOrDefault(assembly => OperatorViewValidation.SameName(assembly.Name, incoming.Name));
        if (existing is null) assemblies.Add(incoming);
        else if (!existing.Data.AsSpan().SequenceEqual(incoming.Data)) throw new ProjectFormatException($"DLL '{incoming.Name}' besitzt einen anderen Inhalt.");
    }
}
