/**
 * @file
 * @brief Beschreibt die hierarchische Prüfstruktur, Variablen und Wiederholungen unabhängig von ihrer Ausführung.
 */

using Testumgebung.Contracts;
using Testumgebung.Domain.Expressions;
using Testumgebung.Domain.Scopes;

namespace Testumgebung.Domain.Definitions;

/// <summary>Element der hierarchischen Ablaufliste. Die Id bleibt beim Verschieben erhalten.</summary>
public abstract class NodeDefinition
{
    protected NodeDefinition(string id, string name)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Id erforderlich.", nameof(id));
        Id = id;
        Name = name;
    }

    public string Id { get; }
    public string Name { get; set; }
    public string? Description { get; set; }
    /// <summary>Deaktivierte Elemente bleiben definiert, werden aber einschließlich ihrer Kinder und Exit-Gruppe nicht betreten.</summary>
    public bool Disabled { get; set; }
    public BreakpointRule BreakpointRule { get; set; } = BreakpointRule.Default;
    public Dictionary<int, BreakpointRule> CodeBreakpointRules { get; } = [];


    /// <summary>Filter für Anzeige, Ergebnisdatei und Datenbank (null-Werte = erben).</summary>
    public global::Testumgebung.Domain.Storage.StorageSettings Storage { get; set; } = global::Testumgebung.Domain.Storage.StorageSettings.Inherit;

    public override string ToString() => $"{GetType().Name}({Id}: {Name})";
}

/// <summary>Variablendefinition einer Gruppe; Startwert wird bei jedem Gruppeneintritt gesetzt.</summary>
public sealed record VariableDefinition(string Name, VarType Type, object? Initial = null);

public enum RepeatMode
{
    /// <summary>Genau eine Iteration.</summary>
    Once,
    /// <summary>Feste Anzahl Iterationen.</summary>
    Count,
    /// <summary>Wiederholen, solange die Frist (ab Eintritt) nicht abgelaufen ist; Prüfung zwischen Iterationen.</summary>
    Duration,
    /// <summary>Vor jeder Iteration Ausdruck prüfen; wiederholen solange wahr.</summary>
    While,
    /// <summary>Nach jeder Iteration Ausdruck prüfen; wiederholen bis wahr.</summary>
    Until,
    /// <summary>Dauerhaft bis zum Werkerabbruch (Test Loop).</summary>
    Endless,
}

/// <summary>Wiederholungseinstellung einer Gruppe.</summary>
/// <param name="StopWithinIteration">
/// Nur Zeitspanne: Frist auch zwischen den Schritten einer Iteration prüfen – nach Ablauf werden die restlichen Schritte der
/// laufenden Iteration übersprungen (ein laufender Schritt wird nicht unterbrochen; Exit-Gruppe läuft). Standard: Frist nur
/// zwischen Iterationen (Abschnitt 15).
/// </param>
public sealed record Repetition(RepeatMode Mode, int Count = 1, TimeSpan Duration = default, string? Expression = null, bool StopWithinIteration = false)
{
    public static Repetition Once { get; } = new(RepeatMode.Once);
    public static Repetition Endless { get; } = new(RepeatMode.Endless);
    public static Repetition Times(int count) => new(RepeatMode.Count, Count: count);
    public static Repetition For(TimeSpan duration) => new(RepeatMode.Duration, Duration: duration);
    public static Repetition While(string expression) => new(RepeatMode.While, Expression: expression);
    public static Repetition Until(string expression) => new(RepeatMode.Until, Expression: expression);
}

/// <summary>Verhalten der Gruppenbewertung vor einer Wiederholung (setzt keine Variablen zurück).</summary>
public enum RepeatResultPolicy
{
    Keep,
    ResetToNResult,
}

/// <summary>Bewerteter oder unbewerteter Einzelschritt.</summary>
public sealed class StepDefinition(string id, string name, IStepAction action) : NodeDefinition(id, name)
{
    public IStepAction Action { get; set; } = action;
    public string? OperatorView { get; set; }

    /// <summary>Bausteintyp aus dem Katalog. null = nur im Code definiert (nicht als Projektdatei speicherbar).</summary>
    public string? BlockType { get; set; }

