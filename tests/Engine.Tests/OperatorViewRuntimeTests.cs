using Testumgebung.Domain.Definitions;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Engine.Tests;

public sealed class OperatorViewRuntimeTests
{
    [Fact]
    public void A_program_without_html_never_probes_the_runtime()
    {
        var definition = SampleProjects.AcPruefung().Definition;
        definition.OperatorViews.Add(new("unused", [new("index.html", [])]));
        Assert.False(OperatorViewRuntime.RequiresHtml(definition));
        Assert.Null(OperatorViewRuntime.Refusal(definition, () => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Missing_runtime_refuses_html_program_before_engine_creation(bool programView)
    {
        var project = SampleProjects.AcPruefung();
        project.Definition.OperatorViews.Add(new("display", [new("index.html", [])]));
        if (programView) project.Definition.ProgramOperatorView = "display";
        else project.Definition.AllNodes().OfType<StepDefinition>().First().OperatorView = "display";
        Assert.True(OperatorViewRuntime.RequiresHtml(project.Definition));
        Assert.Null(OperatorViewRuntime.Refusal(project.Definition, () => true));

        var station = new StationViewModel("Test", () => project, new ResourceManager(),
            operatorViewRuntimeAvailable: () => false);
        await station.StartSimulationAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(station.IsRunning);
        Assert.Null(station.Run);
        Assert.Contains("WebView2", station.Error);
        Assert.Null(station.CurrentHtmlOperatorView);
    }
}
