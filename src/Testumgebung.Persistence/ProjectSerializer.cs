/**
 * @file
 * @brief Überführt das Prüfmodell in das versionierte Projektformat und validiert eingelesene Definitionen.
 */

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Testumgebung.Contracts;
using Testumgebung.Domain.Code;
using Testumgebung.Domain.Definitions;
using Testumgebung.Domain.Storage;
using Testumgebung.Domain.Curves;
using Testumgebung.Engine.Blocks;

namespace Testumgebung.Persistence;

/// <summary>Projektdatei konnte nicht gelesen oder geschrieben werden.</summary>
public sealed class ProjectFormatException(string message) : Exception(message);

/// <summary>Simulierte Ressource eines Projekts (bis zur eigentlichen Prüfplatzkonfiguration in späteren Etappen).</summary>
/// <param name="Frequency">&gt; 0: Kanal liefert zusätzlich eine Sinuskurve mit Effektivwert <paramref name="Value"/>.</param>
/// <param name="Phase">Phasenlage der Sinuskurve in Grad.</param>
public sealed record SimulatedResource(string Name, string Channel, string Unit, double Value, bool RequiresLock = false, double Min = -1e9, double Max = 1e9, double Noise = 0,
    double Frequency = 0, double Phase = 0);

/// <summary>Projekt = Prüfablauf plus Simulationskonfiguration.</summary>
public sealed class TestProject(TestDefinition definition)
{
    public TestDefinition Definition { get; set; } = definition;
    public string? Description { get; set; }
    public SortedDictionary<string, SortedDictionary<string, string>> LimitSets { get; } = new(StringComparer.Ordinal);
    public List<SimulatedResource> Simulation { get; } = [];

    /// <summary>Simulierte Kurvenausgänge (z. B. programmierbare AC-Quelle) mit Rückwirkung auf Messkanäle.</summary>
    public List<SimulatedOutput> SimulationOutputs { get; } = [];

    /// <summary>Simulierte Prüflingskommunikation (Byte-Strom, Modbus, CAN) nach Regeln.</summary>
    public List<SimulatedComm> SimulationComm { get; } = [];
    public List<Testumgebung.Instruments.CustomDeviceProfile> DeviceProfiles { get; } = [];
}

/// <summary>
/// Simulierte Kommunikationsschnittstelle des Prüflings: abstrakter Name, Kanal der Simulation, Art und Regeln
/// (siehe <see cref="Testumgebung.Hardware.CommSimulation"/>).
/// </summary>
public sealed record SimulatedComm(string Name, string Channel, Testumgebung.Hardware.CommKind Kind, string Rules, bool RequiresLock = false);

/// <summary>
/// Simulierter Kurvenausgang: Fähigkeiten (Einheit, Bereich, Abtastraten, Kanäle) und Rückwirkung
/// „Kurvenkanal=Messkanal“ (z. B. „L1=u1;L2=u2;L3=u3“), damit die Ausgabe messbar ist.
/// </summary>
public sealed record SimulatedOutput(string Name, string Channel, string Unit, double Min, double Max, string SampleRates,
    string Channels, string Feedback = "", bool ExplicitTimes = false, int MaxSamples = 1_000_000, bool RequiresLock = false);

/// <summary>
/// Lesbares, versioniertes JSON-Format für Projektdefinitionen (Abschnitt 11).
/// Node-IDs bleiben erhalten; nur Schritte aus dem Bausteinkatalog sind speicherbar.
/// </summary>
public sealed class ProjectSerializer(BlockCatalog catalog)
{
    public const string FormatName = "testumgebung.projekt";
    public const int FormatVersion = 3;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public ProjectSerializer() : this(BlockCatalog.Default)
    {
    }

