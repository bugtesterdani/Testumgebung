/**
 * @file
 * @brief Projekt prüfen (echter Serializer, Ablaufregeln, Bausteinkonfiguration) und Codeartefakte bauen.
 */

using Testumgebung.Domain.Code;
using Testumgebung.Domain.Definitions;
using Testumgebung.Domain.Labels.CabJScript;
using Testumgebung.Engine.Blocks;
using Testumgebung.Persistence;

namespace Testumgebung.Cli;

public static class ProjectChecks
{
    /// <summary>Lädt und prüft ein Projekt. Project null: nicht ladbar; Valid false: Struktur- oder Bausteinfehler.</summary>
    public static (TestProject? Project, bool Valid) Check(string path, Report report)
    {
        var suite = SuiteName(path);
        TestProject project;
        var serializer = new ProjectSerializer();
        try
        {
            project = serializer.Load(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                                       or InvalidDataException or InvalidOperationException or ArgumentException or FormatException
                                       or KeyNotFoundException or NotSupportedException or ProjectFormatException)
        {
            report.Fail(suite, "Projekt laden", ex.Message);
            return (null, false);
        }
        report.Pass(suite, "Projekt laden", $"{project.Definition.Name} v{project.Definition.Version}");
        var cabValid = CheckCabLabels(project, report, suite);

        ReportOperatorViewWarnings(project, report, suite);
        var structure = project.Definition.Validate().ToList();
        if (structure.Count > 0) report.Fail(suite, "Ablaufstruktur", string.Join(Environment.NewLine, structure));
        else report.Pass(suite, "Ablaufstruktur");

        var blockErrors = new List<string>();
        var hints = new List<string>();
        foreach (var step in project.Definition.EnabledNodes().OfType<StepDefinition>())
        {
            var errors = BlockCatalog.Default.Rebuild(step);
            if (errors.Count == 0) continue;
            blockErrors.AddRange(errors.Select(error => $"Schritt {step.Id} ({step.BlockType}): {error}"));
            if (step.BlockType is { } type && !hints.Any(hint => hint.StartsWith(type + " ", StringComparison.Ordinal)))
                hints.Add(CatalogText.Describe(type));
        }
        if (blockErrors.Count > 0)
        {
            report.Fail(suite, "Bausteinkonfiguration", string.Join(Environment.NewLine, blockErrors),
                hints.Count > 0 ? "Bausteinkatalog:" + Environment.NewLine + string.Join(Environment.NewLine, hints) : null);
        }
        else
        {
            report.Pass(suite, "Bausteinkonfiguration");
        }

        var roundtripValid = true;
        try
        {
            var json = serializer.Serialize(project);
            serializer.Serialize(serializer.Deserialize(json));
            report.Pass(suite, "Speichern und erneut laden");
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or InvalidOperationException)
        {
            roundtripValid = false;
            report.Fail(suite, "Speichern und erneut laden", ex.Message);
        }
        return (project, structure.Count == 0 && blockErrors.Count == 0 && roundtripValid && cabValid);
    }

    private static void ReportOperatorViewWarnings(TestProject project, Report report, string suite)
    {
        foreach (var warning in OperatorViewValidation.Warnings(project.Definition)) report.Pass(suite, "Werkeransicht – Warnung", warning, warning);
    }

    private static bool CheckCabLabels(TestProject project, Report report, string suite)
    {
        var labels = project.Definition.EnabledNodes().OfType<StepDefinition>().Where(CabStoredLabel.IsCab).ToArray();
        var valid = true;
        foreach (var step in labels)
        {
            var issues = CabProjectDiagnostics.ForStep(step);
            var detail = string.Join(Environment.NewLine, issues);
            var name = "cab JScript · " + step.Id;
            if (issues.Any(i => i.IsError)) { valid = false; report.Fail(suite, name, detail); }
            else report.Pass(suite, name, issues.Count == 0 ? "Keine Befunde." : detail);
        }
        return valid;
    }

    /// <summary>Wie „Build prüfen“ bzw. die Entwicklungsprüfung: Bibliotheksbausteine und CodeBlocks im Ablauf übersetzen.</summary>
    public static async Task BuildAsync(string path, TestProject project, ICodeRuntime runtime, Report report, CancellationToken cancellationToken)
    {
        var suite = SuiteName(path);
        var definition = project.Definition;
        var requests = new List<(string Name, CodeRequest Request)>();
        foreach (var codeBlock in definition.Library)
            requests.Add(($"Build Baustein {codeBlock.Id} ({codeBlock.Language})", new CodeRequest(codeBlock.Language, codeBlock.Source, StationCodeContext.Ports(codeBlock.Ports, codeBlock.Language)) { Assemblies = definition.Assemblies }));
        foreach (var step in definition.EnabledNodes().OfType<StepDefinition>().Where(step2 => step2.BlockType == BlockCatalog.Code))
        {
            var ports = CodeBlockConverter.VisibleVariables(definition, step.Id).Select(variable => new CodePort(variable.Name, variable.Type, PortDirection.InOut)).ToList();
            var language = step.Parameters.GetValueOrDefault("Sprache") ?? "C#";
            requests.Add(($"Build CodeBlock {step.Id} ({language})",
                new CodeRequest(BlockCatalog.ParseLanguage(language), step.Parameters.GetValueOrDefault("Quelltext") ?? "", ports) { Assemblies = definition.Assemblies }));
        }
        if (requests.Count == 0)
        {
            report.Pass(suite, "Codeartefakte", "keine im Projekt");
            return;
        }
        foreach (var (name, request) in requests)
        {
            try
            {
                var result = await runtime.CompileAsync(request, cancellationToken).ConfigureAwait(false);
                var lines = result.Diagnostics.Select(diagnostic => $"{(diagnostic.IsError ? "Fehler" : "Warnung")} {diagnostic}").ToList();
                if (result.Success) report.Pass(suite, name, $"{result.Warnings} Warnung(en)", lines.Count > 0 ? string.Join(Environment.NewLine, lines) : null);
                else report.Fail(suite, name, string.Join(Environment.NewLine, lines.Where(line => line.StartsWith("Fehler", StringComparison.Ordinal)).Take(20)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Fail(suite, name, "Übersetzung nicht möglich: " + ex.Message);
            }
        }
    }

    /// <summary>Names remain readable while the relative path separates identically named projects in different folders.</summary>
    public static string SuiteName(string path)
        => $"{Path.GetFileName(path)} [{Path.GetRelativePath(Environment.CurrentDirectory, Path.GetFullPath(path)).Replace('\\', '/')}]";
}
