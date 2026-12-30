using System.Text.Json;
using Testumgebung.Contracts;
using Testumgebung.Domain.Curves;
using Testumgebung.Domain.Definitions;

namespace Testumgebung.Engine.Blocks;

public static class TraceBlocks
{
    public const string Start = "verlauf.start", Point = "verlauf.punkt", Stop = "verlauf.bewerten", Record = "verlauf.aufnehmen";
    public const string PauseTime = "verlauf.messzeit";
    public const string EvaluationParameter = "Grenzauswertung";
    public const string ValueBand = "Wert-Grenzband", PairSlope = "Steigung je Nachbarpaar",
        DisjointSlope = "Steigung in getrennten Fenstern", RollingSlope = "Steigung im gleitenden Fenster";
    public const string FormulaBand = "Berechnetes Grenzband";
    public const string LowerFormulaParameter = "Untergrenzenformel", UpperFormulaParameter = "Obergrenzenformel";
    public const string StopEnabledParameter = "FailAbbruch", StopMarginModeParameter = "Abweichungsart";
    public const string PercentMargin = "Prozent", AbsoluteMargin = "Absolut";
    public const string PercentMarginParameter = "AbweichungProzent", AbsoluteMarginParameter = "AbweichungAbsolut";
    public const string AbortCurvesParameter = "Abbruchgrenzkurven";
    public const string SlopeStartParameter = "SteigungStartwerte";
    public const string SlopeTriggerModeParameter = "SteigungTriggerArt";
    public const string SlopeTriggerIndependent = "Kanalweise", SlopeTriggerShared = "Gemeinsam";
    public const string SlopeTriggerDirectionParameter = "SteigungTriggerRichtungen";
    public const string SlopeTriggerHysteresisParameter = "SteigungTriggerHysteresen";
    public const string IndependentTimeParameter = "KanalgenaueMesszeit";
    public static bool UsesIndependentTime(StepDefinition step) => step.BlockType == Record
        && step.Parameters.GetValueOrDefault(IndependentTimeParameter)?.Trim().ToLowerInvariant() is "true" or "1" or "ja";

    public static bool UsesExtendedSlopeTrigger(StepDefinition step)
        => step.BlockType is Start or Record
            && step.Parameters.GetValueOrDefault(EvaluationParameter) is PairSlope or DisjointSlope or RollingSlope
            && (step.Parameters.GetValueOrDefault(SlopeTriggerModeParameter) == SlopeTriggerShared
                || HasSlopeStartValues(step.Parameters.GetValueOrDefault(SlopeTriggerDirectionParameter))
                || HasSlopeStartValues(step.Parameters.GetValueOrDefault(SlopeTriggerHysteresisParameter)));

    public static bool IsDefaultTriggerParameter(string name, string value)
        => name == IndependentTimeParameter && value == "false"
            || name == SlopeTriggerModeParameter && value == SlopeTriggerIndependent
            || name is SlopeTriggerDirectionParameter or SlopeTriggerHysteresisParameter && string.IsNullOrEmpty(value);

    public static bool UsesSlopeStart(StepDefinition step)
        => step.BlockType is Start or Record
            && step.Parameters.GetValueOrDefault(EvaluationParameter) is PairSlope or DisjointSlope or RollingSlope
            && HasSlopeStartValues(step.Parameters.GetValueOrDefault(SlopeStartParameter));

    public static bool HasSlopeStartValues(string? text)
        => !string.IsNullOrWhiteSpace(text?.Replace(";", "", StringComparison.Ordinal));
    public const string TargetEnabledParameter = "ZielerkennungAktiv";
    public const string ExitDutOnEndParameter = "BeiAufnahmeendeZurExitGruppe";
    private static ParameterDescriptor ExitOnEndOption() => new(ExitDutOnEndParameter,
        "Bei Aufnahmeende immer zur Prüflings-Exit-Gruppe (PASS / FAIL / ERROR)", ParameterKind.Bool, "false");

