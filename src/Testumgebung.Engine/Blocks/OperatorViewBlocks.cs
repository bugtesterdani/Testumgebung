using System.Text.Json;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Domain.Expressions;

namespace Testumgebung.Engine.Blocks;

public static class OperatorViewBlocks
{
    public const string Open = "werker.html.anzeigen";
    public const string Update = "werker.html.aktualisieren";
    public const string Wait = "werker.html.warten";
    public const string Close = "werker.html.schliessen";
    private const string Category = "Werkerinteraktion";
    private static readonly string[] Lifetimes = ["bis Gruppenende", "bis Laufende", "bis schließen"];
    private static readonly string[] Targets = ["Schrittansicht", "Programmansicht"];

    public static void Register(BlockCatalog catalog)
    {
        catalog.Register(new(Open, "Werkeransicht anzeigen (HTML)", Category, "operator",
            "Öffnet eine eingebettete HTML-Schrittansicht.",
            [new("Ansicht", "Ansicht", ParameterKind.Text, Required: true),
             new("Daten", "Daten: name = Ausdruck", ParameterKind.Text),
             new("Anzeigedauer", "Anzeigedauer", ParameterKind.Choice, Lifetimes[0], Choices: Lifetimes),
             new("LiveDaten", "Live-Daten", ParameterKind.Bool, "true")], OpenAction));
        catalog.Register(new(Update, "Werkeransicht aktualisieren", Category, "operator",
            "Ersetzt oder ergänzt die Anzeigedaten.",
            [new("Ziel", "Ziel", ParameterKind.Choice, Targets[0], Choices: Targets),
             new("Daten", "Daten: name = Ausdruck", ParameterKind.Text),
             new("Modus", "Modus", ParameterKind.Choice, "ersetzen", Choices: ["ersetzen", "zusammenführen"])], UpdateAction));
        catalog.Register(new(Wait, "Auf Werkeransicht warten", Category, "operator",
            "Übernimmt eine Nachricht aus der sichtbaren Ansicht. Null Millisekunden: nur abholen.",
            [new("Typen", "Nachrichtentypen (durch ; getrennt)", ParameterKind.Text, "antwort", Required: true),
             new("Zuordnung", "Zuordnung: Variable = Feld", ParameterKind.Text),
             new("Zeitlimit", "Zeitlimit [ms]", ParameterKind.Number, "0"),
             new("Erhalten", "Nachricht erhalten (Boolvariable)", ParameterKind.Variable),
             new("BeiZeitlimit", "Bei Zeitlimit", ParameterKind.Choice, "weiter", Choices: ["weiter", "ERROR"])], WaitAction));
        catalog.Register(new(Close, "Werkeransicht schließen", Category, "operator",
            "Schließt die Schrittansicht oder beide Ansichten.",
            [new("Ziel", "Ziel", ParameterKind.Choice, "Schrittansicht", Choices: ["Schrittansicht", "alle"])],
            parameters => new DelegateAction(ctx =>
            {
                ViewContext(ctx).CloseOperatorView(parameters.Choice("Ziel") == "alle");
                return Task.FromResult(StepOutcome.Unrated());
            })));
    }

    private static StepContext ViewContext(IStepContext ctx) => ctx as StepContext
        ?? throw new InvalidOperationException("HTML-Werkeransichten erfordern einen Prüflauf.");

    private static IStepAction OpenAction(BlockParameters p)
    {
        var name = p.Text("Ansicht");
        var values = ParseExpressions(p.Text("Daten"));
        var lifetime = (OperatorViewLifetime)Array.IndexOf(Lifetimes, p.Choice("Anzeigedauer"));
        var live = p.Bool("LiveDaten");
        return new DelegateAction(ctx =>
        {
            ViewContext(ctx).OpenOperatorView(name, lifetime, live, Evaluate(values, ctx));
            return Task.FromResult(StepOutcome.Unrated());
        });
    }

