using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ExternalDrivePanel;

internal static class ConnectionTests
{
    private static int _checks;
    private static void Check(bool value, string message) { _checks++; if (!value) throw new InvalidOperationException(message); }
    private static async Task Drain() { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(40); }
    private static async Task Reject(Func<Task> action, string message)
    { try { await action(); throw new InvalidOperationException(message); } catch (OperationCanceledException) { _checks++; } }
    internal static async Task<int> Run()
    {
        var registry = new PortableConnectionRegistry();
        for (var cycle = 0; cycle < 30; cycle++)
        {
            var epoch = registry.Current("phone");
            // These holds use the production generation counter, not a fake duplicate implementation.
            var resources = Enumerable.Range(0, 5).Select(_ => epoch.Hold()).ToArray();
            var ticket = registry.Block("phone");
            await Reject(() => { epoch.Check(); return Task.CompletedTask; }, "old generation accepted a read");
            Check(!registry.Reconnect("phone") && !epoch.Drained.IsCompleted, "open/cursor/Bulk/thumbnail/drag holds prevent early reconnect");
            foreach (var resource in resources[..^1]) { resource.Dispose(); resource.Dispose(); }
            Check(!epoch.Drained.IsCompleted, "late native/stream completion keeps generation blocked");
            registry.Block("phone"); resources[^1].Dispose(); await epoch.Drained;
            Check(!registry.Reconnect("phone", ticket), "a duplicate/new removal supersedes automatic recovery");
            Check(registry.Reconnect("phone") && registry.Current("phone").Number != epoch.Number, "reconnect starts a fresh generation after every hold is returned");
        }
        var native = new WpdMediaSource(); native.BlockDevice("never-open");
        var item = new PortableMediaItem("never-open", "object", "DEVICE", "photo.jpg", false, 4, null);
        var opens = PortablePerformance.LifecycleSnapshot().Count(s => s.Event == "device.open");
        await Reject(async () => { await native.OpenFolderAsync("never-open", "DEVICE", 0, default); }, "blocked folder reached COM");
        await Reject(async () => { await native.ReadThumbnailAsync(item, default); }, "blocked thumbnail reached COM");
        await Reject(async () => { await native.HoldReadSessionAsync("never-open", default); }, "blocked drag lease reached COM");
        await Reject(async () => { await native.OpenReadAsync(item, default); }, "blocked stream reached COM");
        await Reject(async () => { await native.CopyToAsync(item, Stream.Null, null, default); }, "blocked copy reached COM");
        Check(opens == PortablePerformance.LifecycleSnapshot().Count(s => s.Event == "device.open"), "blocked native entry points never open a device");
        var runFor = typeof(WpdMediaSource).GetMethod("RunFor", BindingFlags.Instance | BindingFlags.NonPublic)!.MakeGenericMethod(typeof(int));
        foreach (var phase in new[] { "device-open", "enumeration", "bulk-native-call", "thumbnail", "drag-stream" })
        {
            native.ConnectDevice("pipeline");
            var started = new TaskCompletionSource<ApartmentState>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim(); var queuedRan = false;
            Task<int> Inject(Func<int> body) => (Task<int>)runFor.Invoke(native, ["pipeline", body, CancellationToken.None, 0L])!;
            var late = Inject(() => { started.SetResult(Thread.CurrentThread.GetApartmentState()); release.Wait(); return 42; });
            Check(await started.Task.WaitAsync(TimeSpan.FromSeconds(3)) == ApartmentState.STA, phase + " injected delayed call runs on production STA");
            var queued = Inject(() => { queuedRan = true; return 1; });
            native.BlockDevice("pipeline");
            await Reject(async () => { await queued; }, phase + " queued request was not cancelled");
            Check(!queuedRan && !native.DrainDeviceAsync("pipeline").IsCompleted, phase + " removal blocks new work without pretending native completion");
            try { native.ConnectDevice("pipeline"); throw new Exception("reopened too early"); } catch (InvalidOperationException) { _checks++; }
            release.Set();
            await Reject(async () => { await late; }, phase + " late success leaked across generations");
            await native.DrainDeviceAsync("pipeline").WaitAsync(TimeSpan.FromSeconds(3));
            native.ConnectDevice("pipeline");
            Check(await Inject(() => 7) == 7, phase + " fresh request works after safe drain");
        }
        var resourceMethod = runFor.GetGenericMethodDefinition().MakeGenericMethod(typeof(LateResource));
        var resourceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var release = new ManualResetEventSlim())
        {
            var resource = new LateResource();
            var pending = (Task<LateResource>)resourceMethod.Invoke(native, ["pipeline", (Func<LateResource>)(() => { resourceStarted.SetResult(); release.Wait(); return resource; }), CancellationToken.None, 0L])!;
            await resourceStarted.Task; native.BlockDevice("pipeline"); release.Set();
            await Reject(async () => { await pending; }, "late opened resource escaped invalidation");
            Check(resource.Disposed, "late opened resource is disposed before cancellation is reported");
            await native.DrainDeviceAsync("pipeline");
        }
        var values = (WpdNative.Values)Activator.CreateInstance(Type.GetTypeFromCLSID(new("0c15d503-d017-47ce-9016-7b3f978721cc"), true)!)!;
        try
        {
            typeof(WpdNative).GetMethod("ConfigureReadOnlyClient", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [values]);
            var desired = new WpdNative.Key("204D9F0C-2292-4080-9F42-40664E70F859", 9);
            var share = new WpdNative.Key("204D9F0C-2292-4080-9F42-40664E70F859", 10);
            Check(values.GetUnsignedIntegerValue(desired, out var access) == 0 && access == 0x80000000 && values.GetUnsignedIntegerValue(share, out var mode) == 0 && mode == 3,
                "actual COM client properties request GENERIC_READ and shared READ|WRITE without opening hardware");
        }
        finally { Marshal.ReleaseComObject(values); }

