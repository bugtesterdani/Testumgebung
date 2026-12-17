using System.Text.Json.Nodes;
using Testumgebung.Cli;
using Testumgebung.Persistence;

namespace Testumgebung.Engine.Tests;

public sealed partial class CommandLineTests
{
    private static string HtmlExamplePath(string file) => Path.Combine(Path.GetDirectoryName(Examples())!, file);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Html_export_import_preserves_exact_resource_bytes(bool preview)
    {
        var path = Path.Combine(_dir, "html.tproj.json");
        File.Copy(HtmlExamplePath("werkeransicht-demo.tproj.json"), path);
        var serializer = new ProjectSerializer();
        var original = serializer.Load(path).Definition.OperatorViews.Single(view => view.Name == "Programm");
        var folder = Path.Combine(_dir, "export");
        string[] args = ["werkeransicht", "export", "--projekt", path, "--ansicht", "Programm", "--ziel", folder];
        Assert.Equal(0, await Cli.Cli.MainAsync(preview ? [.. args, "--mit-vorschau"] : args));
        Assert.Equal(preview, File.Exists(Path.Combine(folder, OperatorViewFolders.MockFile)));
        Assert.Equal(0, await Cli.Cli.MainAsync(["werkeransicht", "import", "--projekt", path, "--ansicht", "Programm", "--quelle", folder]));
        var imported = serializer.Load(path).Definition.OperatorViews.Single(view => view.Name == "Programm");
        Assert.Equal(original.Files.Select(file => file.Path), imported.Files.Select(file => file.Path));
        foreach (var file in original.Files)
            Assert.Equal(file.Data, imported.Files.Single(other => other.Path == file.Path).Data);
    }