    public string Serialize(TestProject project)
    {
        var def = project.Definition;
        var dto = new ProjectDto
        {
            Format = FormatName,
            FormatVersion = RequiredTraceFormat(def),
            Name = def.Name,
            Version = def.Version,
            PythonEnvironmentId = def.PythonEnvironmentId,
            Description = project.Description,
            LimitSets = project.LimitSets.Count == 0 ? null : project.LimitSets,
            Assemblies = def.Assemblies.Count == 0 ? null : def.Assemblies.OrderBy(managedAssembly => managedAssembly.Name, StringComparer.Ordinal).ToList(),
            Variables = def.Root.Variables.Select(ToDto).ToList(),
            Init = ToDto(def.Init),
            Loop = ToDto(def.Loop),
            Finalization = ToDto(def.Finalization),
            Simulation = project.Simulation.ToList(),
            SimulationOutputs = project.SimulationOutputs.Count == 0 ? null : project.SimulationOutputs.ToList(),
            SimulationComm = project.SimulationComm.Count == 0 ? null : project.SimulationComm.ToList(),
            DeviceProfiles = project.DeviceProfiles.Count == 0 ? null : project.DeviceProfiles.ToList(),
            Library = def.Library.Count == 0 ? null : def.Library.Select(ToDto).ToList(),
            GroupLibrary = def.GroupLibrary.Count == 0 ? null : def.GroupLibrary.Select(groupBlock => new GroupBlockDto
            {
                Id = groupBlock.Id,
                Name = groupBlock.Name,
                Version = groupBlock.Version,
                Description = groupBlock.Description,
                Ports = groupBlock.Ports.Select(ToDto).ToList(),
                Body = ToDto(groupBlock.Body),
            }).ToList(),
            Curves = def.Curves.Versions.Count == 0 ? null : def.Curves.Versions.Select(ToDto).ToList(),
            OperatorLayout = def.Layout.IsDefault ? null : def.Layout.Clone(),
            BusDatabases = def.BusDatabases.Count == 0 ? null : def.BusDatabases.Select(database => new BusDatabaseDto
            {
                Name = database.Name,
                Format = database.Format == Testumgebung.Contracts.BusDatabaseFormat.Ldf ? "LDF" : "DBC",
                FileName = database.FileName,
                Content = database.Content,
            }).ToList(),
        };
        WriteOperatorViews(dto, def);
        return JsonSerializer.Serialize(dto, Options);
    }

    private static void WriteOperatorViews(ProjectDto dto, TestDefinition def)
    {
        dto.OperatorViews = def.OperatorViews.Count == 0 ? null : def.OperatorViews.OrderBy(view => view.Name, StringComparer.Ordinal)
            .Select(view => view with { Files = view.Files.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray() }).ToList();
        dto.ProgramOperatorView = string.IsNullOrEmpty(def.ProgramOperatorView) ? null : def.ProgramOperatorView;
        dto.ProgramOperatorViewLiveData = def.ProgramOperatorViewLiveData ? null : false;
    }

    public TestProject Deserialize(string json) => DeserializeProject(json, null);

