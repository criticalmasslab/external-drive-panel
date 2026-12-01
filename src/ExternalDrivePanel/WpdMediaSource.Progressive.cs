using System.Runtime.InteropServices;
using System.Windows.Threading;
using static ExternalDrivePanel.WpdNative;

namespace ExternalDrivePanel;

public sealed partial class WpdMediaSource : IPortableRecoverySource, IPortableDeviceLifecycle, IPortableIdleReleaseSource
{
    private readonly PortableConnectionRegistry _connections = new();
    private readonly bool _enableBulk;
    public WpdMediaSource(bool enableBulk = false) { _enableBulk = enableBulk; }
    public void ConnectDevice(string device)
    { if (!_connections.Reconnect(device)) throw new InvalidOperationException("Previous portable connection is still draining."); }
    public void BlockDevice(string device) => _connections.Block(device);
    public Task DrainDeviceAsync(string device) => _connections.Drain(device);
    public Task ShutdownAsync() => _connections.ShutdownAsync();
    private async Task<T> RunFor<T>(string device, Func<T> work, CancellationToken cancellation, long operation = 0)
    {
        var epoch = _connections.Current(device); using var held = epoch.Hold();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, epoch.Token);
        PortablePerformance.Lifecycle("worker.queued", epoch.Number);
        try
        {
            var result = await Run(() => { epoch.Check(); PortablePerformance.Lifecycle("worker.start", epoch.Number); return work(); }, linked.Token, operation);
            try { epoch.Check(); }
            catch (OperationCanceledException)
            {
                // A native open may finish after removal. Release its result on its
                // owning worker before reporting cancellation; never leak a late handle.
                if (result is IAsyncDisposable closing) await closing.DisposeAsync();
                throw;
            }
            return result;
        }
        finally { PortablePerformance.Lifecycle(linked.IsCancellationRequested ? "worker.cancelled" : "worker.end", epoch.Number); }
    }
    // Accessed only on Worker; an open folder owns a lease across subsequent batches.
    private readonly Dictionary<string, SharedSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private sealed class SharedSession(Session session, PortableConnectionRegistry.Epoch epoch) { internal Session Session = session; internal PortableConnectionRegistry.Epoch Epoch = epoch; internal int References; }
    private sealed class Lease(WpdMediaSource owner, string id, SharedSession shared, IDisposable held) : IDisposable
    {
        private bool _disposed;
        internal Session Session { get { ObjectDisposedException.ThrowIf(_disposed, this); shared.Epoch.Check(); return shared.Session; } }
        internal PortableConnectionRegistry.Epoch Epoch => shared.Epoch;
        public void Dispose()
        {
            if (_disposed) return; _disposed = true;
            try { if (--shared.References == 0) { if (owner._sessions.GetValueOrDefault(id) == shared) owner._sessions.Remove(id); shared.Session.Dispose(); } }
            finally { held.Dispose(); }
        }
    }
    public async Task InvalidateDeviceAsync(string device, CancellationToken cancellation)
    {
        var ticket = _connections.Block(device);
        await ticket.Epoch.Drained.WaitAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (!_connections.Reconnect(device, ticket)) throw new OperationCanceledException("A newer disconnect superseded recovery.");
    }
    private Lease Acquire(string id)
    {
        var epoch = _connections.Current(id); var held = epoch.Hold();
        try
        {
            if (!_sessions.TryGetValue(id, out var shared)) _sessions.Add(id, shared = new(new Session(id, epoch), epoch));
            if (shared.Epoch != epoch) throw new InvalidOperationException("Old portable session has not closed.");
            shared.References++; return new(this, id, shared, held);
        }
        catch { held.Dispose(); throw; }
    }
    public Task<IPortableFolderReader> OpenFolderAsync(string deviceId, string parentId, long operation, CancellationToken cancellation) =>
        OpenFolderAtAsync(deviceId, parentId, 0, operation, cancellation);
    public Task<IPortableFolderReader> OpenFolderAtAsync(string device, string parent, int offset, long operation, CancellationToken cancellation) =>
        RunFor<IPortableFolderReader>(device, () => new FolderReader(this, device, parent, operation, offset), cancellation, operation);

    private sealed class FolderReader : IPortableFolderReader
    {
        private readonly WpdMediaSource _owner;
        private readonly string _device, _parent;
        private readonly long _operation;
        private Lease? _lease;
        private ObjectIds? _ids;
        private Keys? _keys;
        private BulkProperties? _bulk; // Same RCW as Properties; not separately released.
        private readonly PortableBatchPolicy _batch = new();
        private int _offset;
        internal FolderReader(WpdMediaSource owner, string device, string parent, long operation, int offset)
        {
            _owner = owner; _device = device; _parent = parent; _operation = operation;
            var api = "IPortableDeviceContent.EnumObjects";
            try
            {
                _lease = owner.Acquire(device); var started = PortablePerformance.Timestamp();
                _lease.Session.Content.EnumObjects(0, parent, IntPtr.Zero, out _ids);
                if (offset > 0) { api = "IEnumPortableDeviceObjectIDs.Skip"; _ids.Skip(checked((uint)offset)); } _offset = offset;
                PortablePerformance.Lifecycle("cursor.open", _lease.Epoch.Number);
                PortablePerformance.Record(PortableStage.Enumeration, started, operation);
                _keys = Create<Keys>("de2d022d-2480-43be-97f0-d1fa2cf98f4f");
                foreach (var key in new[] { ObjectId, Name, OriginalName, ContentType, Size, Created }) _keys.Add(key);
                try { _bulk = owner._enableBulk ? _lease.Session.Properties as BulkProperties : null; }
                catch (COMException) { _bulk = null; }
                if (_bulk is null) PortablePerformance.Record(PortableStage.BulkFallback, PortablePerformance.Timestamp(), operation);
            }
            catch (COMException error) { Close(); throw PortableRecovery.Failure(PortableAccessStage.FolderOpen, error, operation, api); }
            catch { Close(); throw; }
        }
        public Task<PortableMediaPage> ReadNextAsync(int maximum, CancellationToken cancellation) => _owner.RunAsync(async () =>
        {
            ObjectDisposedException.ThrowIf(_lease is null, this);
            _ = _lease.Session; // Invalidation must be checked before touching the retained cursor.
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _lease.Epoch.Token);
            cancellation = linked.Token;
            var size = _batch.Next(maximum); var ids = new string[size]; uint fetched = 0;
            var started = PortablePerformance.Timestamp();
            try { Marshal.ThrowExceptionForHR(_ids!.Next((uint)size, ids, ref fetched)); }
            catch (COMException error) { throw PortableRecovery.Failure(PortableAccessStage.FolderRead, error, _operation, "IEnumPortableDeviceObjectIDs.Next"); }
            PortablePerformance.Record(PortableStage.Enumeration, started, _operation, fetched);
            var requested = ids.Take((int)fetched).ToArray();
            started = PortablePerformance.Timestamp();
            var resolved = await PortableMetadataBatch.ResolveAsync(requested,
                _bulk is not null && _offset >= 9 && fetched > 1 ? async () =>
            {
                var values = await ReadBulkAsync(_bulk!, _keys!, requested, cancellation);
                PortablePerformance.Record(PortableStage.MetadataBulk, started, _operation, fetched); return values;
            } : null, id =>
            {
                Values? entry = null; var single = PortablePerformance.Timestamp();
                var api = "IPortableDeviceProperties.GetValues";
                try { _lease!.Session.Properties.GetValues(id, _keys!, out entry); api = "ObjectMetadata.Decode"; return Decode(id, entry); }
                catch (COMException error) when (PortableRecovery.InvalidObjects(error.HResult) || _offset == 0 && _parent == PortableMediaPolicy.RootId && PortableRecovery.Retryable(error.HResult))
                { throw PortableRecovery.Failure(PortableAccessStage.MetadataSingle, error, _operation, api); }
                catch (COMException error)
                { PortablePerformance.Failure(PortableAccessStage.MetadataSingle, error.HResult, _operation, api); throw; }
                finally { Release(entry); PortablePerformance.Record(PortableStage.MetadataSingle, single, _operation, 1); }
            }, () => { _bulk = null; PortablePerformance.Record(PortableStage.BulkFallback, started, _operation, fetched); }, cancellation);
            _batch.Observe(fetched, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            _offset = checked(_offset + (int)fetched);
            return new PortableMediaPage(resolved.Items, _offset, fetched == size, resolved.Unreadable);
        }, cancellation, _operation);

        private PortableMediaItem? Decode(string id, Values values)
        {
            var name = Text(values, OriginalName) ?? Text(values, Name);
            if (name is null || values.GetGuidValue(ContentType, out var type) < 0) throw new COMException("Incomplete WPD object metadata.");
            var folder = type == Folder || type == Functional;
            if (!folder && !PortableMediaPolicy.IsMedia(name)) return null;
            long? size = values.GetUnsignedLargeIntegerValue(Size, out var length) >= 0 && length <= long.MaxValue ? (long)length : null;
            return new(_device, id, _parent, name, folder, size, DeviceDate(values));
        }
        private async Task<Dictionary<string, PortableMediaItem?>> ReadBulkAsync(BulkProperties bulk, Keys keys, string[] ids, CancellationToken cancellation)
        {
            var worker = Dispatcher.CurrentDispatcher;
            var result = new Dictionary<string, PortableMediaItem?>(StringComparer.Ordinal);
            var allowed = ids.ToHashSet(StringComparer.Ordinal);
            var callback = new ReadCallback(worker, collection =>
            {
                collection.GetCount(out var count);
                if (count > ids.Length) throw new COMException("Unexpected WPD bulk result count.");
                for (uint i = 0; i < count; i++)
                {
                    Values? values = null;
                    try
                    {
                        collection.GetAt(i, out values); var id = Text(values, ObjectId);
                        if (id is not null && allowed.Contains(id)) result[id] = Decode(id, values);
                    }
                    catch (COMException) { /* Missing/incomplete objects use the single-object fallback. */ }
                    finally { Release(values); }
                }
            });
            var list = Create<Variants>("08a99e2f-6d6d-4b80-af5a-baf2bcbe4cb9");
            var api = "IPortableDevicePropertiesBulk.QueueGetValuesByObjectList";
            try
            {
                foreach (var id in ids)
                {
                    var value = new Variant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(id) };
                    try { list.Add(value); } finally { PropVariantClear(ref value); }
                }
                bulk.QueueGetValuesByObjectList(list, keys, callback, out var context);
                PortablePerformance.Lifecycle("bulk.start", _lease!.Epoch.Number); api = "IPortableDevicePropertiesBulk.Start";
                try { bulk.Start(context); }
                catch { try { bulk.Cancel(context); } catch (COMException) { } throw; }
                using var registration = cancellation.Register(() => worker.BeginInvoke(() =>
                { try { bulk.Cancel(context); } catch (COMException) { } }, DispatcherPriority.Send));
                // Keep the callback, session and property keys alive until the driver's OnEnd.
                // A driver that ignores Cancel cannot safely be torn down while it is running.
                api = "IPortableDevicePropertiesBulkCallback.OnEnd"; await callback.Completion.Task;
                cancellation.ThrowIfCancellationRequested(); return result;
            }
            catch (COMException error)
            {
                PortablePerformance.Failure(PortableAccessStage.MetadataBulk, error.HResult, _operation, api);
                DiagnosticLog.Record("portable.access.MetadataBulk", error);
                throw;
            }
            finally { PortablePerformance.Lifecycle("bulk.end", _lease?.Epoch.Number ?? 0); GC.KeepAlive(callback); Release(list); }
        }
        private void Close()
        {
            if (_ids is not null) PortablePerformance.Lifecycle("cursor.close", _lease?.Epoch.Number ?? 0);
            Release(_ids); _ids = null; Release(_keys); _keys = null; _bulk = null; _lease?.Dispose(); _lease = null;
        }
        public async ValueTask DisposeAsync() => await _owner.Run(() => { Close(); return true; }, CancellationToken.None);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class ReadCallback(Dispatcher dispatcher, Action<ValuesCollection> progress) : BulkCallback
    {
        internal readonly TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int OnStart(in Guid context) => 0;
        public int OnProgress(in Guid context, ValuesCollection results)
        {
            // Never move an unmarshaled callback argument to another thread after returning.
            try { dispatcher.Invoke(() => progress(results)); return 0; }
            catch (Exception ex) { return ex.HResult; }
        }
        public int OnEnd(in Guid context, int status)
        {
            dispatcher.BeginInvoke(() => { if (status < 0) Completion.TrySetException(Marshal.GetExceptionForHR(status)!); else Completion.TrySetResult(); });
            return 0;
        }
    }
}

/// <summary>First object, eight objects, then a bounded ~75ms metadata budget.</summary>
public sealed class PortableBatchPolicy
{
    private int _batches;
    private double _perItem = 2;
    public int Next(int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximum, 1);
        return Math.Min(maximum, _batches++ switch { 0 => 1, 1 => 8, _ => Math.Clamp((int)(75 / Math.Max(.1, _perItem)), 8, 64) });
    }
    public void Observe(uint count, double milliseconds) { if (count > 0) _perItem = Math.Max(.1, milliseconds / count); }
}