    public const string ExitDutOnEarlyStopParameter = "BeiVorzeitigemEndeZurExitGruppe";
    // NachAufnahmeende ist bereits durch TraceEndOptions (allgemeine Exit-Auswahl) belegt.
    public const string AfterEndCallParameter = "AufrufNachAufnahmeende";
    public const string AfterEndAutomatic = "Automatisch", AfterEndIgnore = "Ignorieren", AfterEndError = "ERROR und Prüflings-Exit";

    internal static void OmitPointDefault(StepDefinition step)
    {
        if (step.BlockType == Point && step.Parameters.GetValueOrDefault(AfterEndCallParameter) == AfterEndAutomatic)
            step.Parameters.Remove(AfterEndCallParameter);
    }

    internal static void ConfigureStartupWindow(StepDefinition step, IReadOnlyDictionary<string, string>? supplied)
    {
        if (step.BlockType is not (Start or Record)) return;
        if (supplied is null) step.Parameters["SteigungAnlaufDauer"] = "1";
        else if (!supplied.ContainsKey("SteigungAnlaufDauer")) step.Parameters.Remove("SteigungAnlaufDauer");
    }

    public static string? LegacyStartupWarning(StepDefinition step)
    {
        if (step.BlockType is not (Start or Record)) return null;
        var p = new BlockParameters(BlockCatalog.Default.Get(step.BlockType), step.Parameters);
        if (p.Choice(EvaluationParameter) is ValueBand or FormulaBand) return null;
        return p.Number("SteigungAnlaufAnzahl") > 0 && !p.Raw.ContainsKey("SteigungAnlaufDauer")
            ? "Anlaufphase unbegrenzt: bestehende Konfiguration ohne Anlaufdauer. Dauer in Sekunden festlegen." : null;
    }

