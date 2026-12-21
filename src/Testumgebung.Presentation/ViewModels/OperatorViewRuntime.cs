using Testumgebung.Domain.Definitions;

namespace Testumgebung.Presentation.ViewModels;

/// <summary>Desktop supplies the startup probe; non-desktop clients do not require a renderer.</summary>
public static class OperatorViewRuntime
{
    public static Func<bool> IsAvailable { get; set; } = () => true;

    /// <summary>Desktop-only policy evaluated at the start of an HTML operator run.</summary>
    public static Func<string, string?> StationRefusal { get; set; } = _ => null;
    public static Func<string?> GraphicsRefusal { get; set; } = () => null;
    public static Func<bool> MayIntroduceHtmlDuringRun { get; set; } = () => true;

    public static string? Refusal(TestDefinition definition, Func<bool> available, string station)
        => Refusal(definition, available) ?? (RequiresHtml(definition) ? StationRefusal(station) ?? GraphicsRefusal() : null);


    public static bool RequiresHtml(TestDefinition definition)
        => !string.IsNullOrEmpty(definition.ProgramOperatorView)
            || definition.AllNodes().OfType<StepDefinition>().Any(step => OperatorViewValidation.ReferencedNames(step).Any());

    public static string? Refusal(TestDefinition definition, Func<bool> available)
        => RequiresHtml(definition) && !available()
            ? "HTML-Werkeransicht benötigt Microsoft Edge WebView2 Runtime. Bitte Runtime installieren."
            : null;
}
