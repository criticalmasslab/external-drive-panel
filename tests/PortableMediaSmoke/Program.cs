using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExternalDrivePanel;

internal static class Program
{
    private static int _checks;
    private static long _fixtureBytes;
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--integration")) return IntegrationTests.Run();
        if (args.Contains("--drag-interactive")) return DragTests.Interactive();
        if (args.Contains("--drag-shell-interactive")) return DragTests.Interactive(true);
        if (args.Contains("--performance-after")) return PerformanceTests.Run("after", args.SkipWhile(arg => arg != "--performance-output").Skip(1).FirstOrDefault());
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; var exit = 0;
        app.Startup += async (_, _) =>
        {
            var root = Path.Combine(Path.GetTempPath(), "EDP-PortableSmoke-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (args.Contains("--inspect-folders")) { await InspectFoldersAsync(); return; }
                if (args.Contains("--device-usability-check")) { await UsabilityTests.DeviceAsync(); return; }
                if (args.Contains("--device-interactions-check")) { await UsabilityTests.DeviceAsync(true); return; }
                if (args.Contains("--inspect-only"))
                {
                    var devices = await new WpdMediaSource().GetDevicesAsync();
                    Console.WriteLine($"Read-only WPD scan: {devices.Count} Apple USB device(s). No content enumeration, transfer, deletion or sync.");
                    var installed = await ApplePhotoHandoff.DetectAsync();
                    Console.WriteLine($"Official app detection: iCloud={installed.ICloudLaunch is not null}; AppleDevices={installed.DevicesLaunch is not null}; queryError={installed.DetectionError ?? "none"}");
                    return;
                }
                Directory.CreateDirectory(root);
                if (args.Contains("--interactions-interactive")) { await InteractionTests.InteractiveAsync(root); return; }
                if (args.Contains("--interactions-only")) { await InteractionTests.Run(root); return; }
                if (args.Contains("--usability-only")) { await UsabilityTests.Run(); return; }
                await Transfers(root); await Ui(root, args.Contains("--capture")); await NavigationAndCancellation();
                _checks += await ProgressiveTests.Run();
                _checks += await RecoveryTests.Run(root);
                _checks += await ConnectionTests.Run();
                _checks += await UsabilityTests.Run();
                _checks += await InteractionTests.Run(root);
                _checks += await DragTests.Run(root);
                Console.WriteLine($"PASS PortableMediaSmoke: {_checks} checks. Synthetic source fixture payload: {_fixtureBytes} bytes. No user media accessed. No write/delete device API.");
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); exit = 1; }
            finally
            {
                if (!Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)) throw new IOException("Test cleanup outside temp root.");
                if (Directory.Exists(root)) Directory.Delete(root, true);
                Console.WriteLine("Temporary test directory removed. Standalone PoC: none.");
                app.Shutdown(exit);
            }
        };
        app.Run(); return exit;
    }
    private static void Check(bool condition, string message) { _checks++; if (!condition) throw new InvalidOperationException(message); }
    private static async Task InspectFoldersAsync()
    {
        var source = new WpdMediaSource(); using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            var devices = await source.GetDevicesAsync(cancellation.Token); Console.WriteLine($"Read-only folder inspection: Apple USB count={devices.Count}; no file streams or thumbnails.");
            if (devices.Count != 1) return;
            async Task<PortableMediaItem[]> Read(string parent)
            {
                await using var reader = await source.OpenFolderAsync(devices[0].Id, parent, 0, cancellation.Token);
                var folders = new List<PortableMediaItem>(); var offset = 0;
                do { var page = await reader.ReadNextAsync(16, cancellation.Token); offset = page.NextOffset; folders.AddRange(page.Items.Where(item => item.IsFolder)); if (!page.HasMore) break; } while (offset < 32);
                return folders.ToArray();
            }
            var root = await Read("DEVICE"); Console.WriteLine("Device-root folders: " + string.Join(" | ", root.Take(8).Select(item => item.Name)));
            if (root.Length != 1) return;
            var storage = await Read(root[0].Id); Console.WriteLine("Storage folder samples: " + string.Join(" | ", storage.Take(8).Select(item => item.Name)));
            var dcim = storage.SingleOrDefault(item => item.Name.Equals("DCIM", StringComparison.OrdinalIgnoreCase));
            if (dcim is not null) Console.WriteLine("DCIM folder samples: " + string.Join(" | ", (await Read(dcim.Id)).Take(8).Select(item => item.Name)));
        }
        catch (Exception error) { Console.WriteLine($"Read-only inspection failed: {(error as PortableAccessException)?.Stage} / {(error as PortableAccessException)?.Api} / 0x{error.HResult:X8}; device originals unchanged."); }
        finally { await source.ShutdownAsync(); }
    }
    private static PortableMediaItem Item(string id, string name, long? size = 32, bool folder = false) => new("fake", id, "DEVICE", name, folder, size, null, true);
    private static async Task Transfers(string root)
    {
        var fake = new Fake(); var transfer = new PortableMediaTransfer(fake);
        var source = Item("1", "IMG_0001.HEIC");
        var result = await transfer.CopyAsync([source], root, PortableConflictChoice.KeepBoth, null, default);
        Check(result.Copied == 1 && result.Failed == 0, "single transfer");
        Check(result.Results[0].Sha256 == Convert.ToHexString(SHA256.HashData(fake.Payload)), "stream hash");
        Check(File.ReadAllBytes(Path.Combine(root, source.Name)).SequenceEqual(fake.Payload), "byte preservation");
        result = await transfer.CopyAsync([source], root, PortableConflictChoice.KeepBoth, null, default);
        Check(result.Copied == 1 && File.Exists(Path.Combine(root, "IMG_0001 (1).HEIC")), "collision rename");
        result = await transfer.CopyAsync([source], root, PortableConflictChoice.Skip, null, default);
        Check(result.Skipped == 1 && result.Copied == 0, "skip preserves existing");
        result = await transfer.CopyAsync([source], root, PortableConflictChoice.Cancel, null, default);
        Check(result.Cancelled && result.Copied == 0, "collision cancel");
        fake.Failure = "wrong-size";
        result = await transfer.CopyAsync([Item("bad", "bad.jpg", 99)], root, PortableConflictChoice.KeepBoth, null, default);
        Check(result.Failed == 1 && !File.Exists(Path.Combine(root, "bad.jpg")), "size mismatch never publishes");
        Check(!Directory.EnumerateFiles(root, "*.partial").Any(), "mismatch cleanup");
        fake.Failure = "disconnect";
        result = await transfer.CopyAsync([Item("bad", "disconnect.mov")], root, PortableConflictChoice.KeepBoth, null, default);
        Check(result.Failed == 1 && !File.Exists(Path.Combine(root, "disconnect.mov")), "disconnect never publishes");
        Check(!Directory.EnumerateFiles(root, "*.partial").Any(), "disconnect cleanup");
        fake.Failure = "";
        using (var cancel = new CancellationTokenSource())
        {
            fake.DuringCopy = () => cancel.Cancel();
            result = await transfer.CopyAsync([Item("cancel", "cancel.mp4")], root, PortableConflictChoice.KeepBoth, null, cancel.Token);
            Check(result.Cancelled && !File.Exists(Path.Combine(root, "cancel.mp4")), "cancel never publishes");
            Check(!Directory.EnumerateFiles(root, "*.partial").Any(), "cancel cleanup");
        }
        fake.DuringCopy = () => File.WriteAllText(Path.Combine(root, "race.png"), "other writer");
        result = await transfer.CopyAsync([Item("race", "race.png")], root, PortableConflictChoice.KeepBoth, null, default);
        Check(result.Copied == 1 && File.ReadAllText(Path.Combine(root, "race.png")) == "other writer" && File.Exists(Path.Combine(root, "race (1).png")), "late collision preserves other writer");
        fake.DuringCopy = null;
        foreach (var name in new[] { "../evil.jpg", @"..\evil.jpg", "CON.jpg", "a.jpg:secret", "NUL", "..", "a/b.png", "<a>.mp4" })
        {
            var safe = PortableMediaTransfer.SafeName(name);
            Check(safe == Path.GetFileName(safe) && !safe.Contains(':') && safe != "..", "untrusted name " + name);
        }
        result = await transfer.CopyAsync([Item("escape", @"..\escape.jpg")], root, PortableConflictChoice.KeepBoth, null, default);
        Check(result.Copied == 1 && Path.GetDirectoryName(result.Results[0].Destination) == root, "filename containment");
        fake.PageCalls = 0;
        result = await transfer.CopyAsync([Item("folder", "DCIM", folder: true)], root, PortableConflictChoice.KeepBoth, null, default);
        Check(result.Copied == 260 && fake.PageCalls == 3, "recursive 128-page backup");
        Check(Directory.GetFiles(Path.Combine(root, "DCIM")).Length == 260, "all pages streamed");
        Check(!FileOperationRegistry.IsBusy(), "writer registry released");
        using (FileOperationRegistry.Pause(root))
        {
            bool rejected = false;
            try { await transfer.CopyAsync([source], root, PortableConflictChoice.KeepBoth, null, default); }
            catch (IOException) { rejected = true; }
            Check(rejected, "eject/shutdown pause rejects new transfer");
        }
        Check(!PortableMediaPolicy.CanDelete(source) && PortableMediaPolicy.DeleteReason.Contains("iCloud"), "CAN_DELETE alone never enables deletion");
        Check(PortableMediaTransfer.DescribeFormat("converted.heic", new byte[] { 0xff, 0xd8, 0xff, 0 }).Contains("JPEG"), "header exposes possible HEIC to JPEG conversion");
        Check(PortableMediaTransfer.DescribeFormat("a.heic", new byte[] { 0, 0, 0, 20, 102, 116, 121, 112, 104, 101, 105, 99 }).Contains("heic"), "HEIC brand reported without claiming device-original match");
        Check(PortableMediaPolicy.IsMedia("photo.heic") && PortableMediaPolicy.IsMedia("photo.MOV"), "Live Photo components independently supported");
        var local = Path.Combine(root, "input.png"); await File.WriteAllBytesAsync(local, fake.Payload); _fixtureBytes += fake.Payload.Length;
        result = await ApplePhotoHandoff.PrepareAsync([local], Path.Combine(root, "prepared"), null, default);
        Check(result.Copied == 1 && File.ReadAllBytes(local).SequenceEqual(fake.Payload), "official handoff prepares copy without source mutation");
        using (FileOperationRegistry.Pause(local))
        {
            var rejected = false;
            try { await ApplePhotoHandoff.PrepareAsync([local], Path.Combine(root, "prepared-again"), null, default); }
            catch (IOException) { rejected = true; }
            Check(rejected, "handoff source participates in safe-eject registry");
        }
    }
    private static async Task Ui(string root, bool capture)
    {
        var fake = new Fake(); var settings = new GlobalViewSettings();
        settings.Restore(new GlobalViewConfig { ShowPreviews = false, ViewMode = GlobalViewMode.Details });
        var window = new DrivePanelWindow(new PortableDeviceInfo("fake", "Test iPhone (synthetic)"), fake, settings);
        window.SetPlacement(new(30, 100, 600, 700)); window.Show(); await Drain(); await window.PortableLoadTask; await Drain();
        var details = (DataGrid)window.FindName("DetailsGrid"); var icons = (ListBox)window.FindName("IconItemsList");
        Check(window.IsPortable && window.RootPath == "" && window.WindowStyle == WindowStyle.None
            && typeof(DrivePanelWindow).Assembly.GetType("ExternalDrivePanel.PortableMediaWindow") is null, "same panel class; old standalone window removed; no fake filesystem root");
        Check(details.Items.Count == 128 && fake.PageCalls == 1, "only initial page realized");
        Check(fake.ThumbnailCalls == 0 && fake.CopyCalls == 0, "list never downloads originals or disabled thumbnails");
        foreach (var name in new[] { "DeleteButton", "CutButton", "PasteButton", "RenameButton", "AddFavoritesButton", "EjectButton" })
            Check(!((Button)window.FindName(name)).IsEnabled, "unsupported toolbar operation disabled: " + name);
        Check(!((FileSystemEntry)details.Items[0]).ModifiedDate.HasValue, "unknown date remains missing");
        Check(ItemMenuTarget.FromItem(details.Items[0]) is null, "portable item cannot enter filesystem command target");
        details.SelectedItems.Add(details.Items[0]); details.SelectedItems.Add(details.Items[1]);
        Check(details.SelectedItems.Count == 2 && ((Button)window.FindName("CopyButton")).IsEnabled, "multiple selection and common copy toolbar");
        ((Button)window.FindName("ViewModeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Drain();
        Check(icons.IsVisible && !details.IsVisible && icons.SelectedItems.Count == 2, "shared view switch retains selection");
        settings.TogglePreviews(); window.ApplyGlobalViewSettings(); await Drain(); await Drain();
        Check(fake.ThumbnailCalls > 0 && fake.ThumbnailCalls <= 256 && fake.CopyCalls == 0, "shared thumbnail control reads no originals");
        settings.TogglePreviews(); window.ApplyGlobalViewSettings();
        await window.SearchDriveAsync("IMG_0259"); await Drain();
        Check(icons.Items.Count == 1 && ((FileSystemEntry)icons.Items[0]).PortableItem!.Id == "259", "search finds beyond first 128 objects");
        Check(fake.CopyCalls == 0 && fake.PageCalls == 4, "all-page metadata search without original download");
        await window.SearchDriveAsync("*.jpg"); await Drain(); Check(icons.Items.Count == 260, "shared wildcard search covers every page");
        await window.RefreshPortableAsync(); await window.LoadMorePortableAsync(); await window.LoadMorePortableAsync(); await Drain();
        Check(icons.Items.Count == 260, "lazy append reaches every page");
        icons.SelectedItems.Add(icons.Items[0]); icons.SelectedItems.Add(icons.Items[1]);
        var copied = await window.CopyPortableToAsync(Path.Combine(root, "from-common-panel"), PortableConflictChoice.KeepBoth);
        await Drain();
        Check(copied is { Copied: 2, Failed: 0 }, "common panel copy uses verified WPD transfer");
        if (capture)
        {
            var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(window); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
            var path = Path.Combine(Path.GetTempPath(), "EDP-iPhone-integrated-review.png"); using var output = File.Create(path); png.Save(output); Console.WriteLine("Synthetic UI capture: " + path);
        }
        fake.Failure = "page-error"; await window.RefreshPortableAsync(); await Drain();
        Check(details.Items.Count == 0 && icons.Items.Count == 0, "failed refresh clears stale objects");
        fake.Failure = ""; await window.RefreshPortableAsync(); await Drain(); icons.SelectedItems.Add(icons.Items[0]);
        fake.DuringCopy = () => window.SetPortableConnected(false);
        copied = await window.CopyPortableToAsync(Path.Combine(root, "disconnect-copy"), PortableConflictChoice.KeepBoth);
        Check(copied is { Cancelled: true, Copied: 0 } && !Directory.EnumerateFiles(Path.Combine(root, "disconnect-copy")).Any(), "disconnect cancels and removes partial transfer");
        Check(details.Items.Count == 0 && icons.Items.Count == 0 && !((Button)window.FindName("CopyButton")).IsEnabled, "disconnect clears selection and copy");
        await window.PrepareForShutdownAsync(); window.Close(); await Drain();
        var delayed = new Delayed(); var stale = new DrivePanelWindow(new PortableDeviceInfo("fake", "Delayed test"), delayed, settings);
        stale.Show(); await Drain(); stale.SetPortableConnected(false);
        delayed.Complete(); await Drain(); await stale.PortableLoadTask; await Drain();
        Check(((DataGrid)stale.FindName("DetailsGrid")).Items.Count == 0, "late page cannot repopulate disconnected device");
        stale.Close(); await Drain();
        Check(!FileOperationRegistry.IsBusy(), "panel transfer registry released");
    }
    private static async Task Drain() { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(30); }
    private static async Task NavigationAndCancellation()
    {
        var settings = new GlobalViewSettings();
        var window = new DrivePanelWindow(new PortableDeviceInfo("fake", "Navigation"), new Hierarchy(), settings);
        window.SetPlacement(new(30, 100, 600, 600)); window.Show(); await Drain(); await window.PortableLoadTask;
        var list = (ListBox)window.FindName("IconItemsList");
        async Task OpenFirst()
        {
            var entry = (FileSystemEntry)list.Items[0];
            typeof(DrivePanelWindow).GetMethod("OpenEntry", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(window, [entry]);
            await Drain(); await window.PortableLoadTask;
        }
        Check(((FileSystemEntry)list.Items[0]).Name == "Storage", "root is actual exposed storage");
        await OpenFirst(); Check(((FileSystemEntry)list.Items[0]).Name == "DCIM", "folder navigation uses object ID");
        await OpenFirst(); Check(((FileSystemEntry)list.Items[0]).Name == "Photo.jpg", "nested DCIM contents");
        ((Button)window.FindName("BackButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Drain(); await window.PortableLoadTask;
        Check(((FileSystemEntry)list.Items[0]).Name == "DCIM", "back navigation");
        ((Button)window.FindName("ForwardButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Drain(); await window.PortableLoadTask;
        Check(((FileSystemEntry)list.Items[0]).Name == "Photo.jpg", "forward navigation");
        ((Button)window.FindName("UpButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Drain(); await window.PortableLoadTask;
        Check(((FileSystemEntry)list.Items[0]).Name == "DCIM", "up navigation");
        ((Button)window.FindName("HomeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Drain(); await window.PortableLoadTask;
        Check(((FileSystemEntry)list.Items[0]).Name == "Storage", "device home");
        await window.SearchDriveAsync("Photo"); Check(list.Items.Count == 0, "search never claims to include inaccessible descendants");
        window.Close(); await Drain();
        var blocked = new DrivePanelWindow(new PortableDeviceInfo("fake", "Cancellation"), new Blocking(), settings);
        blocked.SetPlacement(new(30, 100, 600, 600)); blocked.Show(); await Drain(); await blocked.PortableLoadTask;
        var search = blocked.SearchDriveAsync("*.jpg"); await Drain();
        ((Button)blocked.FindName("SearchStopButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await search.WaitAsync(TimeSpan.FromSeconds(3));
        Check(((ListBox)blocked.FindName("IconItemsList")).Items.Count == 128, "cancelled all-page search retains only verified partial metadata");
        Check(!((Button)blocked.FindName("SearchStopButton")).IsVisible, "search cancel completes and releases state");
        blocked.Close(); await Drain();
    }
    private class Fake : IPortableMediaSource
    {
        public byte[] Payload { get; } = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        public string Failure = ""; public Action? DuringCopy; public int PageCalls, CopyCalls, ThumbnailCalls;
        public Task<IReadOnlyList<PortableDeviceInfo>> GetDevicesAsync(CancellationToken c = default) => Task.FromResult<IReadOnlyList<PortableDeviceInfo>>([new("fake", "Test")]);
        public virtual Task<PortableMediaPage> ReadPageAsync(string d, string p, int o, CancellationToken c)
        {
            if (Failure == "page-error") throw new UnauthorizedAccessException("Synthetic locked device.");
            c.ThrowIfCancellationRequested(); PageCalls++;
            var items = Enumerable.Range(o, Math.Min(128, 260 - o)).Select(i => Item(i.ToString(), $"IMG_{i:D4}.jpg")).ToArray();
            return Task.FromResult(new PortableMediaPage(items, o + items.Length, o + items.Length < 260));
        }
        public Task<byte[]?> ReadThumbnailAsync(PortableMediaItem i, CancellationToken c) { ThumbnailCalls++; return Task.FromResult<byte[]?>(null); }
        public Task<long> CopyToAsync(PortableMediaItem i, Stream target, IProgress<long>? p, CancellationToken c)
        {
            c.ThrowIfCancellationRequested(); CopyCalls++; target.Write(Payload); _fixtureBytes += Payload.Length;
            if (Failure == "disconnect") throw new System.Runtime.InteropServices.COMException("fake disconnected", unchecked((int)0x8007048F));
            DuringCopy?.Invoke(); c.ThrowIfCancellationRequested(); return Task.FromResult((long)Payload.Length);
        }
    }
    private sealed class Delayed : Fake
    {
        private readonly TaskCompletionSource<PortableMediaPage> _page = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task<PortableMediaPage> ReadPageAsync(string d, string p, int o, CancellationToken c) => _page.Task;
        public void Complete() => _page.TrySetResult(new([Item("stale", "stale.jpg")], 1, false));
    }
    private sealed class Hierarchy : Fake
    {
        public override Task<PortableMediaPage> ReadPageAsync(string d, string p, int o, CancellationToken c)
        {
            var item = p switch
            {
                "DEVICE" => new PortableMediaItem(d, "storage", p, "Storage", true, null, null),
                "storage" => new PortableMediaItem(d, "dcim", p, "DCIM", true, null, null),
                _ => new PortableMediaItem(d, "photo", p, "Photo.jpg", false, 32, null)
            };
            return Task.FromResult(new PortableMediaPage([item], 1, false));
        }
    }
    private sealed class Blocking : Fake
    {
        public override async Task<PortableMediaPage> ReadPageAsync(string d, string p, int o, CancellationToken c)
        {
            if (o > 0) await Task.Delay(Timeout.Infinite, c);
            return new(await base.ReadPageAsync(d, p, o, c) is { } page ? page.Items : [], 128, true);
        }
    }
}
