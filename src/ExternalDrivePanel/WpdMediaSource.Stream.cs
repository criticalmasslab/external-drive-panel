using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using static ExternalDrivePanel.WpdNative;

namespace ExternalDrivePanel;

public sealed partial class WpdMediaSource : IPortableStreamSource
{
    public Task<IAsyncDisposable?> HoldReadSessionAsync(string deviceId, CancellationToken cancellation) =>
        RunFor<IAsyncDisposable?>(deviceId, () => new HeldConnection(this, Acquire(deviceId)), cancellation);
    private sealed class HeldConnection(WpdMediaSource owner, Lease lease) : IAsyncDisposable
    {
        private bool _disposed;
        public async ValueTask DisposeAsync() => await owner.Run(() => { if (!_disposed) { _disposed = true; lease.Dispose(); } return true; }, CancellationToken.None);
    }
    public Task<IPortableReadStream> OpenReadAsync(PortableMediaItem item, CancellationToken cancellation) => RunFor<IPortableReadStream>(item.DeviceId, () =>
    {
        if (item.IsFolder) throw new IOException("Folder streams are not supported.");
        var lease = Acquire(item.DeviceId); Resources? resources = null; IStream? stream = null;
        var api = "IPortableDeviceContent.Transfer";
        try
        {
            lease.Session.Content.Transfer(out resources); uint optimal = 0;
            api = "IPortableDeviceResources.GetStream"; resources.GetStream(item.Id, DefaultResource, 0, ref optimal, out stream);
            PortablePerformance.Lifecycle("stream.open", lease.Epoch.Number);
            return new ReadHandle(this, lease, stream, item.PerformanceOperation);
        }
        catch (COMException error) { Release(stream); lease.Dispose(); throw PortableRecovery.Failure(PortableAccessStage.ResourceOpen, error, item.PerformanceOperation, api); }
        catch { Release(stream); lease.Dispose(); throw; }
        finally { Release(resources); }
    }, cancellation, item.PerformanceOperation);

    private sealed class ReadHandle(WpdMediaSource owner, Lease lease, IStream stream, long operation) : IPortableReadStream
    {
        private IStream? _stream = stream;
        public Task<int> ReadAsync(byte[] buffer, int count, CancellationToken cancellation) => owner.Run(() =>
        {
            ObjectDisposedException.ThrowIf(_stream is null, this);
            _ = lease.Session;
            if (count < 0 || count > buffer.Length || count > 65536) throw new ArgumentOutOfRangeException(nameof(count));
            var pointer = Marshal.AllocCoTaskMem(4); var started = PortablePerformance.Timestamp(); var read = 0;
            try { _stream.Read(buffer, count, pointer); read = Marshal.ReadInt32(pointer); if (read < 0 || read > count) throw new InvalidDataException(); return read; }
            catch (COMException error) { throw PortableRecovery.Failure(PortableAccessStage.ResourceRead, error, operation, "IStream.Read"); }
            finally { Marshal.FreeCoTaskMem(pointer); PortablePerformance.Record(PortableStage.TransferRead, started, operation, bytes: read); }
        }, cancellation, operation);
        public Task<long> SeekAsync(long offset, int origin, CancellationToken cancellation) => owner.Run(() =>
        {
            ObjectDisposedException.ThrowIf(_stream is null, this); _ = lease.Session; var pointer = Marshal.AllocCoTaskMem(8);
            try { _stream.Seek(offset, origin, pointer); return Marshal.ReadInt64(pointer); }
            finally { Marshal.FreeCoTaskMem(pointer); }
        }, cancellation, operation);
        public Task<long> LengthAsync(CancellationToken cancellation) => owner.Run(() =>
        { ObjectDisposedException.ThrowIf(_stream is null, this); _ = lease.Session; _stream.Stat(out var stat, 1); return stat.cbSize; }, cancellation, operation);
        public async ValueTask DisposeAsync() => await owner.Run(() =>
        { if (_stream is { } closing) { _stream = null; try { Release(closing); PortablePerformance.Lifecycle("stream.close", lease.Epoch.Number); } finally { lease.Dispose(); } } return true; }, CancellationToken.None, operation);
    }
}
