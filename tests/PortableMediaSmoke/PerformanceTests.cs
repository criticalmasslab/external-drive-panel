using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExternalDrivePanel;

internal static class PerformanceTests
{
    [STAThread]
    internal static int Run(string label, string? output = null)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; var exit = 0;
        app.Startup += async (_, _) =>
        {
            try
            {
                var runs = new List<object>();
                for (var i = 0; i < 4; i++)
                {
                    var result = await Measure(); if (i > 0) runs.Add(result);
                }
                var path = output ?? Path.Combine(Path.GetTempPath(), "edp-portable-performance-" + label + ".json");
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { Label = label, Source = "synthetic; not iPhone measurements", Items = 2048, PerItemDelayMs = 2, OpenDelayMs = 15, ThumbnailDelayMs = 4, WarmupRuns = 1, Runs = runs }, new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine("Performance samples: " + path);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); exit = 1; }
            finally { app.Shutdown(exit); }
        };
        app.Run(); return exit;
    }
    private static async Task<object> Measure()
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var heapStart = GC.GetTotalMemory(true); var process = Process.GetCurrentProcess(); process.Refresh(); var startWorking = process.WorkingSet64; var peak = startWorking;
        var source = new TimedSource(MakeThumbnail()); var settings = new GlobalViewSettings();
        settings.Restore(new GlobalViewConfig { ShowPreviews = true, ViewMode = GlobalViewMode.Icon, IconSize = 48 });
        var window = new DrivePanelWindow(new PortableDeviceInfo("perf", "Synthetic performance"), source, settings);
        ((Button)window.FindName("ViewModeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // Explicit icon fixture; production defaults to Details.
        window.SetPlacement(new(40, 80, 760, 600));
        var clock = Stopwatch.StartNew(); double first = -1; var seen = new Dictionary<string, double>(); double maxTickGap = 0; var lastTick = clock.Elapsed.TotalMilliseconds;
        var pulse = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(10) };
        pulse.Tick += (_, _) => { var now = clock.Elapsed.TotalMilliseconds; maxTickGap = Math.Max(maxTickGap, now - lastTick); lastTick = now; process.Refresh(); peak = Math.Max(peak, process.WorkingSet64); };
        EventHandler render = (_, _) =>
        {
            var list = (ListBox)window.FindName("IconItemsList");
            if (first < 0 && list.Items.Count > 0 && list.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement { ActualHeight: > 0 }) first = clock.Elapsed.TotalMilliseconds;
            foreach (var thumb in VisibleThumbnails(window))
                if (thumb.DataContext is FileSystemEntry { PortableItem: { } item } && Descendants<Image>(thumb).Any(image => image.Source is not null)) seen.TryAdd(item.Id, clock.Elapsed.TotalMilliseconds);
        };
        pulse.Start(); CompositionTarget.Rendering += render; window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await window.PortableLoadTask;
        await Wait(() => VisibleThumbnails(window).Count > 0 && VisibleThumbnails(window).All(t => t.DataContext is FileSystemEntry { PortableItem: { } i } && seen.ContainsKey(i.Id)));
        var visible = VisibleThumbnails(window); var firstScreen = visible.Max(t => seen[((FileSystemEntry)t.DataContext).PortableItem!.Id]);
        var requestsAtFirstScreen = source.Thumbnails;
        // Keep the first page idle briefly: counts expose unnecessary off-screen requests.
        await Task.Delay(550);
        var idleRequests = source.Thumbnails; var heapPage = GC.GetTotalMemory(true) - heapStart;
        seen.Clear(); first = first < 0 ? clock.Elapsed.TotalMilliseconds : first; var firstFile = first; first = -1; clock.Restart();
        var nav = typeof(DrivePanelWindow).GetMethod("NavigatePortableAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        await (Task)nav.Invoke(window, ["folder-B", "Folder B", new (string Id, string Name)[] { ("DEVICE", "Root") }, true])!;
        await Wait(() => first >= 0); var transition = first;
        CompositionTarget.Rendering -= render; pulse.Stop();
        await window.PrepareForShutdownAsync(); window.Close(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        return new { FirstFileMs = firstFile, FirstScreenThumbnailsMs = firstScreen, FolderTransitionMs = transition, VisibleThumbnails = visible.Count,
            ThumbnailRequestsAtFirstScreen = requestsAtFirstScreen, ThumbnailRequestsAfterIdle = idleRequests, MetadataRequests = source.Metadata,
            PageOpens = source.Opens, ManagedDeltaBytes = heapPage, PeakWorkingSetDeltaBytes = peak - startWorking, MaxUiPulseGapMs = maxTickGap, OriginalBytesDownloaded = source.OriginalBytes };
    }
    private static List<PortableThumbnail> VisibleThumbnails(Window window) => Descendants<PortableThumbnail>(window).Where(InViewport).ToList();
    private static bool InViewport(FrameworkElement element)
    {
        if (!element.IsVisible || element.ActualHeight <= 0 || element.ActualWidth <= 0) return false;
        for (DependencyObject? node = VisualTreeHelper.GetParent(element); node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is ScrollContentPresenter viewport)
            {
                try { var rect = element.TransformToAncestor(viewport).TransformBounds(new Rect(element.RenderSize)); return rect.IntersectsWith(new Rect(viewport.RenderSize)); }
                catch (InvalidOperationException) { return false; }
            }
        return false;
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject node) where T : DependencyObject
    { for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) { var c = VisualTreeHelper.GetChild(node, i); if (c is T t) yield return t; foreach (var d in Descendants<T>(c)) yield return d; } }
    private static async Task Wait(Func<bool> ready)
    { var clock = Stopwatch.StartNew(); while (!ready()) { if (clock.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("Synthetic viewport was not ready"); await Task.Delay(10); } }
    private static byte[] MakeThumbnail()
    {
        var pixels = new byte[16 * 16 * 4]; for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var bitmap = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 16 * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
    private sealed class TimedSource(byte[] thumbnail) : IPortableMediaSource, IProgressivePortableMediaSource
    {
        public int Metadata, Thumbnails, Opens; public long OriginalBytes;
        public Task<IReadOnlyList<PortableDeviceInfo>> GetDevicesAsync(CancellationToken c = default) => Task.FromResult<IReadOnlyList<PortableDeviceInfo>>([new("perf", "Synthetic")]);
        public async Task<PortableMediaPage> ReadPageAsync(string d, string p, int offset, CancellationToken c)
        {
            Opens++; await Task.Delay(15, c); var count = Math.Min(128, 2048 - offset); await Task.Delay(count * 2, c); Metadata += count;
            return new(Enumerable.Range(offset, count).Select(i => new PortableMediaItem(d, p + "-" + i, p, $"IMG_{i:D6}.jpg", false, 4096, null)).ToArray(), offset + count, offset + count < 2048);
        }
        public async Task<IPortableFolderReader> OpenFolderAsync(string d, string p, long operation, CancellationToken c)
        { Opens++; await Task.Delay(15, c); return new Reader(this, d, p); }
        private sealed class Reader(TimedSource owner, string d, string p) : IPortableFolderReader
        {
            private readonly PortableBatchPolicy _policy = new(); private int _offset;
            public async Task<PortableMediaPage> ReadNextAsync(int maximum, CancellationToken c)
            {
                var count = Math.Min(_policy.Next(maximum), 2048 - _offset);
                var clock = Stopwatch.StartNew(); await Task.Delay(count * 2, c); owner.Metadata += count;
                _policy.Observe((uint)count, clock.Elapsed.TotalMilliseconds);
                var items = Enumerable.Range(_offset, count).Select(i => new PortableMediaItem(d, p + "-" + i, p, $"IMG_{i:D6}.jpg", false, 4096, null)).ToArray();
                _offset += count; return new(items, _offset, _offset < 2048);
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
        public async Task<byte[]?> ReadThumbnailAsync(PortableMediaItem i, CancellationToken c) { Thumbnails++; await Task.Delay(4, c); return thumbnail; }
        public Task<long> CopyToAsync(PortableMediaItem i, Stream s, IProgress<long>? p, CancellationToken c) { OriginalBytes++; throw new InvalidOperationException("Listing cannot download originals"); }
    }
}
