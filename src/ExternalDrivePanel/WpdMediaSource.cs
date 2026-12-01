using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Threading;
using static ExternalDrivePanel.WpdNative;

namespace ExternalDrivePanel;

/// <summary>All WPD COM lifetimes and streams remain on one dedicated STA. Opens GENERIC_READ only.</summary>
public sealed partial class WpdMediaSource : IPortableMediaSource, IProgressivePortableMediaSource
{
    private static readonly Lazy<Task<Dispatcher>> Worker = new(() =>
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var hr = OleInitialize(IntPtr.Zero);
            if (hr < 0) { ready.SetException(Marshal.GetExceptionForHR(hr)!); return; }
            try { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); }
            finally { OleUninitialize(); }
        }) { IsBackground = true, Name = "iPhone WPD read-only STA" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return ready.Task;
    });
    private readonly SemaphoreSlim _io = new(1);
    private Task<T> Run<T>(Func<T> work, CancellationToken cancellation, long operation = 0) => RunAsync(() => Task.FromResult(work()), cancellation, operation);
    private async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken cancellation, long operation = 0)
    {
        var queued = PortablePerformance.Timestamp(); await _io.WaitAsync(cancellation);
        try
        {
            var worker = await Worker.Value;
            return await (await worker.InvokeAsync(() => { PortablePerformance.Record(PortableStage.WorkerQueue, queued, operation); return work(); }, DispatcherPriority.Background, cancellation));
        }
        finally { _io.Release(); }
    }

    public Task<IReadOnlyList<PortableDeviceInfo>> GetDevicesAsync(CancellationToken cancellation = default) => Run<IReadOnlyList<PortableDeviceInfo>>(() =>
    {
        var discoveryStarted = PortablePerformance.Timestamp();
        var manager = Create<Manager>("0af10cec-2ecd-4b92-9581-34f6ae0637f3");
        var api = "IPortableDeviceManager.RefreshDeviceList";
        IntPtr memory = IntPtr.Zero; uint capacity = 0;
        try
        {
            manager.RefreshDeviceList(); api = "IPortableDeviceManager.GetDevices"; uint count = 0; manager.GetDevices(IntPtr.Zero, ref count);
            if (count == 0) return [];
            if (count > 1024) throw new IOException("Unexpected portable device count.");
            capacity = count; memory = Marshal.AllocCoTaskMem(checked((int)count * IntPtr.Size));
            for (var i = 0; i < count; i++) Marshal.WriteIntPtr(memory, i * IntPtr.Size, IntPtr.Zero);
            manager.GetDevices(memory, ref count);
            var devices = new List<PortableDeviceInfo>();
            for (var i = 0; i < Math.Min(count, capacity); i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var id = Marshal.PtrToStringUni(Marshal.ReadIntPtr(memory, i * IntPtr.Size));
                if (id is null) continue;
                // USB Apple vendor ID is stable even when a user renames their phone.
                // Excludes network WPD devices and other vendors. Apple USB may also expose an iPad.
                if (!id.Contains("USB", StringComparison.OrdinalIgnoreCase) || !id.Contains("VID_05AC", StringComparison.OrdinalIgnoreCase)) continue;
                api = "IPortableDeviceManager.GetDeviceFriendlyName"; uint length = 0; manager.GetDeviceFriendlyName(id, null, ref length);
                var name = new StringBuilder(checked((int)Math.Clamp(length, 1, 4096)));
                manager.GetDeviceFriendlyName(id, name, ref length);
                devices.Add(new(id, string.IsNullOrWhiteSpace(name.ToString()) ? "Apple USB" : name.ToString()) { StableId = PortableDeviceIdentity.Resolve(id), DeferStorageAccess = true });
            }
            return devices;
        }
        catch (COMException error) { throw PortableRecovery.Failure(PortableAccessStage.Discovery, error, 0, api); }
        finally
        {
            if (memory != IntPtr.Zero)
            {
                for (var i = 0; i < capacity; i++) Marshal.FreeCoTaskMem(Marshal.ReadIntPtr(memory, i * IntPtr.Size));
                Marshal.FreeCoTaskMem(memory);
            }
            Release(manager);
            PortablePerformance.Record(PortableStage.Discovery, discoveryStarted);
        }
    }, cancellation);

    public Task<PortableMediaPage> ReadPageAsync(string deviceId, string parentId, int offset, CancellationToken cancellation) => RunFor(deviceId, () =>
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        using var lease = Acquire(deviceId); var session = lease.Session;
        ObjectIds? ids = null; Keys? keys = null;
        try
        {
            var enumerationStarted = PortablePerformance.Timestamp();
            session.Content.EnumObjects(0, parentId, IntPtr.Zero, out ids);
            if (offset > 0) ids.Skip((uint)offset);
            var batch = new string[PortableMediaPolicy.PageSize]; uint fetched = 0;
            var hr = ids.Next((uint)batch.Length, batch, ref fetched); Marshal.ThrowExceptionForHR(hr);
            PortablePerformance.Record(PortableStage.Enumeration, enumerationStarted, count: fetched);
            keys = Create<Keys>("de2d022d-2480-43be-97f0-d1fa2cf98f4f");
            foreach (var key in new[] { Name, OriginalName, ContentType, Size, Created }) keys.Add(key);
            var result = new List<PortableMediaItem>(); var unreadable = 0;
            foreach (var id in batch.Take(checked((int)fetched)))
            {
                cancellation.ThrowIfCancellationRequested(); Values? values = null;
                try
                {
                    var metadataStarted = PortablePerformance.Timestamp(); session.Properties.GetValues(id, keys, out values);
                    PortablePerformance.Record(PortableStage.MetadataSingle, metadataStarted, count: 1);
                    var name = Text(values, OriginalName) ?? Text(values, Name) ?? id;
                    var folder = values.GetGuidValue(ContentType, out var type) >= 0 && (type == Folder || type == Functional);
                    if (!folder && !PortableMediaPolicy.IsMedia(name)) continue;
                    long? size = values.GetUnsignedLargeIntegerValue(Size, out var length) >= 0 && length <= long.MaxValue ? (long)length : null;
                    result.Add(new(deviceId, id, parentId, name, folder, size, DeviceDate(values)));
                }
                catch (COMException) { unreadable++; }
                finally { Release(values); }
            }
            return new PortableMediaPage(result, checked(offset + (int)fetched), fetched == batch.Length, unreadable);
        }
        finally { Release(keys); Release(ids); }
    }, cancellation);

    public Task<byte[]?> ReadThumbnailAsync(PortableMediaItem item, CancellationToken cancellation) => RunFor<byte[]?>(item.DeviceId, () =>
    {
        if (item.IsFolder) return null;
        using var lease = Acquire(item.DeviceId); var session = lease.Session;
        var started = PortablePerformance.Timestamp();
        using var destination = new MemoryStream();
        try { session.Read(item.Id, ThumbnailResource, destination, null, cancellation, PortableMediaPolicy.ThumbnailLimit); return destination.ToArray(); }
        catch (COMException) { return null; } // No full-file fallback for thumbnails.
        catch (InvalidDataException) { return null; }
        finally { PortablePerformance.Record(PortableStage.ThumbnailFetch, started, item.PerformanceOperation, bytes: destination.Length); }
    }, cancellation, item.PerformanceOperation);

    public Task<long> CopyToAsync(PortableMediaItem item, Stream destination, IProgress<long>? progress, CancellationToken cancellation) => RunFor(item.DeviceId, () =>
    {
        if (item.IsFolder) throw new IOException("Cannot read a folder as media.");
        using var lease = Acquire(item.DeviceId); var session = lease.Session;
        var started = PortablePerformance.Timestamp();
        long bytes = 0;
        try { return bytes = session.Read(item.Id, DefaultResource, destination, progress, cancellation, long.MaxValue); }
        finally { PortablePerformance.Record(PortableStage.TransferRead, started, item.PerformanceOperation, bytes: bytes); }
    }, cancellation, item.PerformanceOperation);

    private static string? Text(Values values, Key key) => values.GetStringValue(key, out var value) >= 0 ? value : null;
    private static DateTime? DeviceDate(Values values)
    {
        Variant v = default;
        try
        {
            if (values.GetValue(Created, out v) < 0) return null;
            return v.Type == 7 ? DateTime.FromOADate(v.Date) : v.Type == 64 ? DateTime.FromFileTimeUtc(v.Number).ToLocalTime() : null;
        }
        catch (ArgumentException) { return null; }
        finally { PropVariantClear(ref v); }
    }
    private sealed class Session : IDisposable
    {
        private Device? _device;
        private Content? _content;
        private Properties? _properties;
        private readonly CancellationToken _lifetime;
        private readonly long _generation;
        public Content Content => _content!;
        public Properties Properties => _properties!;
        public Session(string id, PortableConnectionRegistry.Epoch epoch)
        {
            _lifetime = epoch.Token; _generation = epoch.Number;
            var started = PortablePerformance.Timestamp();
            var client = Create<Values>("0c15d503-d017-47ce-9016-7b3f978721cc");
            var api = "IPortableDevice.Open";
            try
            {
                ConfigureReadOnlyClient(client); // GENERIC_READ only; shared read/write (also the SDK default).
                _device = Create<Device>("728a21c5-3d9e-48d7-9810-864848f0f404");
                _device.Open(id, client); PortablePerformance.Lifecycle("device.open", _generation); _lifetime.ThrowIfCancellationRequested();
                api = "IPortableDevice.Content"; _device.Content(out _content);
                api = "IPortableDeviceContent.Properties"; _content.Properties(out _properties);
            }
            catch (COMException error) { Dispose(); throw PortableRecovery.Failure(PortableAccessStage.DeviceOpen, error, api: api); }
            catch { Dispose(); throw; }
            finally { Release(client); PortablePerformance.Record(PortableStage.DeviceOpen, started); }
        }
        public long Read(string id, Key key, Stream destination, IProgress<long>? progress, CancellationToken cancellation, long maximum)
        {
            Resources? resources = null; IStream? source = null; var read = Marshal.AllocCoTaskMem(sizeof(int));
            var api = "IPortableDeviceContent.Transfer";
            try
            {
                cancellation.ThrowIfCancellationRequested(); Content.Transfer(out resources);
                uint optimal = 0; api = "IPortableDeviceResources.GetStream"; resources.GetStream(id, key, 0, ref optimal, out source); // STGM_READ
                var buffer = new byte[Math.Clamp((int)Math.Min(optimal, 1024 * 1024), 64 * 1024, 1024 * 1024)];
                long total = 0;
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested(); _lifetime.ThrowIfCancellationRequested(); api = "IStream.Read"; source.Read(buffer, buffer.Length, read);
                    var count = Marshal.ReadInt32(read);
                    if (count < 0 || count > buffer.Length) throw new InvalidDataException("Invalid WPD read count.");
                    if (count == 0) break;
                    total = checked(total + count); if (total > maximum) throw new InvalidDataException("Resource exceeds limit.");
                    destination.Write(buffer, 0, count); progress?.Report(total);
                }
                cancellation.ThrowIfCancellationRequested(); return total;
            }
            catch (COMException error) { throw PortableRecovery.Failure(api == "IStream.Read" ? PortableAccessStage.ResourceRead : PortableAccessStage.ResourceOpen, error, api: api); }
            finally { Marshal.FreeCoTaskMem(read); Release(source); Release(resources); }
        }
        public void Dispose()
        {
            Release(_properties); _properties = null; Release(_content); _content = null;
            if (_device is not null) { try { _device.Close(); PortablePerformance.Lifecycle("device.close", _generation); } catch (COMException error) { PortableRecovery.Failure(PortableAccessStage.RecoveryReset, error, api: "IPortableDevice.Close"); } finally { Release(_device); _device = null; } }
        }
    }
}
