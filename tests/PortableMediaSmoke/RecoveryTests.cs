using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ExternalDrivePanel;

internal static class RecoveryTests
{
    private static int _checks;
    private static void Check(bool value, string message) { _checks++; if (!value) throw new InvalidOperationException(message); }
    private static async Task Drain() { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(50); }
    private static ListBox List(DrivePanelWindow window) => (ListBox)window.FindName("IconItemsList");
    private static async Task OpenStorage(DrivePanelWindow window)
    {
        var item = ((FileSystemEntry)List(window).Items[0]).PortableItem!;
        await (Task)typeof(DrivePanelWindow).GetMethod("NavigatePortableAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window,
            [item.Id, item.Name, new (string Id, string Name)[] { ("DEVICE", "Synthetic") }, true])!;
    }
    private static async Task<DrivePanelWindow> Show(Source source)
    {
        var window = new DrivePanelWindow(new("recovery", "Synthetic"), source, new GlobalViewSettings());
        window.SetPlacement(new(30, 100, 650, 650)); window.Show(); await Drain(); return window;
    }
    private static async Task Close(DrivePanelWindow window) { await window.PrepareForShutdownAsync(); window.Close(); await Drain(); }
    internal static async Task<int> Run(string root)
    {
        var serialPath = @"\\?\usb#vid_05ac&pid_12a8#00008110-001A23456789001E#{6ac27878-a6fa-4155-ba85-f98f491d4f33}";
        Check(PortableDeviceIdentity.FromUsbPath(serialPath) is { Length: 64 } identity && identity == PortableDeviceIdentity.FromUsbPath(serialPath.ToUpperInvariant()), "stable USB serial hash ignores path casing");
        Check(PortableDeviceIdentity.FromUsbPath(@"\\?\usb#vid_05ac&pid_12a8#6&12345&0&2#{guid}") is null && PortableDeviceIdentity.FromUsbPath("storage-object-123") is null, "port-generated IDs and object IDs are never persisted as phone identity");
        Check(PortableDeviceIdentity.FromInstanceId(@"USB\VID_05AC&PID_12A8\00008110-001A23456789001E") == PortableDeviceIdentity.FromUsbPath(serialPath)
            && PortableDeviceIdentity.FromInstanceId(@"USB\VID_05AC&PID_12A8&MI_00\6&12345&0&0000") is null,
            "physical USB parent serial resolves to the same identity; composite port IDs remain transient");
        var source = new Source(); var window = await Show(source); await window.PortableLoadTask;
        Check(window.IsVisible && source.StorageReads == 0 && List(window).Items.Count == 1, "detect/show enumerates device root only, no eager storage access");
        await OpenStorage(window); await Drain();
        Check(source.Invalidations == 1 && source.Generation == 1 && source.StorageReads == 2 && source.ActiveReaders == 0, "one invalid-storage recovery closes cursor before reset and retries once");
        Check(List(window).Items.Cast<FileSystemEntry>().Single().PortableItem!.ParentId == "storage-1", "storage re-enumeration replaces stale object IDs before retry");
        Check(source.Opened.Count(id => id == "storage-0") == 1 && !((Button)window.FindName("BackButton")).IsEnabled, "recovery never revisits stale storage through history");
        Check(PortablePerformance.FailureSnapshot().Any(f => f.HResult == "0x80042008" && f.Stage == PortableAccessStage.FolderRead), "failure snapshot separates stage and original HRESULT");
        await Close(window);

        var denied = new Source { DenyRootOnce = true }; var trustWindow = await Show(denied);
        Check(trustWindow.IsVisible && !trustWindow.PortableLoadTask.IsCompleted, "panel stays visible during trust transition and bounded retry");
        await trustWindow.PortableLoadTask; Check(denied.Invalidations == 1 && denied.RootReads == 2 && denied.StorageReads == 0 && List(trustWindow).Items.Count == 1, "trust change retries root without preloading storage");
        await Close(trustWindow);

        var unavailable = new Source { AlwaysFail = true }; var failedWindow = await Show(unavailable); await failedWindow.PortableLoadTask;
        await OpenStorage(failedWindow); await Drain();
        Check(unavailable.Invalidations == 1 && unavailable.StorageReads == 2 && ((TextBlock)failedWindow.FindName("SearchStatusText")).Text.Contains("0x80042008"), "persistent failure stops after one retry with stage/code and refresh guidance");
        var changed = typeof(DrivePanelWindow).GetMethod("PortableAvailabilityChanged", BindingFlags.NonPublic | BindingFlags.Instance)!;
        changed.Invoke(failedWindow, null); await failedWindow.PortableLoadTask; var reads = unavailable.StorageReads;
        changed.Invoke(failedWindow, null); await Drain(); Check(unavailable.StorageReads == reads, "repeated availability notifications do not start a retry storm");
        unavailable.AlwaysFail = false; await failedWindow.RefreshPortableAsync();
        Check(List(failedWindow).Items.Cast<FileSystemEntry>().Any(i => i.PortableItem is { IsFolder: false }), "manual refresh recovers after trust/device state becomes ready");
        await Close(failedWindow);

        var ambiguous = new Source { DuplicateStoresAfterReset = true }; var ambiguousWindow = await Show(ambiguous); await ambiguousWindow.PortableLoadTask;
        await OpenStorage(ambiguousWindow); await Drain();
        Check(List(ambiguousWindow).Items.Count == 2 && List(ambiguousWindow).Items.Cast<FileSystemEntry>().All(i => i.IsDirectory), "ambiguous re-enumeration returns to root instead of guessing a store");
        Check(ambiguous.StorageReads == 1, "no old/new ambiguous storage object is automatically opened");
        await Close(ambiguousWindow);

        var hung = new Source { Hang = true }; var hungWindow = await Show(hung);
        var pulses = 0; var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) }; timer.Tick += (_, _) => pulses++; timer.Start();
        await Task.Delay(15400); timer.Stop();
        Check(pulses > 100 && ((TextBlock)hungWindow.FindName("SearchStatusText")).Text.Contains("초과") && !((Button)hungWindow.FindName("SearchStopButton")).IsVisible, "UI deadline ends loading indication while keeping dispatcher responsive");
        var opens = hung.Opened.Count; await hungWindow.RefreshPortableAsync(); Check(hung.Opened.Count == opens, "no new phone request is queued behind stalled native work");
        var filesystem = new DrivePanelWindow(root, "Responsive filesystem", new GlobalViewSettings(), new EjectService()); filesystem.Show();
        var navigated = (bool)typeof(DrivePanelWindow).GetMethod("NavigateTo", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(filesystem, [root, true])!;
        Check(navigated && filesystem.LayoutItemCount > 0, "other filesystem panel navigates while phone call is stalled");
        hung.Hang = false; hung.Blocked.TrySetResult(hung.Root()); await hungWindow.PortableLoadTask.WaitAsync(TimeSpan.FromSeconds(3)); await Drain();
        Check(hung.ActiveReaders == 0 && List(hungWindow).Items.Count == 0, "late result after deadline is discarded and cursor safely released");
        await hungWindow.RefreshPortableAsync(); Check(List(hungWindow).Items.Count == 1, "refresh resumes after native cleanup actually completes");
        await filesystem.PrepareForShutdownAsync(); filesystem.Close(); await Close(hungWindow);
        Check(source.OriginalReads + denied.OriginalReads + unavailable.OriginalReads + ambiguous.OriginalReads + hung.OriginalReads == 0, "connection recovery never reads or mutates photo originals");
        Console.WriteLine($"PASS portable initial-connection recovery: {_checks} checks; trust/storage-ID changes, retry bounds, cursor release, no original reads, UI deadline."); return _checks;
    }
    private sealed class Source : IPortableMediaSource, IProgressivePortableMediaSource, IPortableRecoverySource
    {
        public int Generation, Invalidations, ActiveReaders, RootReads, StorageReads, OriginalReads;
        public bool DenyRootOnce, AlwaysFail, DuplicateStoresAfterReset, Hang;
        public readonly List<string> Opened = [];
        public readonly TaskCompletionSource<PortableMediaPage> Blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<PortableDeviceInfo>> GetDevicesAsync(CancellationToken c = default) => Task.FromResult<IReadOnlyList<PortableDeviceInfo>>([new("recovery", "Synthetic")]);
        public Task<PortableMediaPage> ReadPageAsync(string d, string p, int offset, CancellationToken c) => throw new InvalidOperationException("Use cursor");
        public Task<byte[]?> ReadThumbnailAsync(PortableMediaItem item, CancellationToken c) => Task.FromResult<byte[]?>(null);
        public Task<long> CopyToAsync(PortableMediaItem item, Stream stream, IProgress<long>? p, CancellationToken c) { OriginalReads++; throw new InvalidOperationException("Recovery cannot read originals"); }
        public Task<IPortableFolderReader> OpenFolderAsync(string device, string parent, long operation, CancellationToken c)
        { c.ThrowIfCancellationRequested(); Opened.Add(parent); ActiveReaders++; return Task.FromResult<IPortableFolderReader>(new Reader(this, parent)); }
        public Task InvalidateDeviceAsync(string device, CancellationToken c)
        { Check(ActiveReaders == 0, "all old cursors disposed before invalidation"); Invalidations++; Generation++; return Task.CompletedTask; }
        public PortableMediaPage Root()
        {
            var list = new List<PortableMediaItem> { new("recovery", "storage-" + Generation, "DEVICE", "Internal Storage", true, null, null) };
            if (DuplicateStoresAfterReset && Generation > 0) list.Add(new("recovery", "duplicate-" + Generation, "DEVICE", "Internal Storage", true, null, null));
            return new(list, list.Count, false);
        }
        private sealed class Reader(Source owner, string parent) : IPortableFolderReader
        {
            private bool _disposed;
            public Task<PortableMediaPage> ReadNextAsync(int maximum, CancellationToken c)
            {
                c.ThrowIfCancellationRequested();
                if (parent == "DEVICE")
                {
                    owner.RootReads++;
                    if (owner.Hang) return owner.Blocked.Task;
                    if (owner.DenyRootOnce && owner.Generation == 0) throw new UnauthorizedAccessException("Synthetic pre-trust denial");
                    return Task.FromResult(owner.Root());
                }
                owner.StorageReads++;
                if (owner.AlwaysFail || parent == "storage-0") throw new COMException("Synthetic Invalid StorageID", unchecked((int)0x80042008));
                if (parent != "storage-" + owner.Generation) throw new InvalidOperationException("A stale object ID was reused after reset");
                return Task.FromResult(new PortableMediaPage([new("recovery", "photo-" + owner.Generation, parent, "recovered.jpg", false, 8, null)], 1, false));
            }
            public ValueTask DisposeAsync() { if (!_disposed) { _disposed = true; owner.ActiveReaders--; } return ValueTask.CompletedTask; }
        }
    }
}