    public static void Register(BlockCatalog catalog)
    {
        catalog.Register(new(Start, "Messwertverlauf beginnen", "Messwertverläufe", "measure", "Beginnt eine begrenzte Mehrkanalaufnahme. Eine automatisch beendete Aufnahme derselben Kennung kann neu begonnen werden; laufende Aufnahmen bleiben geschützt. Bei eingestellter Dauer muss das Grenzband den gesamten Zeitraum 0..Dauer abdecken.",
            RecordingParameters(false), parameters =>
            {
                var settings = new TraceRecordingSettings(parameters);
                return new DelegateAction(ctx => { settings.Begin(ctx); return Task.FromResult(StepOutcome.Unrated(message: "Messwertaufzeichnung begonnen.")); });
            }));
        catalog.Register(new(PauseTime, "Messzeit pausieren / fortsetzen", "Messwertverläufe", "wait",
            "Hält die automatische Messzeit einer manuellen Aufnahme an. Bisherige Punkte und Grenzverletzungen bleiben erhalten.",
            [Name(), new("Aktion", "Aktion", ParameterKind.Choice, "Pausieren", Choices: ["Pausieren", "Fortsetzen"])],
            CreatePauseTime));
        catalog.Register(new(Point, "Messpunkt ergänzen", "Messwertverläufe", "measure", "Ergänzt alle Kanäle. Eine Grenzverletzung bleibt FAIL; die zusätzliche Abbruchabweichung beendet nur die Aufnahme. Bereits beendete Aufnahmen werden nicht weiter abgefragt.",
            new[] { Name() }.Concat(ReaderParameters()).Concat([new("Zeit", "Zeit [s], leer = seit Aufnahmebeginn", ParameterKind.Expression),
                new("VorzeitigesEndeZiel", "Vorzeitiges Ende → Boolvariable", ParameterKind.Variable),
                new("StabilesZiel", "Stabiles Ziel erreicht → Boolvariable", ParameterKind.Variable),
                new(AfterEndCallParameter, "Aufruf nach Aufnahmeende", ParameterKind.Choice, AfterEndAutomatic,
                    Choices: [AfterEndAutomatic, AfterEndIgnore, AfterEndError],
                    Hint: "Automatisch: Ruft derselbe Messpunkt eine bereits beendete Aufnahme erneut auf (nur in Wiederholungen möglich), ergibt das ERROR und die Prüflings-Exit-Gruppe startet sofort. Ein anderer Messpunkt in gerader Schrittfolge wird ignoriert."),
                ExitDutOption(), ExitOnEndOption()]).ToArray(), CreatePoint));
        catalog.Register(new(Stop, "Verlauf beenden und bewerten", "Messwertverläufe", "measure", "Bewertet den Verlauf. Normale Grenzverletzungen und vorzeitiges Ende wegen Abweichung ergeben FAIL. Fehlende vollständige Daten ergeben ERROR. Wegen Mindeststeigung gesammelte Fenster zählen als vollständig; ausschließlich Anlaufausnahmen nicht.",
            [Name(), ResultTarget(), ExitDutOption(), ExitOnEndOption()], parameters => new DelegateAction(ctx =>
            {
                ValidateTarget(ctx, parameters.Optional("ErgebnisZiel"));
                var result = ctx.Recordings.Stop(ctx.ProcessOwner, parameters.Text("Aufnahme"), !ctx.IsOperatorAborted);
                WriteDetails(ctx, parameters.Optional("ErgebnisZiel"), result);
                return Task.FromResult(Outcome(result, !result.Finished) with
                { ExitDut = parameters.Bool(ExitDutOnEndParameter) || (parameters.Bool(ExitDutOnEarlyStopParameter) && result.EarlyStop is not null) });
            })));
        catalog.Register(new(Record, "Messwertverlauf aufnehmen", "Messwertverläufe", "measure", "Misst über die eingestellte Dauer im Abfragetakt. Rohmesswerte erscheinen sofort, auch vor dem ersten vollständigen Steigungsfenster. Jede Grenzverletzung ergibt FAIL; zusätzliche Abweichung beendet diese Aufnahme früher. Danach folgen die nächsten Schritte.",
            RecordingParameters(true).Concat(ReaderParameters()).Concat([new("Intervall", "Abfrageintervall [s]", ParameterKind.Number, "0.1"),
                new(IndependentTimeParameter, "Kanalgenaue Messzeit / unabhängige COM-Ports parallel", ParameterKind.Bool, "false",
                    Hint: "Nur bei Gerätequelle und Steigungsauswertung. Speichert tatsächliche Empfangszeit je Kanal; keine hardwareseitige Synchronisation.",
                    VisibleWhen: new(All: [new("Quelle", "Geräte"), new(EvaluationParameter, AllowedValues: [PairSlope, DisjointSlope, RollingSlope])])),
                ResultTarget(), ExitDutOption(), ExitOnEndOption()]).ToArray(),
            parameters => new TimedTraceAction(new(parameters), new(parameters), parameters.Number("Intervall") ?? 0,
                parameters.Optional("ErgebnisZiel"), parameters.Bool(ExitDutOnEarlyStopParameter), parameters.Bool(ExitDutOnEndParameter))));
    }
    private static ParameterDescriptor Name() => new("Aufnahme", "Aufnahmekennung", ParameterKind.Text, "Verlauf", Required: true);
    private static ParameterDescriptor ExitDutOption() => new(ExitDutOnEarlyStopParameter,
        "Bei vorzeitigem Ende zur Prüflings-Exit-Gruppe", ParameterKind.Bool, "false");
    private static ParameterDescriptor ResultTarget() => new("ErgebnisZiel", "Auswertungsdetails → Stringvariable (JSON)", ParameterKind.Variable);
    private static ParameterDescriptor[] ReaderParameters() =>
    [new("Quelle", "Datenquelle", ParameterKind.Choice, "Ausdrücke", Choices: ["Ausdrücke", "Geräte"]),
     new("Werte", "Wertausdrücke (Semikolon)", ParameterKind.Text, "Spannung"), new("Ressourcen", "Gerätenamen (Komma)", ParameterKind.Text),
     new("Messversuche", "Maximale Messversuche je Messpunkt", ParameterKind.Expression, "1",
        Hint: "Ganzzahl oder Prüfparameter von 1 bis 10. Für die PSU-Prüfung sind 3 Versuche ein Ausgangswert.")];
    private static ParameterDescriptor[] RecordingParameters(bool timed) => ConfigureRecordingParameters(
    [Name(), new("Kanaele", "Messkanäle", ParameterKind.Table, "Spannung", Required: true),
     new("Einheiten", "Einheiten (Komma, gleiche Reihenfolge)", ParameterKind.Text, "V"),
     new(EvaluationParameter, "Grenzauswertung", ParameterKind.Choice, ValueBand,
        Choices: [ValueBand, FormulaBand, PairSlope, DisjointSlope, RollingSlope]),
     new("Grenzkurven", "Grenzkurven: ID@Version (Komma)", ParameterKind.Text,
        Hint: "Für die Auswertung Wert-Grenzband erforderlich."),
     new(LowerFormulaParameter, "Formel für Untergrenze", ParameterKind.Text,
        Hint: "t = Messzeit in Sekunden. Beispiel: 4 + 0.2 * t"),
     new(UpperFormulaParameter, "Formel für Obergrenze", ParameterKind.Text,
        Hint: "t = Messzeit in Sekunden. Beispiel: 6 + 0.2 * t"),
     new("Steigungsfenster", "Punkte je Steigungsfenster", ParameterKind.Number, "5",
        Hint: "Für getrennte und gleitende Fenster. Getrennte Restfenster werden am regulären Aufnahmeende verkürzt bewertet; ein einzelner Restpunkt verwendet den vorherigen Messpunkt."),
     new(SlopeStartParameter, "Auswertungsstart ab Messwert (je Kanal, Semikolon; leer = aus)", ParameterKind.Text,
        Hint: "In der Kanaltabelle. Die erste Messung an der Schwelle ist Ausgangspunkt; Rohdaten, Punktlimit und Sicherheitsgrenzen gelten von Beginn an.",
        Advanced: true),
     new(SlopeTriggerModeParameter, "Softwaretrigger", ParameterKind.Choice, SlopeTriggerIndependent,
        Choices: [SlopeTriggerIndependent, SlopeTriggerShared],
        Hint: "Kanalweise: jeder Kanal mit eigener Startschwelle. Gemeinsam: genau einen Startmesswert hinterlegen, der alle Kanäle startet."),
     new(SlopeTriggerDirectionParameter, "Trigger-Richtung je Kanal", ParameterKind.Text,
        Hint: "In der Kanaltabelle: leer = steigend, Fallend = <= Startmesswert.", Advanced: true),
     new(SlopeTriggerHysteresisParameter, "Trigger-Hysterese je Kanal", ParameterKind.Text,
        Hint: "In der Kanaltabelle. Bei positiver Hysterese wird der Trigger zunächst von der Gegenseite aktiviert.", Advanced: true),
     new("SteigungMin", "Minimale Steigung [Kanaleinheit/s]", ParameterKind.Number),
     new("SteigungMax", "Maximale Steigung [Kanaleinheit/s]", ParameterKind.Number),
     new("SteigungAnlaufAnzahl", "Anlaufausnahmen: Anzahl je Kanal (0 = aus)", ParameterKind.Number, "0",
        Hint: "Je Kanal. Ausgenommene Steigungen werden protokolliert. 0 deaktiviert die Ausnahme."),
     new("SteigungAnlaufrichtung", "Richtung der Anlaufausnahmen", ParameterKind.Choice, "Steigend", Choices: ["Steigend", "Fallend", "Beide"]),
     new("SteigungAnlaufSchwelle", "Anlaufausnahmen: nur ab Steigung [Kanaleinheit/s]", ParameterKind.Number, "0"),
     new("SteigungAnlaufDauer", "Anlaufausnahmen: nur bis [s] nach Aufnahmebeginn", ParameterKind.Number,
        Hint: "Bei positiver Ausnahmeanzahl erforderlich. Neue Bausteine verwenden 1 s. Gemessen ab dem ersten Messpunkt; alte Konfigurationen ohne Feld bleiben unbegrenzt."),
     new("SteigungSchwellePositiv", "Kleine Steigungen sammeln bis + [Kanaleinheit/s] (0 = aus)", ParameterKind.Number, "0",
        Hint: "Kleine Änderungen zusammen auswerten. Die gesamte vergangene Messzeit wird mitgerechnet. Schnelle Sprünge werden sofort geprüft."),
     new("SteigungSchwelleNegativ", "Kleine Steigungen sammeln bis − [Kanaleinheit/s] (0 = aus)", ParameterKind.Number, "0",
        Hint: "Für fallende Werte eine negative Schwelle angeben. Beide Schwellen 0 schalten das Sammeln kleiner Steigungen aus."),
     new("SicherheitMin", "Harte Messwert-Untergrenze (alle Kanäle)", ParameterKind.Expression),
     new("SicherheitMax", "Harte Messwert-Obergrenze (alle Kanäle)", ParameterKind.Expression),
     new(AbortCurvesParameter, "Abbruchgrenzkurven: ID@Version (Komma)", ParameterKind.Text,
        Hint: "Nur für Wert-Grenzband. Optional je Kanal. Ein leerer Eintrag verwendet die gewählte Abweichungsregel. Eine eingetragene Kurve ersetzt die gewählte Abweichungsregel dieses Kanals."),
     new("Dauer", timed ? "Messdauer [s]" : "Messdauer [s], 0 = manuelles Ende", ParameterKind.Number, timed ? "1" : "0"),
     new("MaxPunkte", "Punktlimit je Kanal (2..100000)", ParameterKind.Number, "10000"),
     new("MaxLuecke", "Maximale Messlücke / Abfragedauer [s]", ParameterKind.Number, "1"),
     new("MinPunkte", "Mindestanzahl gültiger Messpunkte je Kanal", ParameterKind.Expression, "2",
        Hint: "Ganzzahl oder Prüfparameter. Mindestens 2, höchstens das Punktlimit."),
     new(TargetEnabledParameter, "Stabiles Ziel erkennen", ParameterKind.Bool, "false"),
     new("ZielbandMin", "Zielband-Untergrenze (erster Messkanal)", ParameterKind.Expression),
     new("ZielbandMax", "Zielband-Obergrenze (erster Messkanal)", ParameterKind.Expression),
     new("ZielbandPunkte", "Aufeinanderfolgende Messpunkte im Zielband", ParameterKind.Expression, "10",
        Hint: "Mindestens 2. Nur wirksam, wenn beide Zielbandgrenzen angegeben sind."),
     new("MinDauer", "Mindestdauer der Aufnahme [s]", ParameterKind.Number, "0"),
     new("Beruehren", "Berühren einer Grenzlinie zulässig", ParameterKind.Bool, "true"),
     new(StopEnabledParameter, "Aufnahme bei zusätzlicher Abweichung vorzeitig beenden (FAIL)", ParameterKind.Bool, "false"),
     new(StopMarginModeParameter, "Art der Abbruchabweichung", ParameterKind.Choice, PercentMargin, Choices: [PercentMargin, AbsoluteMargin]),
     new(PercentMarginParameter, "Zusätzliche Abweichung [% vom Betrag des Grenzwerts]", ParameterKind.Number, "10"),
     new(AbsoluteMarginParameter, "Zusätzliche Abweichung [Einheit der Auswertung]", ParameterKind.Number, "0",
        Hint: "Zum Beispiel V bei Spannung oder V/s bei Steigung.")]);
    private static ParameterDescriptor[] ConfigureRecordingParameters(ParameterDescriptor[] parameters)
        => parameters.Select(parameter => parameter with
        {
            VisibleWhen = RecordingVisibility(parameter.Name),
            Advanced = parameter.Advanced || parameter.Name is "SteigungAnlaufAnzahl" or "SteigungAnlaufSchwelle"
                or "SteigungAnlaufrichtung" or "SteigungAnlaufDauer" or "SteigungSchwellePositiv" or "SteigungSchwelleNegativ"
        }).ToArray();