    private TestProject DeserializeProject(string json, string? nameOverride)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            ValidateCollectionEntries(document.RootElement, "$");
            return ReadProject(json, nameOverride);
        }
        catch (ProjectFormatException) { throw; }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException
            or NullReferenceException or FormatException or OverflowException or KeyNotFoundException
            or IndexOutOfRangeException or BlockConfigurationException)
        {
            throw new ProjectFormatException($"Projektdatei enthält ungültige Daten: {error.Message}");
        }
    }

    private static void ValidateCollectionEntries(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var entry in element.EnumerateArray())
            {
                var entryPath = $"{path}[{index++}]";
                if (entry.ValueKind == JsonValueKind.Null)
                    throw new ProjectFormatException($"Leerer Listeneintrag bei {entryPath}.");
                ValidateCollectionEntries(entry, entryPath);
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
                ValidateCollectionEntries(property.Value, $"{path}.{property.Name}");
        }
    }

    private static int RequiredTraceFormat(TestDefinition definition)
    {
        var steps = definition.AllNodes().OfType<StepDefinition>().ToArray();
        if (steps.Any(step => TraceBlocks.UsesExtendedSlopeTrigger(step) || TraceBlocks.UsesIndependentTime(step))) return 3;
        return steps.Any(TraceBlocks.UsesSlopeStart) ? 2 : 1;
    }

    private TestProject ReadProject(string json, string? nameOverride)
    {
        ProjectDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ProjectDto>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new ProjectFormatException($"Projektdatei ist kein gültiges JSON: {ex.Message}");
        }
        if (dto is null || dto.Format != FormatName) throw new ProjectFormatException("Keine Projektdatei der Testumgebung.");
        if (dto.FormatVersion > FormatVersion) throw new ProjectFormatException($"Formatversion {dto.FormatVersion} wird von dieser Anwendung nicht unterstützt.");
        if (dto.Init is null || dto.Loop is null || dto.Finalization is null) throw new ProjectFormatException("Init, Loop oder Finalization fehlt.");

        var def = new TestDefinition(nameOverride ?? dto.Name ?? "Unbenannt", dto.Version ?? "0.1", FromDto(dto.Init), FromDto(dto.Loop), FromDto(dto.Finalization));
        def.PythonEnvironmentId = dto.PythonEnvironmentId;
        foreach (var variableDto in dto.Variables ?? []) def.Root.Variables.Add(FromDto(variableDto, "Hauptablauf"));
        ReadLibraries(dto, def);
        if (dto.FormatVersion < RequiredTraceFormat(def))
            throw new ProjectFormatException($"Aktive Triggeroptionen benötigen Projektformat {RequiredTraceFormat(def)}.");
        ReadOperatorViews(dto, def);
        var project = new TestProject(def) { Description = dto.Description };
        ReadLimitSets(dto.LimitSets, project);
        ReadSimulation(dto, project);
        ReadDeviceProfiles(dto.DeviceProfiles, project);
        var duplicate = def.AllNodes().GroupBy(node => node.Id, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null) throw new ProjectFormatException($"Knoten-ID „{duplicate.Key}“ ist mehrfach vergeben.");
        return project;
    }

    private static void ReadLimitSets(IReadOnlyDictionary<string, SortedDictionary<string, string>>? sets, TestProject project)
    {
        if (sets is null) return;
        foreach (var (name, values) in sets)
        {
            if (values is null || values.Any(entry => entry.Value is null))
                throw new ProjectFormatException($"Grenzwertsatz „{name}“ enthält ungültige Werte.");
            project.LimitSets.Add(name, new(values, StringComparer.Ordinal));
        }
    }

    private static void ReadSimulation(ProjectDto dto, TestProject project)
    {
        if (dto.Simulation is not null) project.Simulation.AddRange(dto.Simulation);
        if (dto.SimulationOutputs is not null) project.SimulationOutputs.AddRange(dto.SimulationOutputs);
        if (dto.SimulationComm is not null) project.SimulationComm.AddRange(dto.SimulationComm);
    }

    private static void ReadDeviceProfiles(List<Testumgebung.Instruments.CustomDeviceProfile>? profiles, TestProject project)
    {
        if (profiles is null) return;
        foreach (var profile in profiles)
        {
            if (profile is null) throw new ProjectFormatException("Ungültiges Geräteprofil.");
            var errors = profile.Validate();
            if (errors.Count > 0) throw new ProjectFormatException(string.Join(" ", errors));
            if (project.DeviceProfiles.Any(customDeviceProfile => customDeviceProfile.Id == profile.Id)) throw new ProjectFormatException("Geräteprofil-ID ist mehrfach vergeben.");
            project.DeviceProfiles.Add(profile);
        }
    }

    private void ReadLibraries(ProjectDto dto, TestDefinition def)
    {
        ReadManagedAssemblies(dto, def);
        foreach (var libraryBlockDto in dto.Library ?? []) def.Library.Add(FromDto(libraryBlockDto));
        ReadGroupLibrary(dto, def);
        foreach (var curveDto in dto.Curves ?? []) def.Curves.Add(FromDto(curveDto));
        if (dto.OperatorLayout is { } layout) def.Layout = layout.Clone();
        foreach (var busDatabaseDto in dto.BusDatabases ?? [])
        {
            var name = Require(busDatabaseDto.Name, "Busdatenbank-name");
            if (def.BusDatabases.Any(database => string.Equals(database.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new ProjectFormatException($"Busdatenbank '{name}' ist doppelt.");
            var format = string.Equals(busDatabaseDto.Format, "LDF", StringComparison.OrdinalIgnoreCase) ? Testumgebung.Contracts.BusDatabaseFormat.Ldf : Testumgebung.Contracts.BusDatabaseFormat.Dbc;
            def.BusDatabases.Add(new BusDatabaseDefinition(name, format, busDatabaseDto.Content ?? "", busDatabaseDto.FileName));
        }
    }

    private void ReadGroupLibrary(ProjectDto dto, TestDefinition def)
    {
        foreach (var groupBlockDto in dto.GroupLibrary ?? [])
        {
            if (groupBlockDto.Body is null) throw new ProjectFormatException($"Grafischer Baustein '{groupBlockDto.Name}': Körper fehlt.");
            var block = new GroupBlockDefinition(Require(groupBlockDto.Id, "Baustein-id"), groupBlockDto.Name ?? groupBlockDto.Id!, FromDto(groupBlockDto.Body))
            {
                Version = groupBlockDto.Version ?? "0.1",
                Description = groupBlockDto.Description,
            };
            foreach (var portDto in groupBlockDto.Ports ?? []) block.Ports.Add(FromDto(portDto, block.Name));
            def.GroupLibrary.Add(block);
        }
    }

    private static void ReadOperatorViews(ProjectDto dto, TestDefinition def)
    {
        def.OperatorViews.AddRange(dto.OperatorViews ?? []);
        def.ProgramOperatorView = string.IsNullOrEmpty(dto.ProgramOperatorView) ? null : dto.ProgramOperatorView;
        def.ProgramOperatorViewLiveData = dto.ProgramOperatorViewLiveData ?? true;
        var errors = OperatorViewValidation.StructuralErrors(def).ToArray();
        if (errors.Length != 0) throw new ProjectFormatException(string.Join(Environment.NewLine, errors));
    }

    private static void ReadManagedAssemblies(ProjectDto dto, TestDefinition def)
    {
        foreach (var assembly in dto.Assemblies ?? [])
        {
            try { ManagedAssemblyImport.Validate(assembly); }
            catch (ArgumentException ex) { throw new ProjectFormatException(ex.Message); }
            if (def.Assemblies.Any(managedAssembly => managedAssembly.Name.Equals(assembly.Name, StringComparison.OrdinalIgnoreCase)))
                throw new ProjectFormatException("DLL doppelt: " + assembly.Name);
            def.Assemblies.Add(assembly);
        }
    }

    public void Save(TestProject project, string path)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, Serialize(project));
        File.Move(temp, path, overwrite: true);
    }

    public TestProject Load(string path) => Deserialize(File.ReadAllText(path));

    public TestProject LoadTemplate(string path, string name)
    {
        var project = DeserializeProject(File.ReadAllText(path), name);
        project.Definition.Version = "0.1";
        return project;
    }

    /// <summary>Unveränderliche Kopie für einen Lauf: laufende Prüflinge behalten ihre gestartete Version.</summary>
    public TestProject Clone(TestProject project) => Deserialize(Serialize(project));

    // ------------------------------------------------------------------ Abbildung

    private static GroupDto ToDto(GroupDefinition group) => new()
    {
        Id = group.Id,
        Disabled = group.Disabled ? true : null,
        BreakpointRule = group.BreakpointRule == BreakpointRule.Default ? null : group.BreakpointRule,
        CodeBreakpointRules = group.CodeBreakpointRules.Count == 0 ? null : group.CodeBreakpointRules,
        Name = group.Name,
        Description = group.Description,
        Variables = group.Variables.Select(ToDto).ToList(),
        Condition = group.EntryCondition,
        Repeat = new RepeatDto
        {
            Mode = group.Repetition.Mode,
            Count = group.Repetition.Mode == RepeatMode.Count ? group.Repetition.Count : null,
            DurationMs = group.Repetition.Mode == RepeatMode.Duration ? group.Repetition.Duration.TotalMilliseconds : null,
            Expression = group.Repetition.Expression,
            StopWithinIteration = group.Repetition.StopWithinIteration ? true : null,
        },
        ResultBeforeRepeat = group.ResultBeforeRepeat,
        LoopWatchdogRounds = group.LoopWatchdogRounds,
        Parallel = group.Parallel ? true : null,
        Exit = group.ExitGroup is null ? null : ToDto(group.ExitGroup),
        Resources = group.Resources.Count == 0 ? null : group.Resources.ToList(),
        ResourceTimeoutMs = group.ResourceTimeout?.TotalMilliseconds,
        InterfaceBoundary = group.IsInterfaceBoundary ? true : null,
        DutRun = group.IsDutRun ? true : null,
        DutIdVariable = group.IsDutRun ? group.DutIdVariable : null,
        Children = group.Children.Select(ToDto).ToList(),
        Storage = ToDto(group.Storage),
    };

    private static StorageDto? ToDto(StorageSettings storageSettings) => storageSettings.IsInherit ? null : new StorageDto
    {
        Display = storageSettings.Display,
        File = storageSettings.File,
        FileWaveforms = storageSettings.FileWaveforms,
        Database = storageSettings.Database,
        DatabaseWaveforms = storageSettings.DatabaseWaveforms,
    };

    private static StorageSettings FromDto(StorageDto? storageDto)
        => storageDto is null ? StorageSettings.Inherit : new StorageSettings(storageDto.Display, storageDto.File, storageDto.FileWaveforms, storageDto.Database, storageDto.DatabaseWaveforms);

    private static LibraryBlockDto ToDto(CodeBlockDefinition codeBlock) => new()
    {
        Id = codeBlock.Id,
        Name = codeBlock.Name,
        Version = codeBlock.Version,
        Description = codeBlock.Description,
        Language = codeBlock.Language,
        Source = codeBlock.Source,
        Ports = codeBlock.Ports.Select(ToDto).ToList(),
    };

    private static PortDto ToDto(CodePort port) => new()
    {
        Name = port.Name,
        Type = port.Type,
        Direction = port.Direction,
        Unit = port.Unit,
        Description = port.Description,
        TestValue = port.TestValue is null ? null : FormatInitial(TypedValue.Coerce(port.TestValue, port.Type)),
    };

    private static CodePort FromDto(PortDto portDto, string blockName)
    {
        object? test = null;
        if (portDto.TestValue is not null)
        {
            try { test = TypedValue.Parse(portDto.TestValue, portDto.Type); }
            catch (TypeMismatchException ex) { throw new ProjectFormatException($"Baustein '{blockName}', Port '{portDto.Name}': {ex.Message}"); }
        }
        return new CodePort(Require(portDto.Name, "Portname"), portDto.Type, portDto.Direction, portDto.Unit, portDto.Description, test);
    }

    private static CodeBlockDefinition FromDto(LibraryBlockDto dto)
    {
        var block = new CodeBlockDefinition(Require(dto.Id, "Baustein-id"), dto.Name ?? dto.Id!)
        {
            Version = dto.Version ?? "0.1",
            Description = dto.Description,
            Language = dto.Language,
            Source = dto.Source ?? "",
        };
        foreach (var portDto in dto.Ports ?? []) block.Ports.Add(FromDto(portDto, block.Name));
        return block;
    }

    private static VariableDto ToDto(VariableDefinition variable) => new()
    {
        Name = variable.Name,
        Type = variable.Type,
        Initial = variable.Initial is null ? null : FormatInitial(TypedValue.Coerce(variable.Initial, variable.Type)),
    };

    private static VariableDefinition FromDto(VariableDto variableDto, string group)
    {
        object? initial = null;
        if (variableDto.Initial is not null)
        {
            try { initial = TypedValue.Parse(variableDto.Initial, variableDto.Type); }
            catch (TypeMismatchException ex) { throw new ProjectFormatException($"Gruppe '{group}', Variable '{variableDto.Name}': {ex.Message}"); }
        }
        return new VariableDefinition(Require(variableDto.Name, "Variablenname"), variableDto.Type, initial);
    }

    private static string FormatInitial(object value) => value is string text ? text : TypedValue.Format(value);

    private static NodeDto ToDto(NodeDefinition node) => node switch
    {
        GroupDefinition group => ToDto(group),
        StepDefinition step when step.BlockType is not null => new StepDto
        {
            Id = step.Id,
            Disabled = step.Disabled ? true : null,
            BreakpointRule = step.BreakpointRule == BreakpointRule.Default ? null : step.BreakpointRule,
            CodeBreakpointRules = step.CodeBreakpointRules.Count == 0 ? null : step.CodeBreakpointRules,
            Name = step.Name,
            Description = step.Description,
            Block = step.BlockType,
            OperatorView = string.IsNullOrEmpty(step.OperatorView) ? null : step.OperatorView,
            Parameters = step.Parameters.Where(parameter => parameter.Key != StepLimitOptions.Parameter || !string.IsNullOrEmpty(parameter.Value))
                .Where(parameter => parameter.Key != TraceBlocks.SlopeStartParameter || !string.IsNullOrEmpty(parameter.Value))
                .Where(parameter => !TraceBlocks.IsDefaultTriggerParameter(parameter.Key, parameter.Value))
                .Where(parameter => step.BlockType != TraceBlocks.Point
                || parameter.Key != TraceBlocks.AfterEndCallParameter || parameter.Value != TraceBlocks.AfterEndAutomatic)
                .ToDictionary(parameter => parameter.Key, parameter => parameter.Value),
            Storage = ToDto(step.Storage),
        },
        StepDefinition step2 => throw new ProjectFormatException($"Schritt '{step2.Name}' ({step2.Id}) stammt nicht aus dem Bausteinkatalog und kann nicht gespeichert werden."),
        _ => throw new ProjectFormatException($"Unbekannter Knotentyp {node.GetType().Name}."),
    };

    private GroupDefinition FromDto(GroupDto dto)
    {
        var group = new GroupDefinition(Require(dto.Id, "id"), dto.Name ?? dto.Id!)
        {
            Description = dto.Description,
            Disabled = dto.Disabled == true,
            ResultBeforeRepeat = dto.ResultBeforeRepeat,
            LoopWatchdogRounds = dto.LoopWatchdogRounds,
            Parallel = dto.Parallel ?? false,
            ResourceTimeout = dto.ResourceTimeoutMs is { } ms ? TimeSpan.FromMilliseconds(ms) : null,
            IsInterfaceBoundary = dto.InterfaceBoundary ?? false,
            IsDutRun = dto.DutRun ?? false,
            DutIdVariable = dto.DutIdVariable ?? "Kennung",
            Storage = FromDto(dto.Storage),
        };
        RestoreDebugRules(group, dto);
        try
        {
            group.EntryCondition = string.IsNullOrWhiteSpace(dto.Condition) ? null : dto.Condition;
        }
        catch (Exception ex)
        {
            throw new ProjectFormatException($"Gruppe '{group.Name}': Bedingung ungültig – {ex.Message}");
        }

        var repeatDto = dto.Repeat ?? new RepeatDto();
        group.Repetition = new Repetition(repeatDto.Mode, repeatDto.Count ?? 1, TimeSpan.FromMilliseconds(repeatDto.DurationMs ?? 0), repeatDto.Expression, repeatDto.StopWithinIteration == true);

        foreach (var variableDto in dto.Variables ?? []) group.Variables.Add(FromDto(variableDto, group.Name));
        if (dto.Resources is not null) group.Resources.AddRange(dto.Resources);
        if (dto.Exit is not null) group.ExitGroup = FromDto(dto.Exit);
        foreach (var child in dto.Children ?? [])
        {
            group.Children.Add(child switch
            {
                GroupDto cg => FromDto(cg),
                StepDto stepDto => FromStep(stepDto),
                _ => throw new ProjectFormatException("Unbekannter Knotentyp."),
            });
        }
        return group;
    }

    private StepDefinition FromStep(StepDto dto)
    {
        var type = Require(dto.Block, "block");
        if (!catalog.TryGet(type, out _)) throw new ProjectFormatException($"Schritt '{dto.Name}': unbekannter Baustein '{type}'.");
        var id = Require(dto.Id, "id");
        var step = CreateLoadedStep(dto, id, type);
        step.Description = dto.Description;
        step.OperatorView = string.IsNullOrEmpty(dto.OperatorView) ? null : dto.OperatorView;
        step.Disabled = dto.Disabled == true;
        RestoreDebugRules(step, dto);
        step.Storage = FromDto(dto.Storage);
        return step;
    }

    private StepDefinition CreateLoadedStep(StepDto dto, string id, string type)
    {
        if (type == BlockCatalog.SetRating && catalog.TryGet(BlockCatalog.Evaluate, out _))
            return MigrateFixedRating(dto, id);

        var replacement = ProcessBlocks.Replacement(type);
        if (CurveOutputBlocks.LegacyAction(type) is { } curveAction)
            replacement = (BlockCatalog.CurveOutput, curveAction);
        return replacement is { } target && catalog.TryGet(target.Type, out _)
            ? MigrateActionBlock(dto, id, type, target.Type, target.Action)
            : catalog.Create(type, id, dto.Name, dto.Parameters);
    }

    private StepDefinition MigrateFixedRating(StepDto dto, string id)
    {
        var parameters = new Dictionary<string, string>(dto.Parameters ?? [])
        {
            ["Art"] = BlockCatalog.FixedRatingMode
        };
        // These names had no effect in the legacy block.
        parameters.Remove("Wert");
        parameters.Remove("Einheit");
        parameters.Remove("Meldung");
        return catalog.Create(BlockCatalog.Evaluate, id, dto.Name ?? catalog.Get(BlockCatalog.SetRating).DisplayName, parameters);
    }

    private StepDefinition MigrateActionBlock(StepDto dto, string id, string type, string target, string action)
    {
        var parameters = new Dictionary<string, string>(dto.Parameters ?? []);
        parameters["Aktion"] = action;
        return catalog.Create(target, id, dto.Name ?? catalog.Get(type).DisplayName, parameters);
    }

    private static void RestoreDebugRules(NodeDefinition node, NodeDto dto)
    {
        try
        {
            node.BreakpointRule = dto.BreakpointRule ?? BreakpointRule.Default;
            node.BreakpointRule.Validate();
            foreach (var (line, rule) in dto.CodeBreakpointRules ?? [])
            {
                if (line < 1 || rule is null) throw new ProjectFormatException("Codehaltepunkt: gültige Zeile und Regel erforderlich.");
                rule.Validate(code: true);
                node.CodeBreakpointRules[line] = rule;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or Testumgebung.Domain.Expressions.ExpressionException)
        { throw new ProjectFormatException($"Haltebedingung in '{node.Name}' ungültig: {ex.Message}"); }
    }

    private static CurveDto ToDto(CurveDefinition curve) => new()
    {
        Id = curve.Id,
        Name = curve.Name,
        Version = curve.Version,
        Description = curve.Description,
        SampleRate = curve.SampleRate,
        Times = curve.Times is null ? null : Doubles(curve.Times),
        Channels = curve.Channels.Select(ch => new CurveChannelDto { Id = ch.Id, Unit = ch.Unit, Samples = Doubles(ch.Samples) }).ToList(),
        Origin = curve.Origin,
        Source = curve.SourceText,
        History = curve.History.Count == 0 ? null : curve.History.ToList(),
        CreatedBy = curve.CreatedBy,
        CreatedAt = curve.CreatedAt,
        Quality = curve.Quality,
        Sha256 = curve.ContentHash(),
    };

    private static CurveDefinition FromDto(CurveDto curveDto)
    {
        var name = curveDto.Name ?? curveDto.Id ?? "?";
        double[] Read(string? b64, string what)
        {
            try
            {
                var bytes = Convert.FromBase64String(b64 ?? "");
                if (bytes.Length % 8 != 0) throw new FormatException();
                var samples = new double[bytes.Length / 8];
                for (var index = 0; index < samples.Length; index++) samples[index] = System.Buffers.Binary.BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(index * 8));
                return samples;
            }
            catch (FormatException)
            {
                throw new ProjectFormatException($"Kurve '{name}': {what} nicht lesbar.");
            }
        }
        var curve = new CurveDefinition
        {
            Id = Require(curveDto.Id, "Kurven-id"),
            Name = name,
            Version = Require(curveDto.Version, "Kurvenversion"),
            Description = curveDto.Description,
            SampleRate = curveDto.SampleRate,
            Times = curveDto.Times is null ? null : Read(curveDto.Times, "Zeitpunkte"),
            Channels = (curveDto.Channels ?? []).Select(ch => new CurveChannel(Require(ch.Id, "Kanal"), ch.Unit ?? "", Read(ch.Samples, $"Kanal {ch.Id}"))).ToList(),
            Origin = curveDto.Origin,
            SourceText = curveDto.Source ?? "",
            History = curveDto.History ?? [],
            CreatedBy = curveDto.CreatedBy ?? "",
            CreatedAt = curveDto.CreatedAt,
            Quality = curveDto.Quality,
        };
        if (curveDto.Sha256 is { } hash && hash != curve.ContentHash())
            throw new ProjectFormatException($"Kurve '{name}' v{curve.Version}: Inhalt passt nicht zum gespeicherten Hash (verändert?).");
        return curve;
    }

    private static string Doubles(double[] values)
    {
        var bytes = new byte[values.Length * 8];
        for (var index = 0; index < values.Length; index++) System.Buffers.Binary.BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(index * 8), values[index]);
        return Convert.ToBase64String(bytes);
    }

    private static string Require(string? value, string what)
        => string.IsNullOrWhiteSpace(value) ? throw new ProjectFormatException($"Pflichtfeld '{what}' fehlt.") : value;

    // ------------------------------------------------------------------ DTOs

    private sealed class ProjectDto
    {
        public string? Format { get; set; }
        public int FormatVersion { get; set; }
        public string? PythonEnvironmentId { get; set; }
        public string? Name { get; set; }
        public string? Version { get; set; }
        public string? Description { get; set; }
        public IReadOnlyDictionary<string, SortedDictionary<string, string>>? LimitSets { get; set; }
        public List<VariableDto>? Variables { get; set; }
        public GroupDto? Init { get; set; }
        public GroupDto? Loop { get; set; }
        public GroupDto? Finalization { get; set; }
        public List<SimulatedResource>? Simulation { get; set; }
        public List<SimulatedOutput>? SimulationOutputs { get; set; }
        public List<SimulatedComm>? SimulationComm { get; set; }
        public List<Testumgebung.Instruments.CustomDeviceProfile>? DeviceProfiles { get; set; }
        public List<LibraryBlockDto>? Library { get; set; }
        public List<GroupBlockDto>? GroupLibrary { get; set; }
        public List<CurveDto>? Curves { get; set; }
        public OperatorLayout? OperatorLayout { get; set; }
        public List<BusDatabaseDto>? BusDatabases { get; set; }
        public List<ManagedAssembly>? Assemblies { get; set; }
        public List<OperatorViewDefinition>? OperatorViews { get; set; }
        public string? ProgramOperatorView { get; set; }
        public bool? ProgramOperatorViewLiveData { get; set; }
    }

    /// <summary>Busbeschreibung im Originaltext (DBC/LDF).</summary>
    private sealed class BusDatabaseDto
    {
        public string? Name { get; set; }
        public string? Format { get; set; }
        public string? FileName { get; set; }
        public string? Content { get; set; }
    }

    /// <summary>Kurvenversion; Samples als float64 little-endian, Base64.</summary>
    private sealed class CurveDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Version { get; set; }
        public string? Description { get; set; }
        public double SampleRate { get; set; }
        public string? Times { get; set; }
        public List<CurveChannelDto>? Channels { get; set; }
        public CurveOrigin Origin { get; set; }
        public string? Source { get; set; }
        public List<string>? History { get; set; }
        public string? CreatedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public string? Quality { get; set; }
        public string? Sha256 { get; set; }
    }

    private sealed class CurveChannelDto
    {
        public string? Id { get; set; }
        public string? Unit { get; set; }
        public string? Samples { get; set; }
    }

    private sealed class GroupBlockDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Version { get; set; }
        public string? Description { get; set; }
        public List<PortDto>? Ports { get; set; }
        public GroupDto? Body { get; set; }
    }

    private sealed class LibraryBlockDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Version { get; set; }
        public string? Description { get; set; }
        public CodeLanguage Language { get; set; }
        public string? Source { get; set; }
        public List<PortDto>? Ports { get; set; }
    }

    private sealed class PortDto
    {
        public string? Name { get; set; }
        public VarType Type { get; set; }
        public PortDirection Direction { get; set; }
        public string? Unit { get; set; }
        public string? Description { get; set; }
        public string? TestValue { get; set; }
    }

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "art")]
    [JsonDerivedType(typeof(GroupDto), "gruppe")]
    [JsonDerivedType(typeof(StepDto), "schritt")]
    private abstract class NodeDto
    {
        public bool? Disabled { get; set; }
        public BreakpointRule? BreakpointRule { get; set; }
        public Dictionary<int, BreakpointRule>? CodeBreakpointRules { get; set; }
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public StorageDto? Storage { get; set; }
    }

    /// <summary>Filter (Abschnitt 9.1); fehlende Werte = erben.</summary>
    private sealed class StorageDto
    {
        public bool? Display { get; set; }
        public bool? File { get; set; }
        public bool? FileWaveforms { get; set; }
        public bool? Database { get; set; }
        public bool? DatabaseWaveforms { get; set; }
    }

    private sealed class GroupDto : NodeDto
    {
        public List<VariableDto>? Variables { get; set; }
        public string? Condition { get; set; }
        public RepeatDto? Repeat { get; set; }
        public RepeatResultPolicy ResultBeforeRepeat { get; set; }
        public int? LoopWatchdogRounds { get; set; }
        public bool? Parallel { get; set; }
        public List<string>? Resources { get; set; }
        public double? ResourceTimeoutMs { get; set; }
        public bool? InterfaceBoundary { get; set; }
        public bool? DutRun { get; set; }
        public string? DutIdVariable { get; set; }
        public List<NodeDto>? Children { get; set; }
        public GroupDto? Exit { get; set; }
    }

    private sealed class StepDto : NodeDto
    {
        public string? Block { get; set; }
        public string? OperatorView { get; set; }
        public Dictionary<string, string>? Parameters { get; set; }
    }

    private sealed class VariableDto
    {
        public string? Name { get; set; }
        public VarType Type { get; set; }
        public string? Initial { get; set; }
    }

    private sealed class RepeatDto
    {
        public RepeatMode Mode { get; set; } = RepeatMode.Once;
        public int? Count { get; set; }
        public double? DurationMs { get; set; }
        public string? Expression { get; set; }
        public bool? StopWithinIteration { get; set; }
    }
}
