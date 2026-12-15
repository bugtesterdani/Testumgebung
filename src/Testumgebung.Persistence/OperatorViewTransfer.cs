using Testumgebung.Domain.Definitions;

namespace Testumgebung.Persistence;

/// <summary>Shared atomic name-conflict policy for transferring embedded views between projects.</summary>
public static class OperatorViewTransfer
{
    public static IReadOnlyList<OperatorViewDefinition> Merge(IEnumerable<OperatorViewDefinition> existing,
        IEnumerable<OperatorViewDefinition> incoming, Func<string, bool> confirmReplace)
    {
        var views = new List<OperatorViewDefinition>(existing);
        foreach (var view in incoming) MergeView(views, view, confirmReplace);
        return views;
    }

    public static IReadOnlyList<OperatorViewDefinition> Referenced(TestDefinition source, NodeDefinition node)
    {
        var nodes = node is GroupDefinition group ? group.Descendants().Prepend(node) : [node];
        return nodes.OfType<StepDefinition>().Select(step => step.OperatorView).Where(name => !string.IsNullOrEmpty(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(name => source.OperatorViews.SingleOrDefault(view => OperatorViewValidation.SameName(view.Name, name))
                ?? throw new ProjectFormatException($"Werkeransicht '{name}' fehlt.")).ToArray();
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

}