    private static ParameterVisibility? RecordingVisibility(string name)
        => TargetVisibility(name) ?? EvaluationVisibility(name) ?? StopVisibility(name);

    private static ParameterVisibility? TargetVisibility(string name)
        => name is "ZielbandMin" or "ZielbandMax" or "ZielbandPunkte" ? new(TargetEnabledParameter, Boolean: true) : null;

    private static ParameterVisibility? EvaluationVisibility(string name)
    {
        if (name == "Steigungsfenster")
            return new(EvaluationParameter, AllowedValues: [DisjointSlope, RollingSlope]);
        if (name is "SteigungAnlaufSchwelle" or "SteigungAnlaufrichtung" or "SteigungAnlaufDauer")
            return new(All: [new(EvaluationParameter, AllowedValues: [PairSlope, DisjointSlope, RollingSlope]),
                new("SteigungAnlaufAnzahl", GreaterThanZero: true)]);
        if (name.StartsWith("Steigung", StringComparison.Ordinal))
            return new(EvaluationParameter, AllowedValues: [PairSlope, DisjointSlope, RollingSlope]);
        if (name is LowerFormulaParameter or UpperFormulaParameter)
            return new(EvaluationParameter, FormulaBand);
        if (name is "Grenzkurven" or AbortCurvesParameter)
            return new(EvaluationParameter, ValueBand);
        return null;
    }

