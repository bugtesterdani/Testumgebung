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
        var path = Path.Combine(_dir, "invalid.tproj.json");
        File.WriteAllText(path, node.ToJsonString());
        var (exit, junit) = await RunAsync("check", path);
        Assert.Equal(1, exit);
        Assert.Contains(Cases(junit), item => item.Failure?.Contains("missing", StringComparison.Ordinal) == true);
    }
}
