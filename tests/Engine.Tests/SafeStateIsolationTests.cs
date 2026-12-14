using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Testumgebung.Contracts;
using Testumgebung.Hardware;
using Testumgebung.Instruments;
using Testumgebung.Instruments.Communication;
using Testumgebung.Persistence.Stations;
using Testumgebung.Persistence;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Engine.Tests;

public sealed class SafeStateIsolationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unconfirmed_shutdown_does_not_erase_output_time(bool emergency)
    {
        var coordinator = Coordinator(new Driver(_ => throw new IOException("defekt")), new Driver(_ => Task.CompletedTask));
        var failed = coordinator.Pool.Outputs.Register("d0", "OUT", "Platz", "r0", 3, null);
        var healthy = coordinator.Pool.Outputs.Register("d1", "OUT", "Platz", "r1", 3, null);
        failed.Written("Platz", "r0", 1); healthy.Written("Platz", "r1", 1);
        var problems = emergency ? coordinator.SafeStateAllEmergency() : await coordinator.SafeStateAsync("Platz");
        Assert.Single(problems);
        Assert.True(failed.IsOn);
        Assert.False(healthy.IsOn);
    }
    [Fact]
    public async Task Emergency_three_phase_failure_keeps_every_phase_error()
    {
        var first = new Driver(_ => throw new IOException("L1"));
        var second = new Driver(_ => throw new IOException("L2"));
        var third = new Driver(_ => Task.CompletedTask);
        using var source = new ThreePhaseAcSource("fixture", [first, second, third]);
        using var scope = HardwareExecution.EnterEmergency();
        var error = await Assert.ThrowsAsync<InstrumentException>(() => source.SafeStateAsync(default));
        Assert.Equal(2, Assert.IsType<AggregateException>(error.InnerException).InnerExceptions.Count);
        Assert.All(new[] { first, second, third }, driver => Assert.Equal(1, driver.Attempts));
    }

    [Fact]
    public async Task Emergency_workers_share_one_deadline_and_quarantine_unfinished_devices()
    {
        using var release = new ManualResetEventSlim();
        var hanging = new Driver(_ => { release.Wait(); return Task.CompletedTask; });
        var failed = new Driver(_ => throw new CommunicationException("Notabschaltung defekt"));
        var healthy = new Driver(_ => Task.CompletedTask);
        var coordinator = Coordinator(hanging, failed, healthy);
        var timer = Stopwatch.StartNew();
        try
        {
            var problems = coordinator.SafeStateAllEmergency(TimeSpan.FromMilliseconds(300));
            Assert.InRange(timer.Elapsed.TotalSeconds, .2, 2);
            Assert.Equal(2, problems.Count);
            Assert.Contains(problems, item => item.Contains("Gerät 0") && item.Contains("Zeitlimit", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(problems, item => item.Contains("Gerät 1") && item.Contains("Notabschaltung defekt"));
            Assert.All(new[] { hanging, failed, healthy }, driver => Assert.Equal(1, driver.Attempts));
            Assert.Throws<InvalidOperationException>(() => coordinator.Pool.Reset());
        }
        finally { release.Set(); }
        await hanging.Completed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Until(() => coordinator.TryBeginRun("Platz", Kit.Test(Kit.Group("check"))) is null);
        coordinator.EndRun("Platz");
        coordinator.Pool.Reset();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_device_is_attempted_despite_arbitrary_driver_errors(bool all)
    {
        var first = new Driver(_ => throw new CommunicationException("Verbindung defekt"));
        var second = new Driver(_ => throw new AggregateException(new IOException("Phase defekt")));
        var third = new Driver(_ => Task.CompletedTask);
        var coordinator = Coordinator(first, second, third);
        IReadOnlyList<string>? notification = null;
        coordinator.SafeStateFailed += problems => notification = problems;
        var problems = all ? await coordinator.SafeStateAllAsync() : await coordinator.SafeStateAsync("Platz");
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, item => item.Contains("Gerät 0") && item.Contains("Verbindung defekt"));
        Assert.Contains(problems, item => item.Contains("Gerät 1") && item.Contains("Phase defekt"));
        Assert.Equal(problems, notification);
        Assert.All(new[] { first, second, third }, driver => Assert.Equal(1, driver.Attempts));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Synchronous_and_async_hangs_share_one_budget_and_late_results_do_not_change_it(bool lateFailure)
    {
        using var release = new ManualResetEventSlim();
        var asyncRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sync = new Driver(_ => { release.Wait(); return Task.CompletedTask; });
        var asynchronous = new Driver(_ => asyncRelease.Task);
        var coordinator = Coordinator(sync, asynchronous, new Driver(_ => { healthy.SetResult(); return Task.CompletedTask; }));
        var notifications = 0;
        coordinator.SafeStateFailed += _ => Interlocked.Increment(ref notifications);
        using var diagnostics = new LateTraceListener();
        Trace.Listeners.Add(diagnostics);
        var timer = Stopwatch.StartNew();
        try
        {
            var shutdown = coordinator.SafeStateAllAsync();
            await healthy.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var problems = await shutdown.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.InRange(timer.Elapsed.TotalSeconds, 4.5, 8);
            Assert.Equal(2, problems.Count);
            Assert.All(problems, item => Assert.Contains("Zeitlimit", item));
            release.Set();
            if (lateFailure) asyncRelease.SetException(new IOException("später Fehler"));
            else asyncRelease.SetResult();
            await Task.WhenAll(sync.Completed.Task, asynchronous.Completed.Task).WaitAsync(TimeSpan.FromSeconds(2));
            await diagnostics.Completed.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Contains(diagnostics.Lines, line => line.Contains(lateFailure ? "später Fehler" : "nachträglich beendet"));
            Assert.Equal(2, problems.Count);
            Assert.Equal(1, notifications);
        }
        finally { release.Set(); asyncRelease.TrySetResult(); Trace.Listeners.Remove(diagnostics); }
    }

    [Fact]
    public async Task Cooperative_timeout_and_outer_cancellation_are_reported_per_device()
    {
        var coordinator = Coordinator(new Driver(token => Task.Delay(Timeout.Infinite, token)));
        Assert.Contains("Zeitlimit", Assert.Single(await coordinator.SafeStateAllAsync()));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var problems = await coordinator.SafeStateAllAsync(cancellation.Token);
        Assert.Single(problems);
        Assert.DoesNotContain("Zeitlimit", problems[0]);
    }

    [Fact]
    public async Task Three_phase_errors_are_instrument_errors_and_other_phases_are_attempted()
    {
        var bad = new Driver(_ => throw new CommunicationException("L1 defekt"));
        var good = new Driver(_ => Task.CompletedTask);
        using var three = new ThreePhaseAcSource("three", [bad, good, good]);
        var error = await Assert.ThrowsAsync<InstrumentException>(() => three.SafeStateAsync(default));
        Assert.IsType<AggregateException>(error.InnerException);
        Assert.Contains("L1 defekt", error.Message);
        Assert.Equal(2, good.Attempts);
        var problems = await Coordinator(three).SafeStateAllAsync();
        Assert.Contains("L1 defekt", Assert.Single(problems));
    }

    [Fact]
    public async Task Three_phase_synchronous_hang_does_not_delay_other_phases()
    {
        using var release = new ManualResetEventSlim();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new Driver(_ => { release.Wait(); return Task.CompletedTask; });
        using var three = new ThreePhaseAcSource("three", [blocked, new Driver(_ => { reached.SetResult(); return Task.CompletedTask; }), new Driver(_ => Task.CompletedTask)]);
        var shutdown = three.SafeStateAsync(default);
        try { await reached.Task.WaitAsync(TimeSpan.FromSeconds(2)); }
        finally { release.Set(); }
        await shutdown.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task View_model_converts_unexpected_shutdown_exceptions_to_problems()
    {
        var coordinator = Coordinator(new Driver(_ => throw new IOException("Gerätefehler")));
        coordinator.SafeStateFailed += _ => throw new ApplicationException("Unerwarteter Abschaltfehler");
        var project = new TestProject(Kit.Test(Kit.Group("loop")));
        var station = new StationViewModel("Platz", () => project, coordinator.Resources, coordinator: coordinator);
        var method = typeof(StationViewModel).GetMethod("SafeStateAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var problems = await (Task<IReadOnlyList<string>>)method.Invoke(station, null)!;
        Assert.Equal("Unerwarteter Abschaltfehler", Assert.Single(problems));
    }

    [Fact]
    public async Task Daqmx_attempts_remaining_analog_and_digital_outputs_after_channel_errors()
    {
        var api = DispatchProxy.Create<IDaqmxApi, FaultingDaqApi>();
        var proxy = (FaultingDaqApi)api;
        using var device = new DaqmxDevice("Dev1", api, DaqIoTests.Options(("Sichere Ausgänge", "Dev1/port1/line0=0;Dev1/port1/line1=0")));
        await device.WriteAsync("Dev1/ao1", 3, default);
        await device.WriteAsync("Dev1/port1/line1", 1, default);
        var error = await Assert.ThrowsAsync<InstrumentException>(() => device.SafeStateAsync(default));
        Assert.Contains("ao0", error.Message);
        Assert.Equal(2, Assert.IsType<AggregateException>(error.InnerException).InnerExceptions.Count);
        Assert.Equal(0, proxy.Simulator.AoValue(1));
        Assert.Equal(0, proxy.Simulator.DoValue(1));
        Assert.Contains(proxy.Simulator.Calls, item => item.Contains("Dev1/port1/line1"));
        Assert.Equal(0, proxy.Simulator.OpenTasks);
    }

    [Theory]
    [InlineData("Chroma", "OUTP:REL OFF")]
    [InlineData("EtEaq", "SOUR OFF")]
    public async Task Second_shutdown_command_gets_a_fresh_token_after_first_gate_timeout(string kind, string second)
    {
        await using var lab = new SimulatedLab();
        using var session = new ScpiSession(lab.AcSource.Resource);
        using ScpiInstrument device = kind == "Chroma" ? new Chroma61602Source(session) : new EtEaq1000Source("EAQ-1000", session);
        session.CheckErrors = false;
        var gate = Field<SemaphoreSlim>(session, "_gate");
        await gate.WaitAsync();
        var shutdown = device.SafeStateAsync(default);
        try { await Task.Delay(TimeSpan.FromMilliseconds(5300)); }
        finally { gate.Release(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shutdown.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Contains(session.Log, line => line.Contains("→ " + second));
    }

    [Fact]
    public async Task Custom_shutdown_does_not_wait_forever_for_session_gate()
    {
        await using var lab = new SimulatedLab();
        using var session = new ScpiSession(lab.AcSource.Resource);
        using var device = new CustomTextInstrument(new CustomDeviceProfile
        {
            Id = "fixture", Name = "fixture", SafeCommands = "OUTP OFF",
            Channels = [new() { Name = "OUT", Unit = "bool", Min = 0, Max = 1, WriteCommand = "OUTP {value}" }]
        }, session);
        var gate = Field<SemaphoreSlim>(session, "_gate");
        await gate.WaitAsync();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => device.SafeStateAsync(default).WaitAsync(TimeSpan.FromSeconds(7)));
        }
        finally { gate.Release(); }
    }

    [Fact]
    public async Task Daq_io_gate_wait_is_bounded_named_and_cancellable()
    {
        using var device = new DaqIoDevice(DaqModels.Simulation, "T7", "blocked-gate", DaqIoTests.Options(("Sichere Ausgänge", "DAC0=0")));
        var gate = Field<SemaphoreSlim>(device, "_gate");
        await gate.WaitAsync();
        try
        {
            var error = await Assert.ThrowsAsync<TimeoutException>(() => device.ReadAsync("AIN0", default).WaitAsync(TimeSpan.FromSeconds(7)));
            Assert.Contains(device.Name, error.Message);
            using var cancel = new CancellationTokenSource(50);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => device.ReadAsync("AIN0", cancel.Token));
            using var safeCancel = new CancellationTokenSource(50);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => device.SafeStateAsync(safeCancel.Token));
            Assert.Throws<TimeoutException>(() => device.GetCapabilities("AIN0"));
        }
        finally { gate.Release(); }
        await device.WriteAsync("DAC0", 1, default);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Timed_out_device_blocks_reuse_and_replacement_until_actual_completion(bool lateFailure)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = Coordinator(new Driver(_ => release.Task), new Driver(_ => Task.CompletedTask));
        var setup = coordinator.Setup;
        setup.Stations.Add(new StationConfig { Name = "Gemeinsam", Resources = [new ResourceAssignment { Name = "shared", Device = "d0", Channel = "OUT" }] });
        setup.Stations.Add(new StationConfig { Name = "Unabhängig", Resources = [new ResourceAssignment { Name = "other", Device = "d1", Channel = "OUT" }] });
        var definition = Kit.Test(Kit.Group("loop"));
        try
        {
            Assert.Contains("Zeitlimit", Assert.Single(await coordinator.SafeStateAsync("Platz")));
            Assert.Contains("Gerät 0", coordinator.TryBeginRun("Platz", definition));
            Assert.Contains("Abschaltauftrag", coordinator.TryBeginRun("Gemeinsam", definition));
            Assert.Throws<StationSetupException>(() => coordinator.Pool.Get(setup, "Gemeinsam", "d0"));
            Assert.Null(coordinator.TryBeginRun("Unabhängig", definition));
            coordinator.EndRun("Unabhängig");
            Assert.NotNull(coordinator.Pool.Get(setup, "Unabhängig", "d1"));
            Assert.Throws<InvalidOperationException>(() => coordinator.Pool.Reset());
            coordinator.LoadError = "Konfiguration prüfen";
            Assert.Throws<InvalidOperationException>(() => coordinator.Replace(new StationSetup()));
            Assert.Same(setup, coordinator.Setup);
            Assert.Equal("Konfiguration prüfen", coordinator.LoadError);
            coordinator.LoadError = null;
            if (lateFailure) release.SetException(new IOException("später Fehler"));
            else release.SetResult();
            await Until(() => coordinator.TryBeginRun("Gemeinsam", definition) is null);
            coordinator.EndRun("Gemeinsam");
            Assert.Same(coordinator.Pool.Adapters["d0"], coordinator.Pool.Get(setup, "Gemeinsam", "d0"));
            coordinator.Replace(new StationSetup());
            Assert.Empty(coordinator.Pool.Adapters);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task Completing_one_of_two_shutdowns_does_not_unlock_the_still_busy_device()
    {
        var releases = new[] { new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var calls = 0;
        var coordinator = Coordinator(new Driver(_ => releases[Interlocked.Increment(ref calls) - 1].Task));
        var first = coordinator.SafeStateAllAsync();
        var second = coordinator.SafeStateAllAsync();
        try
        {
            await Until(() => Volatile.Read(ref calls) == 2);
            releases[0].SetResult();
            await Task.WhenAny(first, second).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Throws<StationSetupException>(() => coordinator.Pool.Get(coordinator.Setup, "Platz", "d0"));
            releases[1].SetResult();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.NotNull(coordinator.Pool.Get(coordinator.Setup, "Platz", "d0"));
        }
        finally { foreach (var release in releases) release.TrySetResult(); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rejected_editor_save_preserves_the_file_and_active_configuration(bool selectionEditor, bool existingFile)
    {
        var directory = Path.Combine(Path.GetTempPath(), "tu-pending-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var driver = new Driver(_ => release.Task);
        var project = SampleProjects.AcPruefung();
        var setup = StationSetup.Default(project, 1);
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var store = new StationSetupStore(Path.Combine(directory, "stations.json"));
        var key = DevicePool.InstanceKey(setup.Devices[0], setup.Stations[0].Name);
        Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add(key, driver);
        try
        {
            if (existingFile) store.Save(setup);
            var originalFile = existingFile ? await File.ReadAllTextAsync(store.Path) : null;
            Assert.Contains("Zeitlimit", Assert.Single(await coordinator.SafeStateAsync(setup.Stations[0].Name)));
            Action save;
            Func<string?> error;
            Func<bool> dirty;
            if (selectionEditor)
            {
                var page = new SelectionPageViewModel(coordinator, store, null, () => [], () => false, new QueueDispatcher());
                page.UseSelection = true;
                page.UseManual = true;
                save = page.Save;
                error = () => page.Error;
                dirty = () => page.IsDirty;
            }
            else
            {
                var page = new StationsViewModel(coordinator, new EditorViewModel(project), store, new QueueDispatcher(), () => false);
                page.AddStationCommand.Execute(null);
                save = page.Save;
                error = () => page.Error;
                dirty = () => page.IsDirty;
            }
            save();
            Assert.Contains("Abschaltaufträge", error());
            Assert.True(dirty());
            Assert.Same(setup, coordinator.Setup);
            Assert.Same(driver, coordinator.Pool.Adapters[key]);
            Assert.Equal(originalFile, File.Exists(store.Path) ? await File.ReadAllTextAsync(store.Path) : null);
            Assert.False(File.Exists(store.Path + ".tmp"));
            release.SetResult();
            Assert.True(coordinator.AcknowledgeStartup(setup.Stations[0].Name, "Werker", "Geräte nach Zeitlimit geprüft"));
            await Until(() => coordinator.TryBeginRun(setup.Stations[0].Name, project.Definition) is null);
            coordinator.EndRun(setup.Stations[0].Name);
            save();
            Assert.Null(error());
            Assert.False(dirty());
            Assert.NotSame(setup, coordinator.Setup);
            var saved = Assert.IsType<StationSetup>(store.Load());
            if (selectionEditor) Assert.NotNull(saved.Stations[0].Selection);
            else Assert.Equal(2, saved.Stations.Count);
        }
        finally
        {
            release.TrySetResult();
            // This directory is exclusively created by this test.
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rejected_profile_apply_preserves_project_and_editor_until_shutdown_ends(bool command)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var driver = new Driver(_ => release.Task);
        var coordinator = Coordinator(driver);
        var project = new TestProject(Kit.Test(Kit.Group("loop")));
        var original = new CustomDeviceProfile
        {
            Id = "profile", Name = "Original", SafeCommands = "OFF",
            Channels = [new() { Name = "OUT", Unit = "V", Min = 0, Max = 10, WriteCommand = "OUT {value}" }]
        };
        project.DeviceProfiles.Add(original);
        var signature = original.Signature();
        var editor = new EditorViewModel(project);
        var page = new StationsViewModel(coordinator, editor, null, new QueueDispatcher(), () => false);
        page.DeviceProfiles[0].Name = "Geändert";
        page.DeviceProfiles[0].Channels[0].Max = 5;
        var draftSignature = page.DeviceProfiles[0].Signature();
        var initialDirty = editor.IsDirty;
        try
        {
            Assert.Contains("Zeitlimit", Assert.Single(await coordinator.SafeStateAllAsync()));
            if (command) page.ApplyProfilesCommand.Execute(null);
            else Assert.False(page.ApplyProfiles());
            Assert.Contains("Geräteprofile nicht übernommen", page.Error);
            Assert.Contains("Abschaltaufträge", page.Error);
            Assert.Same(original, Assert.Single(project.DeviceProfiles));
            Assert.Equal(signature, original.Signature());
            Assert.Equal(draftSignature, page.DeviceProfiles[0].Signature());
            Assert.Equal(initialDirty, editor.IsDirty);
            Assert.False(page.IsDirty);
            Assert.Same(driver, coordinator.Pool.Adapters["d0"]);
            release.SetResult();
            Assert.True(coordinator.AcknowledgeStartup("Platz", "Werker", "Geräte nach Zeitlimit geprüft"));
            await Until(() => coordinator.TryBeginRun("Platz", project.Definition) is null);
            coordinator.EndRun("Platz");
            Assert.True(page.ApplyProfiles());
            Assert.Null(page.Error);
            Assert.True(editor.IsDirty);
            Assert.True(page.IsDirty);
            Assert.Equal(draftSignature, Assert.Single(project.DeviceProfiles).Signature());
            Assert.NotSame(page.DeviceProfiles[0], project.DeviceProfiles[0]);
            Assert.Empty(coordinator.Pool.Adapters);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public void Disposal_failures_cannot_interrupt_the_saved_and_active_configuration_commit()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tu-disposal-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var calls = new List<string>();
        var committedDuringCleanup = false;
        StationCoordinator? coordinator = null;
        StationSetup? replacement = null;
        var store = new StationSetupStore(Path.Combine(directory, "stations.json"));
        var first = new Driver(_ => Task.CompletedTask, () =>
        {
            calls.Add("first");
            committedDuringCleanup = ReferenceEquals(replacement, coordinator!.Setup) && store.Load()!.Stations.Count == 2;
            throw new InstrumentException("Native Close defekt");
        });
        var second = new Driver(_ => Task.CompletedTask, () => { calls.Add("second"); throw new IOException("Weiterer Close-Fehler"); });
        var third = new Driver(_ => Task.CompletedTask, () => calls.Add("third"));
        coordinator = Coordinator(first, second, third);
        var original = coordinator.Setup;
        replacement = original.Clone();
        replacement.Stations.Add(new StationConfig { Name = "Neu" });
        var notifications = 0;
        coordinator.SetupChanged += () => notifications++;
        using var output = new StringWriter();
        using var listener = new TextWriterTraceListener(output);
        Trace.Listeners.Add(listener);
        try
        {
            store.Save(original);
            coordinator.Replace(replacement, () => store.Save(replacement));
            Assert.Same(replacement, coordinator.Setup);
            Assert.Equal(2, store.Load()!.Stations.Count);
            Assert.True(committedDuringCleanup);
            Assert.Equal(new[] { "first", "second", "third" }, calls);
            Assert.Equal(1, notifications);
            Assert.Empty(coordinator.Pool.Adapters);
            Assert.Contains("Native Close defekt", output.ToString());
            Assert.Contains("Weiterer Close-Fehler", output.ToString());
        }
        finally { Trace.Listeners.Remove(listener); Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void Failed_persistence_keeps_the_active_configuration_and_devices_untouched()
    {
        var disposed = 0;
        var driver = new Driver(_ => Task.CompletedTask, () => disposed++);
        var coordinator = Coordinator(driver);
        var original = coordinator.Setup;
        coordinator.LoadError = "Bisheriger Zustand";
        var notifications = 0;
        coordinator.SetupChanged += () => notifications++;
        Assert.Throws<IOException>(() => coordinator.Replace(original.Clone(), () => throw new IOException("Speichern fehlgeschlagen")));
        Assert.Same(original, coordinator.Setup);
        Assert.Same(driver, coordinator.Pool.Adapters["d0"]);
        Assert.Equal("Bisheriger Zustand", coordinator.LoadError);
        Assert.Equal(0, disposed);
        Assert.Equal(0, notifications);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Editors_report_success_after_save_even_if_old_device_disposal_fails(bool selectionEditor)
    {
        var directory = Path.Combine(Path.GetTempPath(), "tu-disposal-editor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var project = SampleProjects.AcPruefung();
            var setup = StationSetup.Default(project, 1);
            var coordinator = new StationCoordinator(setup, new ResourceManager());
            var store = new StationSetupStore(Path.Combine(directory, "stations.json"));
            store.Save(setup);
            var key = DevicePool.InstanceKey(setup.Devices[0], setup.Stations[0].Name);
            var disposed = 0;
            var driver = new Driver(_ => Task.CompletedTask, () => { disposed++; throw new InstrumentException("LJM Close fehlgeschlagen"); });
            Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add(key, driver);
            if (selectionEditor)
            {
                var page = new SelectionPageViewModel(coordinator, store, null, () => [], () => false, new QueueDispatcher());
                page.UseSelection = true;
                page.UseManual = true;
                page.Save();
                Assert.Null(page.Error);
                Assert.False(page.IsDirty);
                Assert.NotNull(coordinator.Setup.Stations[0].Selection);
                Assert.NotNull(store.Load()!.Stations[0].Selection);
            }
            else
            {
                var page = new StationsViewModel(coordinator, new EditorViewModel(project), store, new QueueDispatcher(), () => false);
                page.AddStationCommand.Execute(null);
                page.Save();
                Assert.Null(page.Error);
                Assert.False(page.IsDirty);
                Assert.Equal(2, coordinator.Setup.Stations.Count);
                Assert.Equal(2, store.Load()!.Stations.Count);
            }
            Assert.Equal(1, disposed);
            Assert.NotSame(setup, coordinator.Setup);
            Assert.Empty(coordinator.Pool.Adapters);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static async Task Until(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(2), "Abschaltauftrag wurde nicht rechtzeitig freigegeben.");
            await Task.Delay(10);
        }
    }

    private static StationCoordinator Coordinator(params IHardwareAdapter[] drivers)
    {
        var setup = new StationSetup
        {
            Devices = drivers.Select((_, index) => new DeviceConfig { Id = $"d{index}", Name = $"Gerät {index}", Shared = true }).ToList(),
            Stations = [new StationConfig { Name = "Platz", Resources = drivers.Select((_, index) => new ResourceAssignment { Name = $"r{index}", Device = $"d{index}", Channel = "OUT" }).ToList() }]
        };
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var storage = Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices");
        for (var index = 0; index < drivers.Length; index++) storage.Add($"d{index}", drivers[index]);
        return coordinator;
    }

    internal static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private sealed class Driver(Func<CancellationToken, Task> safe, Action? dispose = null) : IInstrumentDriver
    {
        public int Attempts;
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Name => "fixture";
        public string Adapter => "fixture";
        public string Model => "fixture";
        public string Resource => "fixture";
        public IReadOnlyList<InstrumentChannel> Channels => [];
        public IReadOnlyList<string> Log => [];
        public ChannelCapabilities GetCapabilities(string channel) => new("V", 0, 10);
        public Task<double> ReadAsync(string channel, CancellationToken cancellationToken) => Task.FromResult(0d);
        public Task WriteAsync(string channel, double value, CancellationToken cancellationToken) => Task.CompletedTask;
        public async Task SafeStateAsync(CancellationToken token)
        {
            Interlocked.Increment(ref Attempts);
            try { await safe(token); }
            finally { Completed.TrySetResult(); }
        }
        public Task<InstrumentProbe> ProbeAsync(CancellationToken token) => Task.FromResult(new InstrumentProbe(true, "fixture", [], []));
        public void Dispose() => dispose?.Invoke();
    }

    public class FaultingDaqApi : DispatchProxy
    {
        public SimulatedDaqmxApi Simulator { get; } = new(false);
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name is "CreateAOVoltageChan" or "CreateDOChan" && args![1] is string channel &&
                (channel.EndsWith("ao0", StringComparison.Ordinal) || channel.EndsWith("line0", StringComparison.Ordinal)))
                throw new InstrumentException("Fehler auf " + channel);
            try { return targetMethod.Invoke(Simulator, args); }
            catch (TargetInvocationException error) { ExceptionDispatchInfo.Capture(error.InnerException!).Throw(); throw; }
        }
    }

    private sealed class LateTraceListener : TraceListener
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Lines = new();
        public readonly TaskCompletionSource Completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (message?.Contains("sicherer Zustand nach Zeitlimit", StringComparison.Ordinal) != true) return;
            Lines.Enqueue(message);
            if (Lines.Count >= 2) Completed.TrySetResult();
        }
    }
}
