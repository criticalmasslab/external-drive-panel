using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExternalDrivePanel;

internal static class ProgressiveTests
{
    internal static async Task<int> Run()
    {
        var checks = 0;
        void Check(bool value, string message) { checks++; if (!value) throw new InvalidOperationException(message); }
        var settings = new GlobalViewSettings();
        settings.Restore(new GlobalViewConfig { ShowPreviews = true, ViewMode = GlobalViewMode.Icon, IconSize = 48 });
        var source = new Source();
        var window = new DrivePanelWindow(new("progress", "Progressive synthetic"), source, settings);
        window.SetPlacement(new(40, 80, 760, 600)); window.Show();
        await Wait(() => source.Waiting);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var icons = (ListBox)window.FindName("IconItemsList");
        Check(icons.Items.Count == 1 && !window.PortableLoadTask.IsCompleted, "first object appears before remaining metadata");
        var grid = (DataGrid)window.FindName("DetailsGrid");
        typeof(DrivePanelWindow).GetMethod("DetailsGrid_OnSorting", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window,
            [grid, new DataGridSortingEventArgs(grid.Columns.Single(column => column.SortMemberPath == nameof(FileSystemEntry.Name)))]); // Explicit ascending fixture; phone now defaults newest.
        settings.SetViewMode(GlobalViewMode.Details); window.ApplyGlobalViewSettings(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(((DataGrid)window.FindName("DetailsGrid")).IsVisible, "view switch responds during suspended device read");
        await Task.Delay(240);
        Check(source.Thumbnails > 0 && !window.PortableLoadTask.IsCompleted, "visible thumbnail still loads while later metadata is suspended");
        ((Button)window.FindName("SearchStopButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await window.PortableLoadTask.WaitAsync(TimeSpan.FromSeconds(3));
        Check(source.Disposals == 1 && icons.Items.Count == 1, "cancel releases cursor and preserves partial list");
        source.Block = false; settings.SetViewMode(GlobalViewMode.Icon); window.ClearViewModeOverride(); window.ApplyGlobalViewSettings();
        await window.RefreshPortableAsync(); await Task.Delay(450);
        Check(icons.Items.Count == 128 && source.LegacyCalls == 0, "progressive cursor fills original 128-object interaction budget");
        var initialRequests = source.Thumbnails; await Task.Delay(200);
        Check(initialRequests > 0 && initialRequests <= 20 && source.Thumbnails == initialRequests, "off-screen thumbnails stay suppressed while idle");
        var scroll = Descendants<ScrollViewer>(icons).First(); scroll.ScrollToVerticalOffset(250); await Task.Delay(350);
        Check(source.Thumbnails > initialRequests && source.Thumbnails <= initialRequests + 20, "scroll fetches new visible rows only");
        var afterScroll = source.Thumbnails; scroll.ScrollToTop(); await Task.Delay(300);
        Check(source.Thumbnails == afterScroll, "back-scroll reuses bounded decoded cache");
        await window.LoadMorePortableAsync();
        Check(source.Opens == 2 && icons.Items.Count == 256, "additional page reuses sequential cursor without reopening");
        await window.PrepareForShutdownAsync(); window.Close();
        Check(source.Disposals == 2, "shutdown releases idle folder cursor");

        // Exercise the production bulk/single reconciliation with supported, partial and failed bulk results.
        var calls = new List<string>();
        var type = typeof(WpdMediaSource).Assembly.GetType("ExternalDrivePanel.PortableMetadataBatch")!;
        var resolve = type.GetMethod("ResolveAsync", BindingFlags.Static | BindingFlags.Public)!;
        async Task<(IReadOnlyList<PortableMediaItem>, int)> Resolve(Func<Task<Dictionary<string, PortableMediaItem?>>>? bulk)
        {
            var task = (Task<(IReadOnlyList<PortableMediaItem>, int)>)resolve.Invoke(null, [new[] { "a", "b" }, bulk,
                (Func<string, PortableMediaItem?>)(id => { calls.Add(id); return new("d", id, "p", id + ".jpg", false, null, null); }),
                (Action)(() => { }), CancellationToken.None])!;
            return await task;
        }
        var full = await Resolve(() => Task.FromResult(new Dictionary<string, PortableMediaItem?> { ["a"] = new("d", "a", "p", "a.jpg", false, null, null), ["b"] = null }));
        Check(calls.Count == 0 && full.Item1.Count == 1, "supported bulk does not repeat individual lookups or retry filtered non-media");
        calls.Clear(); var partial = await Resolve(() => Task.FromResult(new Dictionary<string, PortableMediaItem?> { ["b"] = new("d", "b", "p", "b.jpg", false, null, null) }));
        Check(calls.SequenceEqual(["a"]) && partial.Item1.Select(i => i.Id).SequenceEqual(["a", "b"]), "partial bulk retries missing metadata and restores enumeration order");
        calls.Clear(); var fallback = await Resolve(() => throw new COMException("synthetic unsupported bulk"));
        Check(calls.SequenceEqual(["a", "b"]) && fallback.Item1.Count == 2, "failed bulk falls back to read-only single requests");
        calls.Clear(); await Resolve(null); Check(calls.Count == 2, "unsupported bulk uses existing path directly");
        var cacheType = typeof(WpdMediaSource).Assembly.GetType("ExternalDrivePanel.PortableThumbnailCache")!;
        var cache = Activator.CreateInstance(cacheType, true)!;
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4); bitmap.Freeze();
        for (var i = 0; i < 300; i++) cacheType.GetMethod("Add", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(cache, [i.ToString(), bitmap]);
        var images = (System.Collections.IDictionary)cacheType.GetField("_images", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(cache)!;
        Check(images.Count == 256 && !images.Contains("0") && images.Contains("299"), "decoded cache remains at 256 entries and evicts old data");
        for (var i = 0; i < 600; i++) PortablePerformance.Record(PortableStage.UiApply, PortablePerformance.Timestamp());
        Check(PortablePerformance.Snapshot().Count == 512, "diagnostic samples remain bounded");
        var callback = new WpdMediaSource.ReadCallback(Dispatcher.CurrentDispatcher, _ => { });
        var callbackPointer = Marshal.GetComInterfaceForObject(callback, typeof(WpdNative.BulkCallback));
        try { Check(callbackPointer != IntPtr.Zero, "bulk callback exposes the native COM interface"); }
        finally { Marshal.Release(callbackPointer); }
        Console.WriteLine($"PASS progressive performance checks: {checks}; synthetic thumbnails only, no originals.");
        return checks;
    }
    private static async Task Wait(Func<bool> ready) { for (var i = 0; i < 300 && !ready(); i++) await Task.Delay(10); if (!ready()) throw new TimeoutException(); }
    private static IEnumerable<T> Descendants<T>(DependencyObject node) where T : DependencyObject
    { for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) { var child = VisualTreeHelper.GetChild(node, i); if (child is T t) yield return t; foreach (var d in Descendants<T>(child)) yield return d; } }
    private sealed class Source : IPortableMediaSource, IProgressivePortableMediaSource
    {
        internal bool Block = true, Waiting; internal int Opens, Disposals, LegacyCalls, Thumbnails;
        private readonly byte[] _thumbnail;
        internal Source()
        {
            var bmp = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 0, 0, 0, 255 }, 4);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bmp)); using var memory = new MemoryStream(); encoder.Save(memory); _thumbnail = memory.ToArray();
        }
        public Task<IReadOnlyList<PortableDeviceInfo>> GetDevicesAsync(CancellationToken c = default) => throw new NotSupportedException();
        public Task<PortableMediaPage> ReadPageAsync(string d, string p, int offset, CancellationToken c) { LegacyCalls++; throw new InvalidOperationException("Cursor must not restart enumeration"); }
        public Task<IPortableFolderReader> OpenFolderAsync(string d, string p, long op, CancellationToken c) { Opens++; return Task.FromResult<IPortableFolderReader>(new Reader(this, d, p)); }
        public Task<byte[]?> ReadThumbnailAsync(PortableMediaItem i, CancellationToken c) { c.ThrowIfCancellationRequested(); Thumbnails++; return Task.FromResult<byte[]?>(_thumbnail); }
        public Task<long> CopyToAsync(PortableMediaItem i, Stream s, IProgress<long>? p, CancellationToken c) => throw new InvalidOperationException("No original downloads");
        private sealed class Reader(Source owner, string d, string p) : IPortableFolderReader
        {
            private readonly PortableBatchPolicy _policy = new(); private int _offset; private bool _disposed;
            public async Task<PortableMediaPage> ReadNextAsync(int maximum, CancellationToken c)
            {
                if (owner.Block && _offset > 0) { owner.Waiting = true; await Task.Delay(Timeout.Infinite, c); }
                var count = Math.Min(_policy.Next(maximum), 400 - _offset); await Task.Delay(2, c);
                var items = Enumerable.Range(_offset, count).Select(i => new PortableMediaItem(d, i.ToString(), p, $"IMG_{i:D4}.jpg", false, null, null)).ToArray();
                _offset += count; return new(items, _offset, _offset < 400);
            }
            public ValueTask DisposeAsync() { if (!_disposed) { _disposed = true; owner.Disposals++; } return ValueTask.CompletedTask; }
        }
    }
}