    private static ParameterVisibility? StopVisibility(string name)
        => name switch
        {
            StopMarginModeParameter => new(StopEnabledParameter, Boolean: true),
            PercentMarginParameter => new(All: [new(StopEnabledParameter, Boolean: true), new(StopMarginModeParameter, PercentMargin)]),
            AbsoluteMarginParameter => new(All: [new(StopEnabledParameter, Boolean: true), new(StopMarginModeParameter, AbsoluteMargin)]),
            _ => null
        };

    private static IStepAction CreatePauseTime(BlockParameters parameters)
    {
        var name = parameters.Text("Aufnahme");
        var paused = parameters.Choice("Aktion") == "Pausieren";
        return new DelegateAction(ctx =>
        {
            ctx.Recordings.SetPaused(ctx.ProcessOwner, name, paused, ctx.Clock.MonotonicNow);
            return Task.FromResult(StepOutcome.Unrated(message: paused ? "Messzeit pausiert." : "Messzeit fortgesetzt."));
        });
    }

    private static IStepAction CreatePoint(BlockParameters parameters)
    {
        var reader = new TraceSampleReader(parameters); var time = parameters.Expr("Zeit"); var name = parameters.Text("Aufnahme");
        var earlyStopTarget = parameters.Optional("VorzeitigesEndeZiel");
        var stableTarget = parameters.Optional("StabilesZiel");
        var exitDut = parameters.Bool(ExitDutOnEarlyStopParameter);
        var afterEnd = parameters.Choice(AfterEndCallParameter);
        return new DelegateAction(async ctx =>
        {
            var repeated = ctx.Recordings.RegisterQuery(ctx.ProcessOwner, name, ctx.StepId);
            if (ctx.Recordings.IsEnded(ctx.ProcessOwner, name))
                return EndedPointOutcome(name, afterEnd, repeated, parameters.Bool(ExitDutOnEndParameter));
            if (ctx.Recordings.IsPaused(ctx.ProcessOwner, name)) return StepOutcome.Unrated(message: "Messzeit pausiert; keine Messung.");
            ValidateEarlyStopTarget(ctx, earlyStopTarget);
            if (stableTarget is not null && ctx.Get(stableTarget) is not bool)
                throw new BlockConfigurationException("StabilesZiel muss eine Boolvariable sein.");
            try
            {
                double? xValue = time is null ? null : BlockCatalog.ToDouble(time.Evaluate(new ContextResolver(ctx)), "Zeit");
                var preview = await reader.AppendAsync(ctx, name, xValue).ConfigureAwait(false);
                ctx.ReportProgress();
                WriteEarlyStop(ctx, earlyStopTarget, preview);
                if (stableTarget is not null) ctx.Set(stableTarget, ctx.Recordings.TargetReached(ctx.ProcessOwner, name));
                if (preview is not null)
                {
                    if (preview.Finished) return Outcome(preview, true, exitDut) with
                        { ExitDut = parameters.Bool(ExitDutOnEndParameter) || (exitDut && preview.EarlyStop is not null) };
                    ctx.ReportTrace(preview.Data, preview.Channels.Any(channel => channel.Violations.Length > 0));
                }
                return ctx.Recordings.HasViolation(ctx.ProcessOwner, name)
                    ? StepOutcome.Fail("Grenzband verletzt; FAIL bleibt bestehen. Aufnahme läuft bis Dauer/Abbruchgrenze weiter.")
                    : StepOutcome.Unrated(message: "Messpunkt aufgezeichnet; noch keine abschließende PASS-Bewertung.");
            }
            catch { ctx.Recordings.Invalidate(ctx.ProcessOwner, name); throw; }
        });
    }

