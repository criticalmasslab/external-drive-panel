using System.Runtime.InteropServices;

namespace ExternalDrivePanel;

internal static class PortableMetadataBatch
{
    // A null result means a known non-media object, whereas an absent key needs a fallback.
    public static async Task<(IReadOnlyList<PortableMediaItem> Items, int Unreadable)> ResolveAsync(string[] ids,
        Func<Task<Dictionary<string, PortableMediaItem?>>>? bulk, Func<string, PortableMediaItem?> single,
        Action bulkFailed, CancellationToken cancellation)
    {
        var values = new Dictionary<string, PortableMediaItem?>(StringComparer.Ordinal);
        if (bulk is not null)
        {
            try { values = await bulk(); }
            catch (COMException) { bulkFailed(); }
        }
        var unreadable = 0;
        foreach (var id in ids)
        {
            cancellation.ThrowIfCancellationRequested();
            if (values.ContainsKey(id)) continue;
            try { values[id] = single(id); }
            catch (COMException error) when (!PortableRecovery.InvalidObjects(error.HResult)) { unreadable++; }
        }
        return (ids.Where(values.ContainsKey).Select(id => values[id]).OfType<PortableMediaItem>().ToArray(), unreadable);
    }
}