        var owner = new Window { Width = 200, Height = 120, ShowInTaskbar = false }; owner.Show();
        var discovery = new Discovery(); using (var monitor = new PortableDeviceMonitor(owner, discovery))
        {
            var changed = 0; monitor.Changed += (_, _) => changed++;
            var notify = typeof(PortableDeviceMonitor).GetMethod("OnDeviceChange", BindingFlags.Instance | BindingFlags.NonPublic)!;
            notify.Invoke(monitor, ["old"]); notify.Invoke(monitor, ["old"]); notify.Invoke(monitor, [null]);
            discovery.First.SetResult([new("old", "old")]); await Drain();
            Check(monitor.Devices.Count == 0 && changed == 0, "discovery result begun before removal cannot resurrect the old panel");
            var deadline = DateTime.UtcNow.AddSeconds(4);
            while (changed == 0 && DateTime.UtcNow < deadline) await Task.Delay(40);
            Check(changed == 1 && discovery.Reads == 2 && monitor.Devices.Single().Id == "new", "duplicate notifications coalesce to one fresh discovery");
        }
        owner.Close();

        var source = new IdleSource(); var panel = new DrivePanelWindow(new("phone", "Synthetic") { DeferStorageAccess = true }, source, new GlobalViewSettings());
        panel.SetPlacement(new(20, 80, 640, 600)); panel.Show(); await Drain();
        var list = (ListBox)panel.FindName("IconItemsList");
        Check(source.Opens == 0 && list.Items.Count == 0 && ((TextBlock)panel.FindName("SearchStatusText")).Text.Contains("아직 확인"), "detection displays an unverified state without touching storage");
        await panel.RefreshPortableAsync();
        await (Task)typeof(DrivePanelWindow).GetMethod("NavigatePortableAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(panel, ["storage", "Internal Storage", new (string Id, string Name)[] { ("DEVICE", "Synthetic") }, true])!;
        Check(list.Items.Count == 128 && source.Active == 0, "first 128-item page releases cursor and connection before user idle");
        Check(((Button)panel.FindName("BackButton")).IsEnabled, "manual first access preserves the device-root navigation history");
        await panel.LoadMorePortableAsync(); Check(list.Items.Count == 256 && source.Offsets.Contains(128) && source.Active == 0, "next page resumes at offset 128 in a fresh cursor");
        await panel.LoadMorePortableAsync(); Check(list.Items.Count == 260 && source.Active == 0, "final page is complete without duplicates or retained leases");
        source.EmptyRoot = true; await (Task)typeof(DrivePanelWindow).GetMethod("NavigatePortableAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(panel, ["DEVICE", "Synthetic", Array.Empty<(string, string)>(), true])!;
        Check(((TextBlock)panel.FindName("SearchStatusText")).Text.Contains("읽기 실패") && source.Invalidations == 1, "unprepared empty device root is a bounded failure, never an empty-folder success");
        source.EmptyRoot = false; await panel.RefreshPortableAsync(); Check(list.Items.Count == 1, "explicit refresh recovers after readiness changes");
        await panel.PrepareForShutdownAsync(); panel.Close(); await Drain();
        Check(source.Active == 0, "panel shutdown releases all synthetic cursors");
        Check(PortablePerformance.LifecycleSnapshot().Count <= 256, "lifecycle diagnostics remain bounded and contain no names or IDs");
        var shutdownEpoch = registry.Current("closed-panel"); var pendingLease = shutdownEpoch.Hold();
        var shutdown = registry.ShutdownAsync();
        Check(!shutdown.IsCompleted && !registry.Reconnect("phone"), "source shutdown also waits for resources from an already closed panel");
        pendingLease.Dispose(); await shutdown;
        await Reject(() => { registry.Current("new-after-shutdown"); return Task.CompletedTask; }, "shutdown source accepted a new request");
        Console.WriteLine($"PASS portable connection generations: {_checks} checks; 30 reconnect cycles, native blocked entry points, stale/duplicate discovery, detection-only UI, idle cursor release. No real device transfer.");
        return _checks;
    }
    private sealed class Discovery : IPortableMediaSource
    {
        public int Reads;
        public TaskCompletionSource<IReadOnlyList<PortableDeviceInfo>> First = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<PortableDeviceInfo>> GetDevicesAsync(CancellationToken c = default) => ++Reads == 1 ? First.Task : Task.FromResult<IReadOnlyList<PortableDeviceInfo>>([new("new", "new")]);
        public Task<PortableMediaPage> ReadPageAsync(string d, string p, int o, CancellationToken c) => throw new NotSupportedException();
        public Task<byte[]?> ReadThumbnailAsync(PortableMediaItem i, CancellationToken c) => throw new NotSupportedException();
        public Task<long> CopyToAsync(PortableMediaItem i, Stream s, IProgress<long>? p, CancellationToken c) => throw new NotSupportedException();
    }
    private sealed class LateResource : IAsyncDisposable
    { public bool Disposed; public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; } }
    private sealed class IdleSource : IPortableMediaSource, IPortableIdleReleaseSource, IPortableRecoverySource
    {
        public int Opens, Active, Invalidations; public bool EmptyRoot; public List<int> Offsets = [];
        public Task<IReadOnlyList<PortableDeviceInfo>> GetDevicesAsync(CancellationToken c = default) => Task.FromResult<IReadOnlyList<PortableDeviceInfo>>([]);
        public Task<PortableMediaPage> ReadPageAsync(string d, string p, int o, CancellationToken c) => throw new NotSupportedException();
        public Task<byte[]?> ReadThumbnailAsync(PortableMediaItem i, CancellationToken c) => Task.FromResult<byte[]?>(null);
        public Task<long> CopyToAsync(PortableMediaItem i, Stream s, IProgress<long>? p, CancellationToken c) => throw new NotSupportedException();
        public Task InvalidateDeviceAsync(string d, CancellationToken c) { Check(Active == 0, "readiness failure releases its cursor before recovery"); Invalidations++; return Task.CompletedTask; }
        public Task<IPortableFolderReader> OpenFolderAtAsync(string d, string p, int offset, long operation, CancellationToken c)
        { Opens++; Active++; Offsets.Add(offset); return Task.FromResult<IPortableFolderReader>(new Reader(this, p, offset)); }
        private sealed class Reader(IdleSource source, string parent, int offset) : IPortableFolderReader
        {
            private bool _closed;
            public Task<PortableMediaPage> ReadNextAsync(int maximum, CancellationToken c)
            {
                c.ThrowIfCancellationRequested();
                if (parent == "DEVICE") return Task.FromResult(new PortableMediaPage(source.EmptyRoot ? [] : [new("phone", "storage", parent, "Internal Storage", true, null, null)], source.EmptyRoot ? 0 : 1, false));
                var count = Math.Min(maximum, 260 - offset); var start = offset; offset += count;
                return Task.FromResult(new PortableMediaPage(Enumerable.Range(start, count).Select(i => new PortableMediaItem("phone", i.ToString(), parent, $"{i}.jpg", false, 4, null)).ToArray(), offset, offset < 260));
            }
            public ValueTask DisposeAsync() { if (!_closed) { _closed = true; source.Active--; } return ValueTask.CompletedTask; }
        }
    }
}
