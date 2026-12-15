using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Releases;
using Testumgebung.Presentation.ViewModels;
using Testumgebung.Cli;

namespace Testumgebung.Engine.Tests;

public sealed class OperatorViewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tu-views-" + Guid.NewGuid().ToString("N"));
    private static OperatorViewFile FileData(string path, string content = "fixture") => new(path, System.Text.Encoding.UTF8.GetBytes(content));
    private static OperatorViewDefinition View(string name = "View", string content = "<html/>") => new(name, [FileData("index.html", content), FileData("assets/a.css")]);
    private static TestProject Project() => new(new TestDefinition("Test", "1", new("init", "Init"), new("loop", "Loop"), new("end", "End")));
    private static StepDefinition Step(string id, string? view = null)
    {
        var step = BlockCatalog.Default.Create(BlockCatalog.Wait, id);
        step.OperatorView = view;
        return step;
    }
    public OperatorViewTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Optional_fields_are_canonical_and_unchanged_when_no_views_exist()
    {
        var serializer = new ProjectSerializer();
        var project = Project();
        var step = Step("one");
        project.Definition.Loop.Children.Add(step);
        var baseline = serializer.Serialize(project);
        Assert.DoesNotContain("operatorView", baseline, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(baseline, serializer.Serialize(serializer.Deserialize(baseline)));
        project.Definition.OperatorViews.AddRange([View("Z"), View("A")]);
        project.Definition.ProgramOperatorView = "Z";
        project.Definition.ProgramOperatorViewLiveData = false;
        step.OperatorView = "A";
        var json = serializer.Serialize(project);
        var restored = serializer.Deserialize(json);
        Assert.Equal(new[] { "A", "Z" }, restored.Definition.OperatorViews.Select(view => view.Name));
        Assert.Equal(new[] { "assets/a.css", "index.html" }, restored.Definition.OperatorViews[0].Files.Select(file => file.Path));
        Assert.Equal("Z", restored.Definition.ProgramOperatorView);
        Assert.False(restored.Definition.ProgramOperatorViewLiveData);
        Assert.Equal("A", ((StepDefinition)restored.Definition.Find("one")!).OperatorView);
        Assert.Equal(View().Files[0].Data, restored.Definition.OperatorViews[0].Files[1].Data);
        Assert.Equal(json, serializer.Serialize(restored));
        project.Definition.OperatorViews.Clear(); project.Definition.ProgramOperatorView = null; project.Definition.ProgramOperatorViewLiveData = true; step.OperatorView = null;
        Assert.Equal(baseline, serializer.Serialize(project));
    }

    [Theory]
    [InlineData("../escape.html")]
    [InlineData("/absolute.html")]
    [InlineData("C:/drive.html")]
    [InlineData("a\\bad.html")]
    [InlineData("a//b.html")]
    [InlineData("a/./b.html")]
    [InlineData("NUL.html")]
    [InlineData("a./index.html")]
    [InlineData("bad.exe")]
    [InlineData("a%2fescape.html")]
    [InlineData("")]
    public void Invalid_paths_and_extensions_are_rejected(string path)
    {
        var view = new OperatorViewDefinition("bad", [FileData("index.html"), FileData(path)]);
        Assert.Contains(OperatorViewValidation.Validate(view), issue => !issue.IsWarning && issue.Path == path);
        Assert.Throws<ProjectFormatException>(() => OperatorViewFolders.RequireValid(view));
    }

    [Fact]
    public void Missing_entry_duplicate_names_paths_and_references_are_rejected()
    {
        var project = Project();
        var invalid = new OperatorViewDefinition("a", [FileData("nested/index.html"), FileData("File.css"), FileData("file.css"), FileData("file.css/x.js")]);
        var errors = OperatorViewValidation.Validate(invalid);
        Assert.Contains(errors, issue => issue.Path == "index.html");
        Assert.Contains(errors, issue => issue.Message.Contains("mehrfach", StringComparison.Ordinal));
        Assert.Contains(errors, issue => issue.Message.Contains("überschneiden", StringComparison.Ordinal));
        project.Definition.OperatorViews.AddRange([View("a"), View("A")]);
        project.Definition.ProgramOperatorView = "missing";
        project.Definition.Init.Add(Step("step", "absent"));
        Assert.Equal(3, OperatorViewValidation.Errors(project.Definition).Count());
        Assert.Throws<ProjectFormatException>(() => new ProjectSerializer().Deserialize(new ProjectSerializer().Serialize(project)));
    }

    [Fact]
    public void External_references_warn_without_preventing_import_or_check()
    {
        var project = Project();
        var view = new OperatorViewDefinition("view", [FileData("index.html", "<img src='https://example.invalid/a.png'>"), FileData("app.css", "a{background:url(//example.invalid/a.png)}"), FileData("app.js", "fetch('http://example.invalid')")]);
        OperatorViewFolders.RequireValid(view);
        Assert.Equal(3, OperatorViewValidation.Validate(view).Count(issue => issue.IsWarning));
        project.Definition.OperatorViews.Add(view);
        var path = Path.Combine(_root, "project.tproj.json");
        new ProjectSerializer().Save(project, path);
        var report = new Report();
        Assert.True(ProjectChecks.Check(path, report).Valid);
        Assert.Contains(report.Results, result => result.Name == "Werkeransicht – Warnung");
    }

    [Fact]
    public void Folder_import_export_and_limits()
    {
        var input = Path.Combine(_root, "input");
        Directory.CreateDirectory(Path.Combine(input, "assets"));
        File.WriteAllText(Path.Combine(input, "index.html"), "<html/>");
        File.WriteAllText(Path.Combine(input, "assets", "style.css"), "a{}");
        var view = OperatorViewFolders.Import("Local", input);
        Assert.Equal(2, view.Files.Count);
        var output = Path.Combine(_root, "output");
        OperatorViewFolders.Export(view, output);
        Assert.Equal("<html/>", File.ReadAllText(Path.Combine(output, "index.html")));
        Assert.Throws<IOException>(() => OperatorViewFolders.Export(view, output));
        File.WriteAllText(Path.Combine(input, "bad.exe"), "invalid");
        Assert.Throws<ProjectFormatException>(() => OperatorViewFolders.Import("Local", input));
        File.Delete(Path.Combine(input, "bad.exe"));
        var big = Path.Combine(input, "big.png");
        using (var file = File.Create(big)) file.SetLength(OperatorViewValidation.MaximumFileBytes + 1);
        Assert.Contains("5 MB", Assert.Throws<ProjectFormatException>(() => OperatorViewFolders.Import("Local", input)).Message);
        File.Delete(big);
        for (int i = 0; i < 4; i++)
            using (var file = File.Create(Path.Combine(input, i + ".png"))) file.SetLength(OperatorViewValidation.MaximumFileBytes);
        Assert.Contains("20 MB", Assert.Throws<ProjectFormatException>(() => OperatorViewFolders.Import("Local", input)).Message);
        Assert.Contains(OperatorViewValidation.Validate(new("big", [new("index.html", new byte[OperatorViewValidation.MaximumFileBytes + 1])])), issue => issue.Message.Contains("5 MB", StringComparison.Ordinal));
    }

    [Fact]
    public void File_change_affects_manifest_and_diff_without_changing_flow_hash()
    {
        var first = Project(); first.Definition.OperatorViews.Add(View());
        var serializer = new ProjectSerializer();
        var next = serializer.Clone(first);
        next.Definition.OperatorViews[0].Files[0].Data[0] ^= 1;
        var a = ReleasePackage.Build(first, "tester", DateTimeOffset.UnixEpoch);
        var b = ReleasePackage.Build(next, "tester", DateTimeOffset.UnixEpoch);
        Assert.NotEqual(a.Manifest.Entries.Single(entry => entry.Area == "Werkeransichten").Sha256, b.Manifest.Entries.Single(entry => entry.Area == "Werkeransichten").Sha256);
        Assert.Equal(a.Manifest.Entries.Single(entry => entry.Area == "Ablauf").Sha256, b.Manifest.Entries.Single(entry => entry.Area == "Ablauf").Sha256);
        Assert.True(ReleasePackage.Open(b.Bytes).IsIntact);
        var file = next.Definition.OperatorViews[0];
        next.Definition.OperatorViews[0] = file with { Files = [file.Files[0], FileData("extra.js")] };
        var diff = ProjectDiff.Compare(first, next);
        Assert.Contains(diff, entry => entry.Kind == DiffKind.Changed && entry.Item == "View/assets/a.css");
        Assert.Contains(diff, entry => entry.Kind == DiffKind.Removed && entry.Item == "View/index.html");
        Assert.Contains(diff, entry => entry.Kind == DiffKind.Added && entry.Item == "View/extra.js");
    }

    [Fact]
    public void Editor_rejects_used_views_and_allows_replace_rename_delete_and_export()
    {
        var directory = Path.Combine(_root, "View");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "index.html"), "a");
        var project = Project();
        var step = Step("step");
        project.Definition.Init.Add(step);
        var editor = new EditorViewModel(project);
        var vm = new OperatorViewsViewModel(editor);
        vm.Import(directory);
        Assert.Equal("View", vm.Selected!.Name);
        Assert.Throws<InvalidOperationException>(() => vm.Import(directory));
        vm.ProgramView = "View"; vm.LiveData = false; step.OperatorView = "view";
        var error = Assert.Throws<InvalidOperationException>(vm.Delete);
        Assert.Contains("Programmweite", error.Message);
        Assert.Contains("step", error.Message);
        vm.Name = "Renamed";
        Assert.Throws<InvalidOperationException>(vm.Rename);
        File.WriteAllText(Path.Combine(directory, "index.html"), "b");
        vm.Replace(directory);
        Assert.Equal("b", System.Text.Encoding.UTF8.GetString(vm.Selected!.Files[0].Data));
        vm.ProgramView = ""; step.OperatorView = null;
        vm.Name = "Renamed"; vm.Rename();
        var target = Path.Combine(_root, "export");
        vm.Export(target);
        Assert.Equal("b", File.ReadAllText(Path.Combine(target, "index.html")));
        vm.Delete();
        Assert.Empty(project.Definition.OperatorViews);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public void Group_transfer_includes_only_referenced_views_and_conflict_is_atomic()
    {
        var source = Project().Definition;
        source.OperatorViews.AddRange([View("used"), View("unused")]);
        source.GroupLibrary.Add(new("group", "Group", new GroupDefinition("body", "Body").Add(Step("inner", "USED"))));
        var json = GroupBlockTransfer.Export(source, "group");
        var target = Project().Definition;
        target.OperatorViews.Add(View("Used", "different"));
        Assert.Throws<ProjectFormatException>(() => GroupBlockTransfer.Import(target, json, _ => false));
        Assert.Empty(target.GroupLibrary);
        Assert.Equal("different", System.Text.Encoding.UTF8.GetString(target.OperatorViews[0].Files[0].Data));
        var imported = GroupBlockTransfer.Import(target, json, _ => true);
        Assert.Equal("group", imported.Id);
        Assert.Single(target.OperatorViews);
        Assert.Equal("used", target.OperatorViews[0].Name);
        Assert.Empty(OperatorViewValidation.Errors(target));
        Assert.Throws<ProjectFormatException>(() => GroupBlockTransfer.Import(target, json, _ => true));
        var fresh = Project().Definition;
        GroupBlockTransfer.Import(fresh, json, _ => throw new InvalidOperationException("unexpected question"));
        Assert.Single(fresh.OperatorViews);
    }
    [Fact]
    public void Nested_groups_with_existing_identical_view_reuse_profile_and_commands_import_export()
    {
        var source = Project();
        source.Definition.OperatorViews.Add(View("Shared"));
        source.Definition.GroupLibrary.Add(new("nested", "Nested", new GroupDefinition("nested-body", "Body").Add(Step("inner", "Shared"))));
        var call = BlockCatalog.Default.Create(BlockCatalog.GroupBlock, "nested-call", parameters: new Dictionary<string,string> { ["Baustein"] = "nested" });
        source.Definition.GroupLibrary.Add(new("outer", "Outer", new GroupDefinition("outer-body", "Body").Add(call)));
        var path = Path.Combine(_root, "group.tgroup.json");
        var dialogs = new TransferDialogs { File = path };
        var library = new LibraryViewModel(new EditorViewModel(source, dialogs: dialogs));
        library.SelectedGroup = library.GroupBlocks.Single(block => block.Id == "outer");
        library.ExportGroupCommand.Execute(null);
        Assert.True(File.Exists(path));
        var target = Project();
        target.Definition.OperatorViews.Add(View("shared"));
        var targetEditor = new EditorViewModel(target, dialogs: dialogs);
        var targetLibrary = new LibraryViewModel(targetEditor);
        targetLibrary.ImportGroupCommand.Execute(null);
        Assert.Equal(2, target.Definition.GroupLibrary.Count);
        Assert.Single(target.Definition.OperatorViews);
        Assert.Equal("outer", targetLibrary.SelectedGroup!.Id);
        Assert.Empty(OperatorViewValidation.Errors(target.Definition));
        targetLibrary.ImportGroupCommand.Execute(null);
        Assert.Contains("existiert bereits", targetLibrary.Message);
        targetLibrary.SelectedGroup = null;
        targetLibrary.ExportGroupCommand.Execute(null);
        Assert.Contains("auswählen", targetLibrary.Message);
        dialogs.File = null;
        targetLibrary.ImportGroupCommand.Execute(null);
    }

    [Fact]
    public void Folder_commands_report_invalid_import_and_keep_existing_data()
    {
        var input = Path.Combine(_root, "input");
        Directory.CreateDirectory(input);
        var dialogs = new TransferDialogs { Folder = input };
        var editor = new EditorViewModel(Project(), dialogs: dialogs);
        var vm = new OperatorViewsViewModel(editor);
        vm.ImportCommand.Execute(null);
        Assert.Contains("index.html", vm.Status);
        Assert.Empty(vm.Views);
        File.WriteAllText(Path.Combine(input, "index.html"), "hello");
        vm.ImportCommand.Execute(null);
        Assert.Single(vm.Views);
        Assert.Single(vm.Files);
        Assert.Empty(vm.Diagnostics);
        vm.ReplaceCommand.Execute(null);
        vm.ProgramView = "input";
        vm.DeleteCommand.Execute(null);
        Assert.Contains("Programmweite", vm.Status);
        vm.ProgramView = "";
        vm.Name = "Renamed";
        vm.RenameCommand.Execute(null);
        dialogs.Folder = Path.Combine(_root, "out");
        vm.ExportCommand.Execute(null);
        Assert.True(File.Exists(Path.Combine(dialogs.Folder, "index.html")));
        vm.DeleteCommand.Execute(null);
        Assert.Empty(vm.Views);
        vm.ExportCommand.Execute(null);
        Assert.Contains("auswählen", vm.Status);
        dialogs.Folder = null;
        vm.ImportCommand.Execute(null);
    }

    [Fact]
    public void In_memory_size_and_invalid_name_or_null_data_are_reported()
    {
        var bad = new OperatorViewDefinition(" ", [new("index.html", null!), new("a.png", new byte[OperatorViewValidation.MaximumFileBytes]),
            new("b.png", new byte[OperatorViewValidation.MaximumFileBytes]), new("c.png", new byte[OperatorViewValidation.MaximumFileBytes]),
            new("d.png", new byte[OperatorViewValidation.MaximumFileBytes]), FileData("e.css")]);
        var issues = OperatorViewValidation.Validate(bad);
        Assert.Contains(issues, issue => issue.Message.Contains("Name", StringComparison.Ordinal));
        Assert.Contains(issues, issue => issue.Message.Contains("Dateiinhalt", StringComparison.Ordinal));
        Assert.Contains(issues, issue => issue.Message.Contains("20 MB", StringComparison.Ordinal));
        Assert.NotEmpty(OperatorViewValidation.Validate(new("null", null!)));
    }

    [Fact]
    public void Clipboard_preserves_embedded_views_across_copy_cut_duplicate_and_projects()
    {
        var source = Project();
        source.Definition.OperatorViews.AddRange([View("used"), View("exit"), View("unused")]);
        var group = new GroupDefinition("group", "Group").Add(Step("inner", "used"));
        group.ExitGroup = new GroupDefinition("exit-group", "Exit").Add(Step("exit-step", "exit"));
        source.Definition.Loop.Add(group);
        var sourceEditor = new EditorViewModel(source);
        var duplicate = sourceEditor.Duplicate(sourceEditor.FindNode("inner"));
        Assert.Equal("used", duplicate!.Step!.OperatorView);
        Assert.Equal(3, source.Definition.OperatorViews.Count);
        sourceEditor.Copy(sourceEditor.FindNode("group"));
        var target = Project();
        target.Definition.OperatorViews.Add(View("used", "different"));
        var dialogs = new TransferDialogs { Accept = false };
        var targetEditor = new EditorViewModel(target, dialogs: dialogs);
        targetEditor.SelectedNode = targetEditor.FindNode("loop");
        Assert.Null(targetEditor.Paste());
        Assert.Single(target.Definition.OperatorViews);
        Assert.Empty(target.Definition.Loop.Children);
        Assert.Contains("Namenskonflikt", targetEditor.Notice);
        dialogs.Accept = true;
        var pasted = targetEditor.Paste();
        Assert.NotNull(pasted);
        Assert.Equal(new[] { "exit", "used" }, target.Definition.OperatorViews.Select(view => view.Name).Order());
        Assert.Empty(OperatorViewValidation.Errors(target.Definition));
        Assert.Contains(pasted.Group!.Descendants().OfType<StepDefinition>(), step => step.OperatorView == "exit");
        sourceEditor.Cut(sourceEditor.FindNode("inner"));
        Assert.Null(source.Definition.Find("inner"));
        sourceEditor.SelectedNode = sourceEditor.FindNode("group");
        Assert.Equal("used", sourceEditor.Paste()!.Step!.OperatorView);
        // A stale clipboard must never allow a failed copy to delete the wrong step.
        var wrong = Step("wrong", "missing");
        source.Definition.Loop.Add(wrong);
        sourceEditor.RebuildTree();
        sourceEditor.Cut(sourceEditor.FindNode("wrong"));
        Assert.Same(wrong, source.Definition.Find("wrong"));
        Assert.Contains("Werkeransicht", sourceEditor.Notice);
    }

    private sealed class TransferDialogs : Testumgebung.Presentation.Mvvm.IFileDialogService
    {
        public string? Folder { get; set; }
        public string? File { get; set; }
        public string? OpenProject() => null;
        public string? SaveProject(string suggestedName) => null;
        public void ShowError(string message) { }
        public void OpenExternal(string path) { }
        public string? OpenFolder(string title) => Folder;
        public string? OpenFile(string title, string filter) => File;
        public string? SaveFile(string title, string filter, string suggestedName) => File;
        public bool Accept { get; set; } = true;
        public bool ConfirmReplace(string message) => Accept;
    }
}