    [Fact]
    public async Task Html_import_rejects_bad_files_without_modifying_project()
    {
        var path = Path.Combine(_dir, "html.tproj.json");
        File.Copy(HtmlExamplePath("werkeransicht-demo.tproj.json"), path);
        var original = File.ReadAllBytes(path);
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "invalid")).FullName;
        File.WriteAllText(Path.Combine(folder, "bad.exe"), "invalid");
        File.WriteAllText(Path.Combine(folder, "another.txt"), "invalid");
        Assert.Equal(2, await Cli.Cli.MainAsync(["werkeransicht", "import", "--projekt", path, "--ansicht", "Programm", "--quelle", folder]));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal(2, await Cli.Cli.MainAsync(["werkeransicht", "export", "--projekt", path, "--ansicht", "missing", "--ziel", folder]));
        Assert.Equal(2, await Cli.Cli.MainAsync(["werkeransicht", "import", "--projekt", path, "--ansicht", "Programm", "--quelle", folder, "--mit-vorschau"]));
    }

    [Fact]
    public async Task Html_example_simulates_messages_and_reports_view_data_in_junit()
    {
        var (exit, junit) = await RunAsync("simulate", HtmlExamplePath("werkeransicht-demo.tsim.json"));
        Assert.True(exit == 0, string.Join(Environment.NewLine, Cases(junit).Where(item => item.Failure is not null)));
        Assert.Contains(Cases(junit), item => item.Name == "Schritt rate" && item.Failure is null);
        Assert.Contains(Cases(junit), item => item.Name == "Werkeransicht Schritt" && item.Failure is null);
        Assert.Contains(Cases(junit), item => item.Name == "Werkeransicht Programm" && item.Failure is null);
    }

    [Fact]
    public async Task Html_check_reports_missing_view_and_invalid_mapping()
    {
        var node = JsonNode.Parse(File.ReadAllText(HtmlExamplePath("werkeransicht-demo.tproj.json")))!;
        var steps = node["loop"]!["children"]![0]!["children"]!.AsArray();
        steps[0]!["parameters"]!["Ansicht"] = "missing";
        steps[2]!["parameters"]!["Zuordnung"] = "missing = ok";
        node["operatorViews"]![0]!["files"]!.AsArray().Add(new JsonObject
        {
            ["path"] = "external.css",
            ["data"] = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("a { background: url(https://example.invalid/a.png); }")),
        });
        var path = Path.Combine(_dir, "invalid.tproj.json");
        File.WriteAllText(path, node.ToJsonString());
        var (exit, junit) = await RunAsync("check", path);
        Assert.Equal(1, exit);
        Assert.Contains(Cases(junit), item => item.Failure?.Contains("missing", StringComparison.Ordinal) == true);
        Assert.Contains("externer Verweis", junit.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("viewMessages", "null")]
    [InlineData("viewMessages", "{\"receive\":null}")]
    [InlineData("viewMessages", "{\"receive\":[{\"type\":\"invalid type\",\"payload\":{}}]}")]
    [InlineData("viewMessages", "{\"receive\":[{\"type\":\"ok\"}]}")]
    [InlineData("viewMessages", "{\"receive\":[{\"type\":\"ok\",\"payload\":{},\"afterSeconds\":-1}]}")]
    [InlineData("expect", "{\"viewData\":null}")]
    [InlineData("expect", "{\"viewData\":{\"Programm\":42}}")]
    public void Html_invalid_scenario_fields_are_rejected(string field, string json)
    {
        var node = JsonNode.Parse(File.ReadAllText(HtmlExamplePath("werkeransicht-demo.tsim.json")))!;
        node[field] = JsonNode.Parse(json);
        var path = Path.Combine(_dir, "invalid.tsim.json");
        File.WriteAllText(path, node.ToJsonString());
        Assert.Throws<InvalidDataException>(() => Scenario.Load(path));
    }

    [Fact]
    public async Task Html_delayed_message_and_wrong_view_expectation_are_reported()
    {
        File.Copy(HtmlExamplePath("werkeransicht-demo.tproj.json"), Path.Combine(_dir, "werkeransicht-demo.tproj.json"));
        var node = JsonNode.Parse(File.ReadAllText(HtmlExamplePath("werkeransicht-demo.tsim.json")))!;
        node["viewMessages"]!["receive"]![0]!["afterSeconds"] = 0.02;
        node["expect"]!["viewData"]!["Schritt"]!["accepted"] = false;
        var path = Path.Combine(_dir, "delayed.tsim.json");
        File.WriteAllText(path, node.ToJsonString());
        var (exit, junit) = await RunAsync("simulate", path);
        Assert.Equal(1, exit);
        Assert.Contains(Cases(junit), item => item.Name == "Gesamtergebnis" && item.Failure is null);
        Assert.Contains(Cases(junit), item => item.Name == "Werkeransicht Schritt" && item.Failure is not null);
        node["viewMessages"]!["unknown"] = new JsonArray();
        File.WriteAllText(path, node.ToJsonString());
        var result = await RunAsync("simulate", path);
        Assert.Equal(1, result.Exit);
        Assert.Contains(Cases(result.Junit), item => item.Name == "Werkeransichten" && item.Failure is not null);
    }

    [Fact]
    public async Task Html_cli_rejects_missing_duplicate_and_unknown_options()
    {
        Assert.Equal(2, await Cli.Cli.MainAsync(["werkeransicht"]));
        Assert.Equal(2, await Cli.Cli.MainAsync(["werkeransicht", "other"]));
        Assert.Equal(2, await Cli.Cli.MainAsync(["werkeransicht", "export", "--projekt"]));
        Assert.Equal(2, await Cli.Cli.MainAsync(["werkeransicht", "export", "--projekt", "x", "--projekt", "y"]));
        Assert.Equal(2, await Cli.Cli.MainAsync(["werkeransicht", "export", "--unknown", "x"]));
        Assert.Equal(2, await Cli.Cli.MainAsync(["werkeransicht", "export", "x"]));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(0, false)]
    [InlineData(0.02, true)]
    [InlineData(0.02, false)]
    public async Task Html_wait_with_configured_step_view_receives_messages_after_view_opens(double delay, bool programView)
    {
        var project = JsonNode.Parse(File.ReadAllText(HtmlExamplePath("werkeransicht-demo.tproj.json")))!;
        var steps = project["loop"]!["children"]![0]!["children"]!.AsArray();
        // Keep only serial, receive and rate: the waiting step itself opens the view.
        steps.RemoveAt(5);
        steps.RemoveAt(3);
        steps.RemoveAt(0);
        steps[1]!["operatorView"] = "Schritt";
        steps[1]!["parameters"]!["Zeitlimit"] = delay == 0 ? "0" : "1000";
        var scenario = JsonNode.Parse(File.ReadAllText(HtmlExamplePath("werkeransicht-demo.tsim.json")))!;
        scenario["viewMessages"]!["receive"]![0]!["afterSeconds"] = delay;
        scenario["expect"]!["viewData"]!["Schritt"] = new JsonObject();
        if (!programView)
        {
            project.AsObject().Remove("programOperatorView");
            project["init"]!["children"] = new JsonArray();
            project["finalization"]!["children"] = new JsonArray();
            scenario["expect"]!["viewData"]!.AsObject().Remove("Programm");
        }
        File.WriteAllText(Path.Combine(_dir, "werkeransicht-demo.tproj.json"), project.ToJsonString());
        var path = Path.Combine(_dir, "configured.tsim.json");
        File.WriteAllText(path, scenario.ToJsonString());
        var (exit, junit) = await RunAsync("simulate", path);
        Assert.True(exit == 0, string.Join(Environment.NewLine, Cases(junit).Where(item => item.Failure is not null)));
        Assert.Contains(Cases(junit), item => item.Name == "Schritt rate" && item.Failure is null);
        Assert.Contains(Cases(junit), item => item.Name == "Werkeransicht Schritt" && item.Failure is null);
    }
}