    private static StepOutcome EndedPointOutcome(string name, string mode, bool repeated, bool exitOnEnd)
    {
        if (mode == AfterEndError || (mode == AfterEndAutomatic && repeated))
        {
            var reason = repeated ? "und wird in einer Wiederholung erneut abgefragt" : "und wird erneut abgefragt";
            return StepOutcome.Error($"Aufnahme „{name}“ ist bereits beendet {reason} – Ablauffehler. Prüflings-Exit-Gruppe wird ausgeführt.")
                with { ExitDut = true };
        }
        return StepOutcome.Unrated(message: "Aufnahme bereits beendet; keine weitere Messung.") with { ExitDut = exitOnEnd };
    }
    private static void ValidateEarlyStopTarget(IStepContext ctx, string? target)
    {
        if (target is not null && ctx.Get(target) is not bool)
            throw new BlockConfigurationException("VorzeitigesEndeZiel muss eine Boolvariable sein.");
    }

    private static void WriteEarlyStop(IStepContext ctx, string? target, TraceEvaluation? result)
    {
        if (target is not null) ctx.Set(target, result?.EarlyStop is not null);
    }

    internal static void ValidateTarget(IStepContext ctx, string? target)
    {
        if (target is not null && ctx.Get(target) is not string) throw new BlockConfigurationException("ErgebnisZiel muss eine Stringvariable sein.");
    }
    internal static void WriteDetails(IStepContext ctx, string? target, TraceEvaluation result)
    {
        if (target is not null) ctx.Set(target, JsonSerializer.Serialize(result.Channels));
    }
    private static string EarlyStopMessage(EnvelopeEarlyStop early, bool exitDut)
    {
        var limit = early.HardLimit
            ? $"harte Messwert-Sicherheitsgrenze {(early.Value < early.Lower ? early.Lower : early.Upper):G6}"
            : early.AbortCurve is { } curve
            ? $"Abbruchgrenzkurve {curve}, Grenzen {early.Lower:G6}..{early.Upper:G6}"
            : $"Grenzband {early.Lower:G6}..{early.Upper:G6}, zusätzliche Abweichung {DescribeMargin(early)}";
        var continuation = exitDut ? "Regulären Prüflingsablauf beenden und Exit-Gruppe ausführen." : "Nächste Prüfschritte werden ausgeführt.";
        return $"Aufnahme vorzeitig mit FAIL beendet: {early.Channel}, t={early.Time:G6} s, Wert {early.Value:G6}, {limit}. {continuation}";
    }

