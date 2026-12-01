using System.IO;

namespace ExternalDrivePanel;

public sealed record PortableDeviceInfo(string Id, string Name)
{
    public string? StableId { get; init; }
    public bool DeferStorageAccess { get; init; }
}
public sealed record PortableMediaItem(string DeviceId, string Id, string ParentId, string Name, bool IsFolder,
    long? Size, DateTime? DeviceDate, bool? ReportsCanDelete = null)
{
    public long PerformanceOperation { get; init; }
    public long PerformanceStarted { get; init; }
    public string Type => IsFolder ? Localization.T("폴더") : Path.GetExtension(Name).TrimStart('.').ToUpperInvariant();
    public string SizeText => Size is { } size ? $"{size:N0} B" : "—";
    public string DateText => DeviceDate?.ToString("g") ?? "—";
    public string GroupHint => IsFolder ? "" : Path.GetFileNameWithoutExtension(Name);
}
public sealed record PortableMediaPage(IReadOnlyList<PortableMediaItem> Items, int NextOffset, bool HasMore, int UnreadableItems = 0);

/// <summary>Device object IDs are never passed to filesystem or shell-file operations.</summary>
public interface IPortableMediaSource
{
    Task<IReadOnlyList<PortableDeviceInfo>> GetDevicesAsync(CancellationToken cancellation = default);
    Task<PortableMediaPage> ReadPageAsync(string deviceId, string parentId, int offset, CancellationToken cancellation);
    Task<byte[]?> ReadThumbnailAsync(PortableMediaItem item, CancellationToken cancellation);
    Task<long> CopyToAsync(PortableMediaItem item, Stream destination, IProgress<long>? progress, CancellationToken cancellation);
}

/// <summary>Random-access read handle; implementations retain all native ownership on their worker STA.</summary>
public interface IPortableStreamSource
{
    Task<IPortableReadStream> OpenReadAsync(PortableMediaItem item, CancellationToken cancellation);
    Task<IAsyncDisposable?> HoldReadSessionAsync(string deviceId, CancellationToken cancellation) => Task.FromResult<IAsyncDisposable?>(null);
}
public interface IPortableReadStream : IAsyncDisposable
{
    Task<int> ReadAsync(byte[] buffer, int count, CancellationToken cancellation);
    Task<long> SeekAsync(long offset, int origin, CancellationToken cancellation);
    Task<long> LengthAsync(CancellationToken cancellation);
}

/// <summary>Optional sequential folder cursor: first small batch can render before a 128-item page completes.</summary>
public interface IProgressivePortableMediaSource
{
    Task<IPortableFolderReader> OpenFolderAsync(string deviceId, string parentId, long operation, CancellationToken cancellation);
}
public interface IPortableIdleReleaseSource
{
    Task<IPortableFolderReader> OpenFolderAtAsync(string device, string parent, int offset, long operation, CancellationToken cancellation);
}
public interface IPortableFolderReader : IAsyncDisposable
{
    Task<PortableMediaPage> ReadNextAsync(int maximum, CancellationToken cancellation);
}
public static class PortableFolderReader
{
    public static Task<IPortableFolderReader> OpenAsync(IPortableMediaSource source, string device, string parent, long operation, CancellationToken cancellation) =>
        source is IProgressivePortableMediaSource progressive ? progressive.OpenFolderAsync(device, parent, operation, cancellation)
        : Task.FromResult<IPortableFolderReader>(new LegacyReader(source, device, parent));
    private sealed class LegacyReader(IPortableMediaSource source, string device, string parent) : IPortableFolderReader
    {
        private int _offset;
        public async Task<PortableMediaPage> ReadNextAsync(int maximum, CancellationToken cancellation)
        { var page = await source.ReadPageAsync(device, parent, _offset, cancellation); _offset = page.NextOffset; return page; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public static class PortableMediaPolicy
{
    public const int PageSize = 128;
    public const int ThumbnailLimit = 2 * 1024 * 1024;
    public const long PreviewLimit = 64 * 1024 * 1024;
    public const string RootId = "DEVICE";
    public static bool IsMedia(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".heic" or ".heif" or ".jpg" or ".jpeg" or ".png" or ".mov" or ".mp4" or ".m4v" or ".dng" or ".gif" or ".tif" or ".tiff";
    // Device CAN_DELETE alone is insufficient. No write/delete backend is exposed in this release.
    public static bool CanDelete(PortableMediaItem item) => false;
    public static string DeleteReason => Localization.T("삭제 잠김: 이 iPhone·iOS에서 실제 삭제 지원을 검증하지 않았습니다. iCloud 사진을 사용하면 삭제가 다른 기기에도 반영될 수 있습니다. iPhone에서 직접 확인해주세요.");
    public static string AccessError(Exception error) => error is OperationCanceledException
        ? Localization.T("취소했습니다. 완료된 복사본은 유지됩니다.")
        : error is UnauthorizedAccessException || error.HResult == unchecked((int)0x80070005)
        ? Localization.T("접근이 거부되었습니다. iPhone 잠금을 해제하고 ‘이 컴퓨터를 신뢰’를 승인한 뒤 새로고침해주세요.")
        : Localization.T("장치 또는 파일에 접근하지 못했습니다. USB 연결·잠금·신뢰 승인과 저장 공간을 확인한 뒤 새로고침해주세요.") + $" (0x{error.HResult:X8})";
}
