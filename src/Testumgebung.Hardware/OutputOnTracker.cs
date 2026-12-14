using System.Collections.Concurrent;
using Testumgebung.Contracts;

namespace Testumgebung.Hardware;

/// <summary>One monotonic clock per physical channel, shared by every alias of that channel.</summary>
public sealed class OutputOnTracker(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<(string Device, string Channel), OutputOnChannel> _channels = new();

    public OutputOnChannel Register(string device, string channel, string station, string resource, double seconds, double? greaterThan)
        => _channels.GetOrAdd((device, channel), _ => new(_clock, station, resource, seconds, greaterThan));

    public OutputOnChannel? Find(string device, string channel)
        => _channels.GetValueOrDefault((device, channel));

    public IEnumerable<OutputOnChannel> Channels => _channels.Select(entry => entry.Value);

    public bool HasActive => _channels.Any(entry => entry.Value.IsOn);
    public bool HasTrackedForDevice(string device) => _channels.Keys.Any(key => key.Device == device);
    public bool HasActiveForDevice(string device) => _channels.Any(entry => entry.Key.Device == device && entry.Value.IsOn);
    public bool HasExpired => Channels.Any(channel => channel.Snapshot() is { } active && active.Elapsed.TotalSeconds >= active.LimitSeconds);

    public void ConfirmSafe(string device)
    {
        foreach (var entry in _channels)
            if (entry.Key.Device == device) entry.Value.ConfirmOff();
    }

    public void ClearConfiguration() => _channels.Clear();
}

public sealed record OutputOnSnapshot(string Station, string Resource, TimeSpan Elapsed, double LimitSeconds, bool WarningIssued);

/// <summary>Atomic state; neither the watchdog nor an output callback waits for a device or UI lock.</summary>
public sealed class OutputOnChannel(TimeProvider clock, string station, string resource, double limitSeconds, double? greaterThan) : IOutputActivity
{
    private sealed record Active(long Started, string Station, string Resource, bool Warned);
    private Active? _active;
    public bool IsOn => Volatile.Read(ref _active) is not null;

    public void Written(string sourceStation, string sourceResource, double value)
        => SetOn(sourceStation, sourceResource, !double.IsFinite(value) || (greaterThan is { } threshold ? value > threshold : value != 0));

    public void CurveChanged(string sourceStation, string sourceResource, bool on) => SetOn(sourceStation, sourceResource, on);

    private void SetOn(string sourceStation, string sourceResource, bool on)
    {
        if (!on) { ConfirmOff(); return; }
        if (Volatile.Read(ref _active) is not null) return;
        Interlocked.CompareExchange(ref _active, new(clock.GetTimestamp(),
            string.IsNullOrEmpty(sourceStation) ? station : sourceStation,
            string.IsNullOrEmpty(sourceResource) ? resource : sourceResource, false), null);
    }

    public void ConfirmOff() => Interlocked.Exchange(ref _active, null);

    public OutputOnSnapshot? Snapshot()
    {
        var active = Volatile.Read(ref _active);
        return active is null ? null : new(active.Station, active.Resource, clock.GetElapsedTime(active.Started), limitSeconds, active.Warned);
    }

    public OutputOnSnapshot? TakeWarning()
    {
        var active = Volatile.Read(ref _active);
        if (active is null || active.Warned) return null;
        var elapsed = clock.GetElapsedTime(active.Started);
        if (elapsed < TimeSpan.FromSeconds(limitSeconds * .8) || elapsed >= TimeSpan.FromSeconds(limitSeconds)) return null;
        if (!ReferenceEquals(Interlocked.CompareExchange(ref _active, active with { Warned = true }, active), active)) return null;
        return new(active.Station, active.Resource, elapsed, limitSeconds, true);
    }
}

/// <summary>One logical group command may affect multiple physical output channels.</summary>
public sealed class OutputOnGroup(IReadOnlyList<OutputOnChannel> channels) : IOutputActivity
{
    public void Written(string station, string resource, double value)
    {
        foreach (var channel in channels) channel.Written(station, resource, value);
    }

    public void CurveChanged(string station, string resource, bool on)
    {
        foreach (var channel in channels) channel.CurveChanged(station, resource, on);
    }
}

/// <summary>A mapped compound channel observes only the successfully reported physical channels.</summary>
public sealed class MappedOutputOnGroup(IReadOnlyDictionary<string, OutputOnChannel> channels) : IOutputActivity
{
    public void Written(string station, string resource, double value)
    {
        foreach (var channel in channels.Values) channel.Written(station, resource, value);
    }

    public void CurveChanged(string station, string resource, bool on)
    {
        foreach (var channel in channels.Values) channel.CurveChanged(station, resource, on);
    }

    public void ChannelWritten(string station, string resource, string channel, double value)
    {
        if (channels.TryGetValue(channel, out var output)) output.Written(station, resource, value);
    }

    public void CurveChannelEnabled(string station, string resource, string channel)
    {
        if (channels.TryGetValue(channel, out var output)) output.CurveChanged(station, resource, true);
    }
}


/// <summary>DAQ waveform starts energize selected physical channels; stopping the task does not guarantee zero volts.</summary>
public sealed class DaqWaveformOutputActivity(OutputOnTracker tracker, string device, string aggregateChannel) : IOutputActivity
{
    public void Written(string station, string resource, double value)
        => tracker.Find(device, aggregateChannel)?.Written(station, resource, value);

    public void CurveChanged(string station, string resource, bool on)
        => tracker.Find(device, aggregateChannel)?.CurveChanged(station, resource, on);

    public void CurveChannelEnabled(string station, string resource, string channel)
    {
        tracker.Find(device, channel.ToUpperInvariant())?.CurveChanged(station, resource, true);
        CurveChanged(station, resource, true);
    }
}