    private static string DescribeMargin(EnvelopeEarlyStop early) => early.AbsoluteDeviation is { } margin
        ? $"{margin:G6} in der Einheit der Auswertung"
        : $"{early.Percent:G6} %";

    internal static StepOutcome Outcome(TraceEvaluation result, bool includeData, bool exitDut = false)
    {
        var outcome = EvaluateOutcome(result, includeData, exitDut);
        if (result.ConfigurationWarning is { } warning) outcome = outcome with { Message = outcome.Message + " " + warning };
        var suppressed = result.Channels.Sum(channel => channel.SuppressedSlopes.Count);
        return suppressed == 0 ? outcome : outcome with
        {
            Message = outcome.Message + $" {suppressed} Steigung(en) von der Bewertung ausgenommen und mit Zeit, Wert und Grund protokolliert."
        };
    }

    private static StepOutcome EvaluateOutcome(TraceEvaluation result, bool includeData, bool exitDut)
    {
        var value = includeData ? result.Data : null;
        if (result.EarlyStop is { } early)
            return StepOutcome.Fail(EarlyStopMessage(early, exitDut), value) with { ExitDut = exitDut };
        if (!result.Complete) return new(ResultRating.Error, value, Message: result.IncompleteReason ?? "Messdaten unvollständig.");
        return result.Passed ? new(ResultRating.Pass, value, Message: "Vollständiger Messverlauf innerhalb des Grenzbandes.")
            : StepOutcome.Fail($"Grenzband verletzt: {result.Violations} Prüfstützpunkt(e).", value);
    }
}
