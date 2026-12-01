using System.Diagnostics;
using System.Text.Json;
using System.IO;

namespace ExternalDrivePanel;

public enum PortableStage { Discovery, DeviceOpen, Enumeration, MetadataSingle, MetadataBulk, BulkFallback, ThumbnailFetch, ThumbnailDecode, UiApply, FirstItemRendered, FirstThumbnailRendered, TransferRead, TransferVerify, WorkerQueue }
public sealed record PortableTiming(PortableStage Stage, long Operation, double Milliseconds, long Count, long Bytes);
public sealed record PortableFailure(PortableAccessStage Stage, string HResult, long Operation, string? Api = null);
public sealed record PortableLifecycleSample(string Event, long Connection, int Count, long Timestamp);

/// <summary>Bounded, on-demand diagnostic snapshot. No names, paths, device IDs or automatic log writes.</summary>
public static class PortablePerformance
{
    private static readonly object Sync = new();
    private static readonly Queue<PortableTiming> Samples = [];
    private static readonly HashSet<(PortableStage, long)> Milestones = [];
    private static long _operation;
    private static readonly Queue<PortableFailure> Failures = [];
    private static readonly Queue<PortableLifecycleSample> Lifetimes = [];
    public static void Lifecycle(string action, long connection = 0, int count = 0)
    { lock (Sync) { while (Lifetimes.Count >= 256) Lifetimes.Dequeue(); Lifetimes.Enqueue(new(action, connection, count, Timestamp())); } }
    public static IReadOnlyList<PortableLifecycleSample> LifecycleSnapshot() { lock (Sync) return Lifetimes.ToArray(); }
    public static void Failure(PortableAccessStage stage, int code, long operation, string? api = null)
    { lock (Sync) { while (Failures.Count >= 128) Failures.Dequeue(); Failures.Enqueue(new(stage, $"0x{code:X8}", operation, api)); } }
    public static IReadOnlyList<PortableFailure> FailureSnapshot() { lock (Sync) return Failures.ToArray(); }
    public static long NewOperation() => Interlocked.Increment(ref _operation);
    public static long Timestamp() => Stopwatch.GetTimestamp();
    public static void Record(PortableStage stage, long started, long operation = 0, long count = 0, long bytes = 0)
    {
        var sample = new PortableTiming(stage, operation, Stopwatch.GetElapsedTime(started).TotalMilliseconds, count, bytes);
        lock (Sync) { while (Samples.Count >= 512) Samples.Dequeue(); Samples.Enqueue(sample); }
    }
    public static void MarkOnce(PortableStage stage, long started, long operation)
    {
        if (operation == 0) return;
        lock (Sync)
        {
            if (Milestones.Count > 256) Milestones.RemoveWhere(item => item.Item2 < operation - 64);
            if (!Milestones.Add((stage, operation))) return;
        }
        Record(stage, started, operation);
    }
    public static IReadOnlyList<PortableTiming> Snapshot() { lock (Sync) return Samples.ToArray(); }
    public static async Task SaveAsync(string path)
    {
        using var process = Process.GetCurrentProcess();
        var data = new { CapturedUtc = DateTime.UtcNow, Note = "Durations overlap; do not sum stages. No device-original integrity or real-device benchmark is implied.",
            ManagedBytes = GC.GetTotalMemory(false), WorkingSetBytes = process.WorkingSet64, Capacity = 512, Samples = Snapshot(), FailureCapacity = 128, Failures = FailureSnapshot(), LifecycleCapacity = 256, Lifecycle = LifecycleSnapshot(), TimestampFrequency = Stopwatch.Frequency };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
    }
}
