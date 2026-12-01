using System.IO;
using System.Runtime.InteropServices;

namespace ExternalDrivePanel;

public enum PortableAccessStage { Discovery, DeviceOpen, FolderOpen, FolderRead, MetadataSingle, MetadataBulk, RecoveryEnumeration, RecoveryReset, ReadDeadline, ResourceOpen, ResourceRead }
public sealed class PortableAccessException : IOException
{
    public PortableAccessStage Stage { get; }
    public string? Api { get; }
    public PortableAccessException(PortableAccessStage stage, Exception error, string? api = null) : base("Portable device access failed at " + stage, error)
    { Stage = stage; Api = api; HResult = error.HResult; }
}
public interface IPortableRecoverySource
{
    Task InvalidateDeviceAsync(string device, CancellationToken cancellation);
}
public static class PortableRecovery
{
    public static bool InvalidObjects(int code) => unchecked((uint)code) is 0x80042008 or 0x80042009 or 0x80042013 or 0x8004201A or 0x80070015 or 0x802A0002;
    public static bool Retryable(int code) => InvalidObjects(code) || unchecked((uint)code) is 0x800700AA or 0x80070005;
    public static Exception Failure(PortableAccessStage stage, Exception error, long operation = 0, string? api = null)
    {
        var wrapped = error as PortableAccessException ?? new PortableAccessException(stage, error, api);
        PortablePerformance.Failure(wrapped.Stage, wrapped.HResult, operation, wrapped.Api);
        DiagnosticLog.Record("portable.access." + wrapped.Stage, wrapped);
        return wrapped;
    }
    public sealed record Location(string Id, string Name, (string Id, string Name)[] Parents);
    public static async Task<Location> ResolveAsync(IPortableMediaSource source, string device, string deviceName, IReadOnlyList<string> folderNames,
        long operation, CancellationToken cancellation)
    {
        var root = new Location(PortableMediaPolicy.RootId, deviceName, []); var current = root;
        if (folderNames.Count > 16) return root;
        foreach (var name in folderNames)
        {
            await using var reader = await PortableFolderReader.OpenAsync(source, device, current.Id, operation, cancellation);
            var matches = new List<PortableMediaItem>(); var offset = 0; bool more;
            do
            {
                var page = await reader.ReadNextAsync(16, cancellation);
                if (page.HasMore && page.NextOffset <= offset) throw new InvalidDataException("Non-advancing recovery enumeration.");
                matches.AddRange(page.Items.Where(i => i.IsFolder && i.DeviceId == device && i.ParentId == current.Id && i.Name == name));
                offset = page.NextOffset; more = page.HasMore;
                if (matches.Count > 1 || offset >= 256 && more) return root; // Never guess a different folder.
            } while (more);
            if (matches.Count != 1) return root;
            current = new(matches[0].Id, matches[0].Name, [.. current.Parents, (current.Id, current.Name)]);
        }
        return current;
    }
}
