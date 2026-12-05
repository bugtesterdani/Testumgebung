using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Testumgebung.Contracts;
using Testumgebung.Hardware;
using Testumgebung.Instruments;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation;

using var release = new ManualResetEventSlim();
using var entered = new ManualResetEventSlim();
using var scpiOff = new ManualResetEventSlim();
var server = new TcpListener(IPAddress.Loopback, 0);
server.Start();
var port = ((IPEndPoint)server.LocalEndpoint).Port;
new Thread(() =>
{
    try
    {
        using var client = server.AcceptTcpClient();
        using var reader = new StreamReader(client.GetStream());
        if (reader.ReadLine() == "OUTP OFF") scpiOff.Set();
    }
    catch { }
}) { IsBackground = true }.Start();
var api = new SimulatedDaqmxApi(false);
using var daq = new DaqmxDevice("Dev1", api);
using var io = InstrumentCatalog.Create(DaqModels.Simulation, "T7", "emergency", new Dictionary<string, string> { ["Sichere Ausgänge"] = "DAC0=0", ["Rueckkopplung"] = "AIN0=DAC0" });
using var session = new ScpiSession($"TCPIP::127.0.0.1::{port}::SOCKET");
using var scpi = new KeysightAc6800Source("AC6802B", session);
session.CheckErrors = false;
try
{
    using (HardwareExecution.EnterEmergency())
    {
        daq.WriteAsync("Dev1/ao0", 4, default).GetAwaiter().GetResult();
        io.WriteAsync("DAC0", 3, default).GetAwaiter().GetResult();
    }
    var adapters = new IHardwareAdapter[] { daq, io, scpi };
    var setup = new StationSetup { Devices = adapters.Select((_, index) => new DeviceConfig { Id = $"d{index}", Name = $"Device {index}", Shared = true }).ToList() };
    var coordinator = new StationCoordinator(setup, new ResourceManager());
    var pool = (Dictionary<string, IHardwareAdapter>)typeof(DevicePool).GetField("_devices", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(coordinator.Pool)!;
    for (var index = 0; index < adapters.Length; index++) pool.Add($"d{index}", adapters[index]);
    ThreadPool.GetMaxThreads(out _, out var maxIo);
    if (!ThreadPool.SetMinThreads(1, 1) || !ThreadPool.SetMaxThreads(1, maxIo)) throw new Exception("Cannot restrict fixture pool");
    _ = Task.Run(() => { entered.Set(); release.Wait(); });
    if (!entered.Wait(TimeSpan.FromSeconds(2))) throw new Exception("Blocked worker never entered");
    var sentinel = Task.Run(() => true);
    if (sentinel.Wait(100)) throw new Exception("Fixture pool was not exhausted");
    var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
    bool stopped;
    if (args.Contains("watchdog", StringComparer.Ordinal))
    {
        var emergency = new EmergencyStop(coordinator, () => { }, errors.Enqueue);
        using var fired = new ManualResetEventSlim();
        using var watchdog = new SafetyWatchdog(new UnansweredInput(),
            () => [new("fixture", "Fixture", false, new() { OberflaecheOhneAntwort = 1 })],
            trip => { emergency.Trigger(trip.Cause); fired.Set(); }, log: errors.Enqueue);
        watchdog.Start();
        stopped = fired.Wait(TimeSpan.FromSeconds(4)) && emergency.Completion!.Wait(TimeSpan.FromSeconds(16));
    }
    else if (args.Contains("pc", StringComparer.Ordinal))
    {
        var emergency = new EmergencyStop(coordinator, () => { }, errors.Enqueue);
        emergency.Trigger(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, "Fixture", "Threadpool blockiert"));
        stopped = emergency.Completion!.Wait(TimeSpan.FromSeconds(16));
    }
    else stopped = RuntimeShutdown.Emergency(() => Task.FromResult(coordinator.SafeStateAllEmergency(TimeSpan.FromSeconds(1))), errors.Enqueue,
        budget: TimeSpan.FromSeconds(2));
    if (!stopped || sentinel.IsCompleted || api.AoValue(0) != 0 || !scpiOff.Wait(500))
        throw new Exception("Emergency commands depended on pool: " + string.Join("; ", errors.Select(error => error.Message)));
    using (HardwareExecution.EnterEmergency())
    {
        // DAC0 is write-only; configured analog feedback proves its actual value.
        if (io.ReadAsync("AIN0", default).GetAwaiter().GetResult() != 0) throw new Exception("DAQ-I/O output remained on");
        using var phases = new ThreePhaseAcSource("three", [daq, daq, daq]);
        phases.SafeStateAsync(default).GetAwaiter().GetResult();
    }
    Console.WriteLine("Native DAQ, DAQ-I/O, TCP-SCPI and three phases shut down with an exhausted pool.");
    return 0;
}
catch (Exception error) { Console.Error.WriteLine(error); return 1; }
finally { release.Set(); server.Stop(); }

sealed class UnansweredInput : Testumgebung.Presentation.Mvvm.IUiDispatcher
{
    public void Post(Action action) { }
    public void PostInput(Action action) { }
}