    private static IStepAction UpdateAction(BlockParameters p)
    {
        var values = ParseExpressions(p.Text("Daten"));
        var target = p.Choice("Ziel") == Targets[0] ? OperatorViewTarget.Step : OperatorViewTarget.Program;
        var merge = p.Choice("Modus") == "zusammenführen";
        return new DelegateAction(ctx =>
        {
            ViewContext(ctx).UpdateOperatorView(target, Evaluate(values, ctx), merge);
            return Task.FromResult(StepOutcome.Unrated());
        });
    }

    private static IStepAction WaitAction(BlockParameters p)
    {
        var types = p.Text("Typen").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        if (types.Count == 0 || types.Any(type => !OperatorViewInbox.ValidType(type)))
            throw new BlockConfigurationException("Ungültiger Nachrichtentyp.");
        var mapping = ParseAssignments(p.Text("Zuordnung"));
        var ms = p.Number("Zeitlimit") ?? 0;
        if (!double.IsFinite(ms) || ms < 0 || ms > int.MaxValue) throw new BlockConfigurationException("Ungültiges Zeitlimit.");
        var received = p.Optional("Erhalten");
        var fail = p.Choice("BeiZeitlimit") == "ERROR";
        return new DelegateAction(async ctx =>
        {
            ValidateMapping(ctx, mapping, received);
            var message = await ViewContext(ctx).WaitOperatorViewAsync(types, TimeSpan.FromMilliseconds(ms)).ConfigureAwait(false);
            if (message is not null) ApplyMapping(ctx, mapping, message.Json);
            if (received is not null) ctx.Set(received, message is not null);
            return message is null && fail ? StepOutcome.Error("Zeitlimit der Werkeransicht erreicht.") : StepOutcome.Unrated();
        });
    }

    private static Dictionary<string, Expression> ParseExpressions(string text)
    {
        try { return ParseAssignments(text).ToDictionary(pair => pair.Key, pair => Expression.Parse(pair.Value), StringComparer.Ordinal); }
        catch (ExpressionException ex) { throw new BlockConfigurationException(ex.Message); }
    }

    public static Dictionary<string, string> ParseAssignments(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0 || separator == line.Length - 1) throw new BlockConfigurationException("Zuordnung benötigt Name = Wert.");
            var name = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (name.Length == 0 || value.Length == 0 || !result.TryAdd(name, value))
                throw new BlockConfigurationException("Leere oder doppelte Zuordnung.");
        }
        return result;
    }

    private static string Evaluate(Dictionary<string, Expression> expressions, IStepContext ctx)
        => JsonSerializer.Serialize(expressions.ToDictionary(pair => pair.Key,
            pair => pair.Value.Evaluate(new ContextResolver(ctx)), StringComparer.Ordinal));

    private static void ValidateMapping(IStepContext ctx, Dictionary<string, string> mapping, string? received)
    {
        var variables = ctx.VisibleVariables().ToDictionary(v => v.Name, v => v.Type, StringComparer.Ordinal);
        foreach (var variable in mapping.Keys)
            if (!variables.ContainsKey(variable)) throw new InvalidOperationException($"Zielvariable '{variable}' fehlt.");
        if (received is not null && (!variables.TryGetValue(received, out var type) || type != VarType.Bool))
            throw new InvalidOperationException("Nachricht erhalten benötigt eine Boolvariable.");
    }

    private static void ApplyMapping(IStepContext ctx, Dictionary<string, string> mapping, string json)
    {
        using var document = JsonDocument.Parse(json);
        var variables = ctx.VisibleVariables().ToDictionary(v => v.Name, v => v.Type, StringComparer.Ordinal);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, field) in mapping)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty(field, out var value))
                throw new InvalidOperationException($"Nachrichtenfeld '{field}' fehlt.");
            values[name] = TypedValue.Coerce(JsonValue(value), variables[name]);
        }
        foreach (var (name, value) in values) ctx.Set(name, value);
    }

    private static object? JsonValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.Null => null,
        _ => throw new InvalidOperationException("Nachrichtenfeld ist kein skalarer Wert."),
    };
}
