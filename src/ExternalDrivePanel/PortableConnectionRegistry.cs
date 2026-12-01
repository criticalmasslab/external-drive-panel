namespace ExternalDrivePanel;

public interface IPortableDeviceLifecycle
{
    void ConnectDevice(string device);
    void BlockDevice(string device);
    Task DrainDeviceAsync(string device);
    Task ShutdownAsync() => Task.CompletedTask;
}

/// <summary>Thread-safe generations; blocking never waits for the COM worker.</summary>
public sealed class PortableConnectionRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Epoch> _devices = new(StringComparer.OrdinalIgnoreCase);
    private static long _next;
    private bool _stopped;
    public sealed class Epoch
    {
        private readonly object _sync = new();
        private readonly CancellationTokenSource _cancel = new();
        private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _blocked;
        private int _references;
        internal long Revision;
        public long Number { get; } = Interlocked.Increment(ref _next);
        public CancellationToken Token => _cancel.Token;
        public Task Drained => _drained.Task;
        public void Check() { lock (_sync) { if (_blocked) throw new OperationCanceledException(Token); } }
        public IDisposable Hold()
        {
            lock (_sync) { Check(); _references++; PortablePerformance.Lifecycle("lease.take", Number, _references); return new Reference(this); }
        }
        internal void Block()
        {
            lock (_sync) { _blocked = true; Revision++; if (_references == 0) _drained.TrySetResult(); }
            PortablePerformance.Lifecycle("connection.block", Number);
            _cancel.Cancel(); // Cancellation callbacks only queue work; never release native objects here.
        }
        private sealed class Reference(Epoch epoch) : IDisposable
        {
            private int _disposed;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                lock (epoch._sync)
                {
                    epoch._references--; PortablePerformance.Lifecycle("lease.return", epoch.Number, epoch._references);
                    if (epoch._blocked && epoch._references == 0) epoch._drained.TrySetResult();
                }
            }
        }
    }
    public Epoch Current(string device)
    {
        lock (_sync)
        {
            if (_stopped) throw new OperationCanceledException("Portable source is shutting down.");
            if (!_devices.TryGetValue(device, out var epoch)) _devices.Add(device, epoch = new());
            epoch.Check(); return epoch;
        }
    }
    public (Epoch Epoch, long Revision) Block(string device)
    {
        lock (_sync)
        {
            if (!_devices.TryGetValue(device, out var epoch)) _devices.Add(device, epoch = new());
            epoch.Block(); return (epoch, epoch.Revision);
        }
    }
    public Task Drain(string device) { lock (_sync) return _devices.TryGetValue(device, out var epoch) ? epoch.Drained : Task.CompletedTask; }
    public Task ShutdownAsync()
    {
        lock (_sync)
        {
            _stopped = true;
            foreach (var epoch in _devices.Values) epoch.Block();
            return Task.WhenAll(_devices.Values.Select(epoch => epoch.Drained));
        }
    }
    public bool Reconnect(string device, (Epoch Epoch, long Revision)? expected = null)
    {
        lock (_sync)
        {
            if (_stopped) return false;
            if (_devices.TryGetValue(device, out var old))
            {
                if (expected is { } ticket && (old != ticket.Epoch || old.Revision != ticket.Revision)) return false;
                if (!old.Token.IsCancellationRequested) return true;
                if (!old.Drained.IsCompleted) return false;
            }
            _devices[device] = new(); PortablePerformance.Lifecycle("connection.ready", _devices[device].Number);
            foreach (var key in _devices.Where(p => p.Key != device && p.Value.Token.IsCancellationRequested && p.Value.Drained.IsCompleted).Select(p => p.Key).Take(Math.Max(0, _devices.Count - 128)).ToArray()) _devices.Remove(key);
            return true;
        }
    }
}