    /// <summary>Parameter des Bausteins als Text (typisierte Auswertung durch den Baustein).</summary>
    public Dictionary<string, string> Parameters { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Gruppe mit Variablen, Eintrittsbedingung, Wiederholung, optionaler Exit-Gruppe und Ressourcenlocks.
/// Bedingungen existieren ausschließlich an Gruppen.
/// </summary>
public sealed class GroupDefinition(string id, string name) : NodeDefinition(id, name)
{
    private string? _entryCondition;
    private Expression? _parsedCondition;

    public List<NodeDefinition> Children { get; } = [];
    public List<VariableDefinition> Variables { get; } = [];

    /// <summary>Eintrittsbedingung als typisierter Ausdruck; null = immer.</summary>
    public string? EntryCondition
    {
        get => _entryCondition;
        set
        {
            _parsedCondition = value is null ? null : Expression.Parse(value);
            _entryCondition = value;
        }
    }

    public Expression? ParsedEntryCondition => _parsedCondition;

    public Repetition Repetition { get; set; } = Repetition.Once;
    public RepeatResultPolicy ResultBeforeRepeat { get; set; } = RepeatResultPolicy.Keep;
    /// <summary>null = PC-Standard; 0 = aus; sonst eigene Grenze 10..1.000.000.</summary>
    public int? LoopWatchdogRounds { get; set; }

    /// <summary>Direkte Kinder gemeinsam starten und vor Wiederholung/Exit auf alle warten. Standard: nacheinander.</summary>
    public bool Parallel { get; set; }

    /// <summary>Exit-Gruppe: läuft nach allen regulären Wiederholungen bzw. beim Werkerabbruch.</summary>
    public GroupDefinition? ExitGroup { get; set; }

    /// <summary>Beim Eintritt atomar zu reservierende Ressourcen; Freigabe beim Verlassen (nach Exit).</summary>
    public List<string> Resources { get; } = [];

    /// <summary>Maximale Wartezeit auf Ressourcen; null = ohne Limit.</summary>
    public TimeSpan? ResourceTimeout { get; set; }

    /// <summary>Wiederverwendbarer Baustein: Namenssuche endet an dieser Grenze.</summary>
    public bool IsInterfaceBoundary { get; set; }

    /// <summary>Ein Durchlauf dieser Gruppe ist ein eigener Prüflingstest (Run) mit verpflichtender Kennung.</summary>
    public bool IsDutRun { get; set; }

    /// <summary>Variable mit der Prüflingskennung (bei <see cref="IsDutRun"/>).</summary>
    public string DutIdVariable { get; set; } = "Kennung";

    public GroupDefinition Add(params NodeDefinition[] nodes)
    {
        Children.AddRange(nodes);
        return this;
    }

    public GroupDefinition Var(string name, VarType type, object? initial = null)
    {
        Variables.Add(new VariableDefinition(name, type, initial));
        return this;
    }

    /// <summary>Alle Knoten unterhalb (inklusive Exit-Gruppen), Tiefensuche.</summary>
    public IEnumerable<NodeDefinition> Descendants()
    {
        foreach (var child in Children)
        {
            yield return child;
            if (child is GroupDefinition group)
                foreach (var node in group.Descendants()) yield return node;
        }
        if (ExitGroup is not null)
        {
            yield return ExitGroup;
            foreach (var node2 in ExitGroup.Descendants()) yield return node2;
        }
    }
}

/// <summary>
/// Prüfplatzablauf: Test Start/Init, Test Loop/Testing (dauerhaft bis Werkerabbruch),
/// Test End/Finalization als Exit-Gruppe des Hauptablaufs.
/// </summary>
public sealed record DefinitionDiagnostic(string Text, string? NodeId = null);

public sealed class TestDefinition
{
    public TestDefinition(string name, string version, GroupDefinition init, GroupDefinition loop, GroupDefinition finalization)
    {
        Name = name;
        Version = version;
        Init = init;
        Loop = loop;
        Finalization = finalization;
        Root = new GroupDefinition("main", "Hauptablauf");
        Root.Children.Add(init);
        Root.Children.Add(loop);
        Root.ExitGroup = finalization;
    }

    public string Name { get; }

    /// <summary>Ablaufversion; wird beim Anlegen eines Release-Entwurfs gesetzt.</summary>
    public string Version { get; set; }
    /// <summary>Portable Python-Auswahl: bundled oder id:&lt;ID&gt;; null erhält das bisherige Verhalten.</summary>
    private string? _pythonEnvironmentId;
    public string? PythonEnvironmentId
    {
        get => _pythonEnvironmentId;
        set => _pythonEnvironmentId = string.IsNullOrWhiteSpace(value) ? null
            : value.Trim() == "bundled" || value.Trim().StartsWith("id:", StringComparison.Ordinal)
                ? value.Trim() : "id:" + value.Trim();
    }
    public GroupDefinition Init { get; }
    public GroupDefinition Loop { get; }
    public GroupDefinition Finalization { get; }

    /// <summary>Bibliothek wiederverwendbarer Codebausteine dieses Projekts.</summary>
    public List<Code.CodeBlockDefinition> Library { get; } = [];
    public List<Code.ManagedAssembly> Assemblies { get; } = [];
    public List<OperatorViewDefinition> OperatorViews { get; } = [];
    public string? ProgramOperatorView { get; set; }
    public bool ProgramOperatorViewLiveData { get; set; } = true;

    /// <summary>Wiederverwendbare grafische Bausteine (aus Gruppen erstellt).</summary>
    public List<GroupBlockDefinition> GroupLibrary { get; } = [];

    /// <summary>Layout und Darstellung der Werkeransicht (Abschnitt 4).</summary>
    public OperatorLayout Layout { get; set; } = new();

    /// <summary>Ausgabekurven aller Versionen (Abschnitt 8); Teil des Release-Pakets.</summary>
    public Curves.CurveLibrary Curves { get; } = new();

    /// <summary>Busbeschreibungen (DBC/LDF) für Signal-, J1939- und LIN-Bausteine; Teil des Release-Pakets.</summary>
    public List<BusDatabaseDefinition> BusDatabases { get; } = [];

    public BusDatabaseDefinition? FindBusDatabase(string name)
        => BusDatabases.FirstOrDefault(database => database.Name == name) ?? BusDatabases.FirstOrDefault(database => string.Equals(database.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Hauptablauf: Kinder = Init, Loop; Exit-Gruppe = Finalization.</summary>
    public GroupDefinition Root { get; }

    /// <summary>Hauptablauf und alle Körper grafischer Bausteine.</summary>
    public IEnumerable<GroupDefinition> AllRoots => GroupLibrary.Select(groupBlock => groupBlock.Body).Prepend(Root);

    /// <summary>Alle Knoten in Hauptablauf und Bausteinkörpern.</summary>
    public IEnumerable<NodeDefinition> AllNodes() => AllRoots.SelectMany(group => group.Descendants().Prepend(group));

    /// <summary>Aktive Definitionsknoten, einschließlich der vorhandenen Bibliothekskörper. Deaktivierte Teilbäume entfallen.</summary>
    public IEnumerable<NodeDefinition> EnabledNodes() => AllRoots.SelectMany(EnabledTree);
    private static IEnumerable<NodeDefinition> EnabledTree(NodeDefinition node)
    {
        if (node.Disabled) yield break;
        yield return node;
        if (node is not GroupDefinition group) yield break;
        foreach (var child in group.Children.Concat(group.ExitGroup is null ? [] : [group.ExitGroup]))
            foreach (var descendant in EnabledTree(child)) yield return descendant;
    }
    public bool IsDisabled(string id) => Find(id)?.Disabled == true || AncestorsOf(id).Any(group => group.Disabled);

    public NodeDefinition? Find(string id) => AllNodes().FirstOrDefault(node => node.Id == id);

    /// <summary>Grafischer Baustein, zu dessen Körper der Knoten gehört (null = Hauptablauf).</summary>
    public GroupBlockDefinition? OwningGroupBlock(string id)
        => GroupLibrary.FirstOrDefault(groupBlock => groupBlock.Body.Id == id || groupBlock.Body.Descendants().Any(node => node.Id == id));

    /// <summary>Elternkette (vom Wurzelknoten bis zum direkten Elternteil) eines Knotens.</summary>
    public IReadOnlyList<GroupDefinition> AncestorsOf(string id)
    {
        foreach (var root in AllRoots)
        {
            if (root.Id == id) return [];
            var path = new List<GroupDefinition>();
            if (Search(root, id, path)) return path;
        }
        throw new KeyNotFoundException($"Knoten '{id}' nicht gefunden.");

        static bool Search(GroupDefinition group, string id, List<GroupDefinition> path)
        {
            path.Add(group);
            foreach (var child in group.Children.Concat(group.ExitGroup is null ? [] : [group.ExitGroup]))
            {
                if (child.Id == id) return true;
                if (child is GroupDefinition cg && Search(cg, id, path)) return true;
            }
            path.RemoveAt(path.Count - 1);
            return false;
        }
    }

    private void ValidateParallel(GroupDefinition group, List<string> diagnostics)
    {
        if (!group.Parallel) return;
        if (group.Repetition is { Mode: RepeatMode.Duration, StopWithinIteration: true })
            diagnostics.Add($"Gruppe '{group.Name}': Bei paralleler Ausführung gilt die Zeitspanne zwischen vollständigen Iterationen, nicht zwischen einzelnen Schritten.");
        if (ReferenceEquals(group, Root)) diagnostics.Add("Der Hauptablauf muss Init, Loop und Finalization nacheinander ausführen.");
        if (group.Children.OfType<GroupDefinition>().Any(group2 => group2.IsDutRun || group2.Descendants().OfType<GroupDefinition>().Any(group3 => group3.IsDutRun)))
            diagnostics.Add($"Gruppe '{group.Name}': Prüflingsdurchläufe dürfen nicht parallel betreten werden. Parallelität innerhalb eines Prüflings oder getrennte Prüfplätze verwenden.");
    }

    /// <summary>Statische Prüfungen: eindeutige Ids, gültige Wiederholungen.</summary>
    public IReadOnlyList<string> Validate() => Validate(null);

    public IReadOnlyList<string> Validate(ICollection<DefinitionDiagnostic>? structured)
    {
        var diagnostics = new List<string>();
        var all = AllNodes().ToList();
        if (new[] { Root, Init, Loop, Finalization }.Any(group => group.Disabled))
            diagnostics.Add("Hauptablauf, Init, Loop und Finalization dürfen nicht deaktiviert werden; einzelne Kinder deaktivieren.");
        foreach (var dup in GroupLibrary.GroupBy(groupBlock => groupBlock.Id).Where(group => group.Count() > 1))
            diagnostics.Add($"Baustein-Id '{dup.Key}' ist mehrfach vergeben.");
        ValidateSystemVariables(all, diagnostics);
        diagnostics.AddRange(OperatorViewValidation.Errors(this));
        foreach (var dup in all.GroupBy(node => node.Id).Where(group => group.Count() > 1))
            diagnostics.Add($"Knoten-Id '{dup.Key}' ist mehrfach vergeben.");
        foreach (var text in diagnostics) structured?.Add(new(text));
        var ambiguous = all.GroupBy(node => node.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var group in all.OfType<GroupDefinition>())
        {
            var start = diagnostics.Count;
            ValidateGroup(group, diagnostics);
            for (var i = start; i < diagnostics.Count; i++)
                structured?.Add(new(diagnostics[i], ambiguous.Contains(group.Id) ? null : group.Id));
        }
        return diagnostics;
    }

    private void ValidateGroup(GroupDefinition group, List<string> diagnostics)
    {
        if (!LoopWatchdogOptions.ValidOverride(group.LoopWatchdogRounds))
            diagnostics.Add($"Gruppe '{group.Name}': Schleifenwächter benötigt Standard, Aus oder 10 bis 1.000.000 Runden.");
        ValidateParallel(group, diagnostics);
        var repetition = group.Repetition;
        if (repetition.Mode == RepeatMode.Count && repetition.Count < 1) diagnostics.Add($"Gruppe '{group.Name}': Anzahl muss ≥ 1 sein.");
        if (repetition.Mode == RepeatMode.Duration && repetition.Duration <= TimeSpan.Zero) diagnostics.Add($"Gruppe '{group.Name}': Zeitspanne muss > 0 sein.");
        if (repetition.Mode is RepeatMode.While or RepeatMode.Until)
        {
            if (string.IsNullOrWhiteSpace(repetition.Expression)) diagnostics.Add($"Gruppe '{group.Name}': Wiederholungsausdruck fehlt.");
            else
            {
                try { Expression.Parse(repetition.Expression); }
                catch (ExpressionException ex) { diagnostics.Add($"Gruppe '{group.Name}': {ex.Message}"); }
            }
        }
        foreach (var dupVar in group.Variables.GroupBy(variable => variable.Name).Where(group2 => group2.Count() > 1))
            diagnostics.Add($"Gruppe '{group.Name}': Variable '{dupVar.Key}' doppelt definiert.");
    }

    private void ValidateSystemVariables(IEnumerable<NodeDefinition> nodes, List<string> diagnostics)
    {
        foreach (var block in GroupLibrary)
            foreach (var port in block.Ports.Where(port => Scope.IsSystemVariable(port.Name)))
                diagnostics.Add($"Baustein '{block.Name}': '{port.Name}' ist für die Systemvariable reserviert und kein grafischer Portname.");
        foreach (var block in Library.Where(block => block.Ports.Any(port => port.Name == Scope.StationVariable)))
            diagnostics.Add($"Baustein '{block.Name}': '{Scope.StationVariable}' ist eine schreibgeschützte Systemvariable und kein Portname.");
        foreach (var group in nodes.OfType<GroupDefinition>())
            foreach (var variable in group.Variables.Where(variable => Scope.IsSystemVariable(variable.Name)))
                diagnostics.Add($"Gruppe '{group.Name}': '{variable.Name}' ist eine schreibgeschützte Systemvariable.");
    }
}

/// <summary>
/// Wiederverwendbarer grafischer Baustein (Abschnitt 3): typisierte Ein-/Ausgänge, interne Variablen im Körper,
/// Schnittstellengrenze – die Namenssuche im Körper endet an den Ports.
/// </summary>
public sealed class GroupBlockDefinition
{
    public GroupBlockDefinition(string id, string name, GroupDefinition body)
    {
        Id = id;
        Name = name;
        Body = body; // Die Schnittstellengrenze bildet der Port-Scope, in dem der Körper läuft.
    }

    public string Id { get; }
    public string Name { get; set; }
    public string Version { get; set; } = "0.1";
    public string? Description { get; set; }
    public List<Code.CodePort> Ports { get; } = [];
    public GroupDefinition Body { get; }

    public override string ToString() => $"{Name} v{Version}";
}
