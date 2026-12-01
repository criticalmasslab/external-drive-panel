using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;

namespace ExternalDrivePanel;

/// <summary>One immutable selection and one lifetime shared by OLE and an optional in-process copy.</summary>
public sealed class PortableDragSession
{
    private static readonly ConcurrentDictionary<string, PortableDragSession> Active = new();
    private readonly object _sync = new();
    private readonly CancellationTokenSource _cancel = new();
    private readonly List<PortableVirtualStream> _streams = [];
    private readonly HashSet<int> _provided = [], _failed = [];
    private readonly IDisposable _operation;
    private readonly Action<PortableDragSession> _changed;
    private readonly Func<IReadOnlyList<PortableMediaItem>, string, CancellationToken, Task<PortableTransferSummary?>> _copy;
    private bool _async, _ended, _finishing;
    private int _internal, _handles;
    private Task<IAsyncDisposable?>? _streamLease;
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public IReadOnlyList<PortableMediaItem> Items { get; }
    public IReadOnlyList<string> Names { get; }
    public IPortableMediaSource Source { get; }
    public int UiThread { get; } = Environment.CurrentManagedThreadId;
    public CancellationToken Token => _cancel.Token;
    private int _committed;
    public bool DropCommitted => Volatile.Read(ref _committed) != 0;
    public bool AsyncActive { get { lock (_sync) return _async; } }
    public bool IsFinished => Completion.IsCompleted;
    public Task Completion => _complete.Task;
    private readonly TaskCompletionSource _complete = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Provided { get { lock (_sync) return _provided.Count; } }
    public int Failed { get { lock (_sync) return _failed.Count; } }
    public bool Cancelled => _cancel.IsCancellationRequested;
    public PortableTransferSummary? InternalResult { get; private set; }
    public PortableDragSession(IPortableMediaSource source, IReadOnlyList<PortableMediaItem> selected,
        Func<IReadOnlyList<PortableMediaItem>, string, CancellationToken, Task<PortableTransferSummary?>> copy,
        Action<PortableDragSession>? changed = null)
    {
        if (selected.Count is 0 or > 5000 || selected.Any(i => i.IsFolder || !PortableMediaPolicy.IsMedia(i.Name)))
            throw new ArgumentException("Select media files only (maximum 5000).");
        if (selected.Any(i => i.DeviceId != selected[0].DeviceId)) throw new ArgumentException("A drag must belong to one device.");
        Source = source; Items = Array.AsReadOnly(selected.ToArray()); _copy = copy; _changed = changed ?? (_ => { });
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var names = new List<string>();
        var suffixes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Items)
        {
            var name = PortableMediaTransfer.SafeName(item.Name); var candidate = name; var suffix = suffixes.GetValueOrDefault(name, 1);
            while (!used.Add(candidate)) candidate = Path.GetFileNameWithoutExtension(name) + $" ({suffix++})" + Path.GetExtension(name);
            suffixes[name] = suffix;
            names.Add(candidate);
        }
        Names = names.AsReadOnly(); _operation = FileOperationRegistry.Begin([]); Active[Id] = this;
    }
    public static PortableDragSession? FromData(System.Windows.IDataObject data)
    {
        if (!data.GetDataPresent(PortableDragNative.InternalFormat, false)) return null;
        var value = data.GetData(PortableDragNative.InternalFormat, false);
        var id = value as string;
        if (value is MemoryStream memory && memory.Length <= 128) id = Encoding.Unicode.GetString(memory.ToArray()).TrimEnd('\0');
        return id is not null && Active.TryGetValue(id, out var session) && !session.Cancelled && !session.IsFinished ? session : null;
    }
    public void CommitDrop() { Volatile.Write(ref _committed, 1); }
    public void StartAsync()
    {
        lock (_sync) { Token.ThrowIfCancellationRequested(); if (_finishing) throw new COMException("Transfer ended", PortableDragNative.Abort); _async = true; }
    }
    public void EndAsync(int result, uint effects)
    {
        if (result < 0 || effects != 1) Cancel();
        lock (_sync) _async = false;
        TryFinish();
    }
    public void DragEnded(bool dropped)
    {
        lock (_sync) _ended = true;
        if (!dropped) Cancel();
        TryFinish();
    }
    public void Cancel()
    {
        _cancel.Cancel(); lock (_sync) _async = false;
        TryFinish();
    }
    internal void ProvidedItem(int index) { lock (_sync) _provided.Add(index); _changed(this); }
    internal void FailedItem(int index) { lock (_sync) _failed.Add(index); _changed(this); }
    internal void TakeHandle()
    { lock (_sync) { Token.ThrowIfCancellationRequested(); if (_handles >= 16) throw new IOException("Too many concurrent virtual streams (limit 16)."); _handles++; } }
    internal void ReleaseHandle() { lock (_sync) _handles--; }
    internal void HoldStreamingConnection(IPortableStreamSource source)
    {
        // Stabilization mode: a stream owns its native connection only until EOF/close.
        // Do not retain it solely because an external target delayed EndOperation.
        if (Source is IPortableIdleReleaseSource) return;
        Task<IAsyncDisposable?> lease;
        lock (_sync) lease = _streamLease ??= source.HoldReadSessionAsync(Items[0].DeviceId, Token);
        lease.GetAwaiter().GetResult();
    }
    internal PortableVirtualStream NewStream(int index)
    {
        lock (_sync)
        {
            Token.ThrowIfCancellationRequested();
            if (_finishing || index < 0 || index >= Items.Count) throw new COMException("Invalid file index", PortableDragNative.IndexError);
            if (_streams.Count >= 10000) throw new IOException("Too many virtual stream requests.");
            var stream = new PortableVirtualStream(this, index); _streams.Add(stream); return stream;
        }
    }
    public async Task<PortableTransferSummary?> CopyToPanelAsync(string destination, CancellationToken cancellation)
    {
        lock (_sync) { Token.ThrowIfCancellationRequested(); if (_finishing) return null; _internal++; }
        CommitDrop();
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(Token, cancellation);
            return InternalResult = await _copy(Items, destination, linked.Token);
        }
        finally { lock (_sync) _internal--; TryFinish(); }
    }
    private void TryFinish()
    {
        PortableVirtualStream[] streams;
        lock (_sync)
        {
            if (!_ended || _async || _internal != 0 || _finishing) return;
            _finishing = true; streams = _streams.ToArray();
        }
        _ = FinishAsync(streams);
    }
    private async Task FinishAsync(PortableVirtualStream[] streams)
    {
        try
        {
            foreach (var stream in streams)
            {
                try { await stream.CloseAsync(); }
                catch (Exception error) when (error is System.Runtime.InteropServices.COMException or IOException or OperationCanceledException) { _cancel.Cancel(); }
            }
            if (_streamLease is not null)
            {
                try { if (await _streamLease is { } lease) await lease.DisposeAsync(); }
                catch (Exception error) when (error is OperationCanceledException or System.Runtime.InteropServices.COMException or IOException) { }
            }
        }
        finally
        {
            lock (_sync) { _streams.Clear(); _streamLease = null; }
            Active.TryRemove(Id, out _); _operation.Dispose(); _complete.TrySetResult(); _changed(this);
        }
        // The CTS remains usable for a target that releases its stale stream after EndOperation.
    }
}
