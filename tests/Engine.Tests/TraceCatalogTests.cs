using Testumgebung.Engine.Blocks;

namespace Testumgebung.Engine.Tests;

public sealed class TraceCatalogTests
{
    [Fact]
    public void Manual_and_timed_recording_share_configuration_except_duration_and_timed_fields()
    {
        var catalog = BlockCatalog.Default;
        var manual = catalog.Get(TraceBlocks.Start).Parameters;
        var timed = catalog.Get(TraceBlocks.Record).Parameters.ToDictionary(parameter => parameter.Name);

        foreach (var parameter in manual)
        {
            var timedParameter = timed[parameter.Name];
            if (parameter.Name == "Dauer")
            {
                Assert.Equal("0", parameter.Default);
                Assert.Equal("1", timedParameter.Default);
                Assert.Equal(parameter.Kind, timedParameter.Kind);
            }
            else
            {
                if (parameter.Name == BlockCatalog.ExitDutOnErrorParameter)
                {
                    Assert.Null(parameter.VisibleWhen);
                    Assert.NotNull(timedParameter.VisibleWhen);
                    timedParameter = timedParameter with { VisibleWhen = null };
                }
                Assert.Equal(System.Text.Json.JsonSerializer.Serialize(parameter with { Choices = null }),
                    System.Text.Json.JsonSerializer.Serialize(timedParameter with { Choices = null }));
                Assert.Equal(parameter.Choices, timedParameter.Choices);
            }
            timed.Remove(parameter.Name);
        }

        Assert.Equal("false", timed[TraceBlocks.IndependentTimeParameter].Default);
        Assert.NotNull(timed[TraceBlocks.IndependentTimeParameter].VisibleWhen);
        Assert.Equal(
            new[] { TraceBlocks.IndependentTimeParameter, TraceEndOptions.Parameter, TraceBlocks.ExitDutOnEndParameter, "ErgebnisZiel", "Intervall", "Messversuche", "Quelle", "Ressourcen", "Werte", TraceBlocks.ExitDutOnEarlyStopParameter }.Order(StringComparer.Ordinal),
            timed.Keys.Order(StringComparer.Ordinal));
    }
}
