using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExternalDrivePanel;

internal static class UsabilityTests
{
    private static int _checks;
    private static void Check(bool value, string message) { _checks++; if (!value) throw new InvalidOperationException(message); }
    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;
    private static async Task Drain() { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(40); }
    private static void SendKey(Window owner, Key key) => owner.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(owner), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    private static Task Pump(DrivePanelWindow panel) => Field<Task>(panel, "_portablePreviewPump");
    private static QuickPreviewWindow? Preview(DrivePanelWindow panel) => Field<QuickPreviewWindow?>(panel, "_portablePreview");
    private static DataGrid Grid(DrivePanelWindow panel) => (DataGrid)panel.FindName("DetailsGrid");
    private static FileSystemEntry Entry(DrivePanelWindow panel, string id) => Grid(panel).Items.Cast<FileSystemEntry>().Single(entry => entry.PortableItem!.Id == id);
    private static Task Open(DrivePanelWindow panel, string id) => (Task)panel.GetType().GetMethod("OpenPortableAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, [Entry(panel, id).PortableItem])!;
    private static void Sort(DrivePanelWindow panel, string property) => panel.GetType().GetMethod("DetailsGrid_OnSorting", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, [Grid(panel), new DataGridSortingEventArgs(Grid(panel).Columns.Single(column => column.SortMemberPath == property))]);
    internal static async Task DeviceAsync(bool selectionOnly = false)
    {
        var source = new WpdMediaSource(); DrivePanelWindow? panel = null;
        try
        {
            var devices = await source.GetDevicesAsync(); if (devices.Count != 1) { Console.WriteLine("DEVICE SKIP: expected one Apple USB device."); return; }
            source.ConnectDevice(devices[0].Id); panel = new(devices[0], source, new GlobalViewSettings()); panel.SetPlacement(new(40, 90, 760, 650)); panel.Show();
            await Drain(); await panel.RefreshPortableAsync();
            var storage = Grid(panel).Items.Cast<FileSystemEntry>().Where(entry => entry.IsDirectory).ToArray();
            if (storage.Length != 1) { Console.WriteLine("DEVICE SKIP: storage root not unique/ready."); return; }
            await Open(panel, storage[0].PortableItem!.Id);
            var folder = Grid(panel).Items.Cast<FileSystemEntry>().FirstOrDefault(entry => entry.IsDirectory && PortableMediaOrdering.FolderDate(entry.Name) is not null);
            if (folder is null) { Console.WriteLine("DEVICE SKIP: no dated folder in current metadata page."); return; }
            await Open(panel, folder.PortableItem!.Id);
            if (selectionOnly) { await InteractionTests.DeviceSelection(panel); return; }
            var photos = Grid(panel).Items.Cast<FileSystemEntry>().Where(entry => !entry.IsDirectory && QuickPreviewPolicy.Kind(entry.Name) == QuickPreviewKind.Image).ToList();
            const long limit = 8 * 1024 * 1024;
            var pair = Enumerable.Range(0, Math.Max(0, photos.Count - 1)).Where(i => photos[i].Size is > 0 && photos[i].Size <= limit && photos[i + 1].Size is > 0 && photos[i + 1].Size <= limit)
                .OrderBy(i => photos[i].Size + photos[i + 1].Size).Select(i => (int?)i).FirstOrDefault();
            var photo = pair is { } pairIndex ? photos[pairIndex] : photos.FirstOrDefault(entry => entry.Size is > 0 && entry.Size <= limit);
            if (photo is null) { Console.WriteLine("DEVICE SKIP: no supported photo <=8MiB in current page; no originals read."); return; }
            panel.Activate(); Grid(panel).SelectedItem = photo; Grid(panel).Focus(); Keyboard.Focus(Grid(panel)); SendKey(panel, Key.Space); await Pump(panel); await Drain();
            var preview = Preview(panel);
            var decoded = preview is not null && ((Image)preview.FindName("PreviewImage")).Source is BitmapSource;
            var verified = preview?.CurrentPath is { } path && File.Exists(path) && new FileInfo(path).Length == photo.Size;
            var arrows = false; var index = photos.IndexOf(photo);
            if (preview is not null && pair is not null)
            {
                SendKey(preview, Key.Right); await Pump(panel);
                var next = Field<string?>(panel, "_portablePreviewTarget") == photos[index + 1].PortableItem!.Id && ((Image)preview.FindName("PreviewImage")).Source is BitmapSource;
                SendKey(preview, Key.Left); await Pump(panel);
                arrows = next && Field<string?>(panel, "_portablePreviewTarget") == photo.PortableItem!.Id && ((Image)preview.FindName("PreviewImage")).Source is BitmapSource;
            }
            Console.WriteLine($"DEVICE READ-ONLY: Details={Grid(panel).IsVisible}; descending={Field<ListSortDirection>(panel, "_sortDirection") == ListSortDirection.Descending}; device-date-present={photo.ModifiedDate.HasValue}; format={Path.GetExtension(photo.Name)}; selected-bytes={photo.Size}; verified-preview-file={verified}; decoded-common-preview={decoded}; Left-Right={(pair is null ? "SKIP(no bounded adjacent pair)" : arrows.ToString())}. No names, paths or photo data logged; no device writes/deletes.");
            if (preview is not null) SendKey(preview, Key.Escape);
        }
        finally
        {
            if (panel is not null) { await panel.PrepareForShutdownAsync(); panel.Close(); Console.WriteLine("DEVICE CLEANUP: preview root empty=" + (Field<string>(panel, "_portablePreviewRoot").Length == 0)); }
            await source.ShutdownAsync(); Console.WriteLine("DEVICE sessions drained; physical reconnect/Explorer GUI not automated.");
        }
    }
    internal static async Task<int> Run()
    {
        Check(PortableMediaOrdering.FolderDate("202611__") == new DateTime(2026, 11, 1) && PortableMediaOrdering.FolderDate("20260228_a") == new DateTime(2026, 2, 28), "strict synthetic month/day names parse without arbitrary substring inference");
        Check(PortableMediaOrdering.FolderDate("100APPLE") is null && PortableMediaOrdering.FolderDate("20260230__") is null && PortableMediaOrdering.FolderDate("202613__") is null, "ambiguous and invalid calendar names remain unknown");
        var equalA = FileSystemEntry.FromPortable(new("preview", "a", "storage", "same.png", false, 10, new DateTime(2026, 1, 1)));
        var equalB = FileSystemEntry.FromPortable(new("preview", "b", "storage", "same.png", false, 10, new DateTime(2026, 1, 1)));
        Check(PortableMediaOrdering.Compare(equalA, equalB, nameof(FileSystemEntry.ModifiedDate), ListSortDirection.Descending) > 0, "equal date/name items use deterministic object identity fallback");
        var source = new Source(); var settings = new GlobalViewSettings(); settings.Restore(new GlobalViewConfig { ViewMode = GlobalViewMode.Icon });
        var panel = new DrivePanelWindow(new("preview", "Synthetic usability"), source, settings); panel.SetPlacement(new(30, 90, 760, 650)); panel.Show();
        try
        {
            await Drain(); await panel.PortableLoadTask;
            Check(panel.EffectiveViewMode == GlobalViewMode.Details && Grid(panel).IsVisible && settings.ViewMode == GlobalViewMode.Icon, "phone actual Details default does not mutate shared filesystem view settings");
            Check(Grid(panel).Items.Cast<FileSystemEntry>().Select(entry => entry.Name).SequenceEqual(["202611__", "202610__", "100APPLE"]), "date folders latest first, unknown last");
            await Open(panel, "storage");
            Check(Grid(panel).Items.Cast<FileSystemEntry>().Where(entry => !entry.IsDirectory).First().PortableItem!.Id == "p0", "file default uses descending device creation metadata");
            Check(((TextBlock)panel.FindName("SearchStatusText")).Text.Contains("현재까지 읽은"), "partial listing does not claim global latest order");
            panel.Activate(); Grid(panel).SelectedItem = Entry(panel, "p0"); Grid(panel).Focus(); Keyboard.Focus(Grid(panel));
            SendKey(panel, Key.Space); await Pump(panel); await Drain();
            var preview = Preview(panel)!;
            Check(preview is not null && preview.CurrentPath is { } path && File.Exists(path), "routed Space opens common QuickPreviewWindow using one verified temporary photo");
            Check(((Image)preview!.FindName("PreviewImage")).Source is not null && ((TextBlock)preview.FindName("FilePosition")).Text.Contains("일부"), "decoded photo and partial-list position shown");
            var firstPath = preview.CurrentPath!; SendKey(preview, Key.Right); await Pump(panel); await Drain();
            Check(Field<string?>(panel, "_portablePreviewTarget") == "p1" && ((FileSystemEntry)Grid(panel).SelectedItem).PortableItem!.Id == "p1" && !File.Exists(firstPath), "Right follows sorted order, updates selection, deletes previous temporary photo");
            SendKey(preview, Key.Right); await Pump(panel);
            Check(Field<string?>(panel, "_portablePreviewTarget") == "p3", "photo navigation skips movie entries");
            SendKey(preview, Key.Left); await Pump(panel); Check(Field<string?>(panel, "_portablePreviewTarget") == "p1", "Left reverses current photo order");
            SendKey(preview, Key.Escape); await Task.WhenAll(Field<HashSet<Task>>(panel, "_portablePreviewClosing").ToArray());
            Check(Preview(panel) is null && Field<string>(panel, "_portablePreviewRoot").Length == 0, "ESC closes common preview and cleans temporary file");

            await Open(panel, "p127"); preview = Preview(panel)!; SendKey(preview, Key.Right); await Drain(); await Pump(panel);
            Check(Field<string?>(panel, "_portablePreviewTarget") == "p128" && source.Pages == 3, "Right across loaded boundary requests exactly the next metadata page");
            Check(Grid(panel).Items.Cast<FileSystemEntry>().Select(entry => entry.Identity).Distinct().Count() == Grid(panel).Items.Count, "page addition has deterministic unique ordering");
            SendKey(preview, Key.Escape); await Drain();
            Sort(panel, nameof(FileSystemEntry.Name));
            var expected = Grid(panel).Items.Cast<FileSystemEntry>().Where(entry => entry.PortableItem is { } item && QuickPreviewPolicy.Kind(item.Name) == QuickPreviewKind.Image && !item.IsFolder).Take(2).ToArray();
            await Open(panel, expected[0].PortableItem!.Id); preview = Preview(panel)!; SendKey(preview, Key.Right); await Pump(panel);
            Check(Field<string?>(panel, "_portablePreviewTarget") == expected[1].PortableItem!.Id, "manual name sort controls preview order");
            SendKey(preview, Key.Escape); await Drain();
            Sort(panel, nameof(FileSystemEntry.ModifiedDate));
            Check(Grid(panel).Items.Cast<FileSystemEntry>().First(entry => !entry.IsDirectory).PortableItem!.Id == "p129", "explicit oldest-first header sort applies device date ascending with unknowns last");
            Sort(panel, nameof(FileSystemEntry.Name));
            ((Button)panel.FindName("ViewModeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await panel.RefreshPortableAsync();
            Check(panel.EffectiveViewMode == GlobalViewMode.Icon && Field<string>(panel, "_sortProperty") == nameof(FileSystemEntry.Name), "refresh retains session view and manual sort");
            ((Button)panel.FindName("HomeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await panel.PortableLoadTask;
            await Open(panel, "storage");
            ((Button)panel.FindName("BackButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await panel.PortableLoadTask;
            ((Button)panel.FindName("ForwardButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await panel.PortableLoadTask;
            Check(panel.EffectiveViewMode == GlobalViewMode.Icon && Field<string>(panel, "_sortProperty") == nameof(FileSystemEntry.Name), "home, folder navigation, Back and Forward preserve session choices");
            await panel.SearchDriveAsync("*.png");
            Check(panel.EffectiveViewMode == GlobalViewMode.Icon && Grid(panel).Items.Cast<FileSystemEntry>().All(entry => entry.Name.EndsWith(".png")), "search retains icon view and confines preview candidates");
            var icon = (ListBox)panel.FindName("IconItemsList"); panel.Activate(); icon.SelectedItem = Grid(panel).Items[0]; icon.Focus(); Keyboard.Focus(icon); SendKey(panel, Key.Space); await Pump(panel);
            Check(Preview(panel) is not null, "Space works in Icon Grid"); SendKey(Preview(panel)!, Key.Escape); await Drain();
            var text = (TextBox)panel.FindName("SearchTextBox"); text.Focus(); Keyboard.Focus(text); SendKey(panel, Key.Space); await Drain();
            Check(Preview(panel) is null, "Space in text editing never opens preview");
            await panel.RefreshPortableAsync();
            await panel.LoadMorePortableAsync();
            var before = source.Copies;
            await Open(panel, "unknown"); Check(source.Copies == before && Preview(panel)!.CurrentPath is null, "unknown file size does not download original");
            await Open(panel, "huge"); Check(source.Copies == before && Preview(panel)!.CurrentPath is null, "over-64MiB descriptor does not allocate a large test file");
            await Open(panel, "codec"); Check(((FrameworkElement)Preview(panel)!.FindName("InformationPanel")).IsVisible, "corrupt/unsupported synthetic HEIC produces information instead of endless loading");
            SendKey(Preview(panel)!, Key.Escape); await Drain();

            source.Block = true; var pending = Open(panel, "p10"); await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            for (var i = 0; i < 20; i++) SendKey(Preview(panel)!, Key.Right);
            source.Block = false; source.Release.TrySetResult(); await pending; await Pump(panel);
            Check(source.Peak == 1 && Field<string?>(panel, "_portablePreviewTarget") == "p30", "rapid navigation coalesces to latest selection with one active download");
            Check(Directory.GetFiles(Field<string>(panel, "_portablePreviewRoot")).Length == 1, "only one preview file is retained");
            await panel.RefreshPortableAsync(); await Pump(panel); await Drain();
            Check(Preview(panel) is null && Field<string>(panel, "_portablePreviewRoot").Length == 0, "folder refresh invalidates old preview objects and cleans disk state");
            source.ResetBlock(); pending = Open(panel, "p0"); await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            panel.SetPortableConnected(false); source.Block = false; source.Release.TrySetResult(); await pending; await Drain();
            Check(Preview(panel) is null && Field<string>(panel, "_portablePreviewRoot").Length == 0, "disconnect discards delayed photo and releases preview state");
        }
        finally { source.Release.TrySetResult(); await panel.PrepareForShutdownAsync(); panel.Close(); await Drain(); }
        source.NewerTail = source.OnlyPhotos = true;
        var reconnect = new DrivePanelWindow(new("preview", "New session"), source, settings); reconnect.Show(); await Drain(); await reconnect.PortableLoadTask;
        Check(reconnect.EffectiveViewMode == GlobalViewMode.Details && Field<ListSortDirection>(reconnect, "_sortDirection") == ListSortDirection.Descending, "new connection resets Details and newest defaults");
        await Open(reconnect, "storage"); await Open(reconnect, "p127"); await reconnect.LoadMorePortableAsync();
        SendKey(Preview(reconnect)!, Key.Right); await Drain(); await Pump(reconnect);
        Check(Field<string?>(reconnect, "_portablePreviewTarget") == "p127" && ((FileSystemEntry)Grid(reconnect).Items[0]).PortableItem!.Id == "p129", "newer later-page photos insert before current anchor without an incorrect forward jump");
        await reconnect.PrepareForShutdownAsync(); reconnect.Close();
        Console.WriteLine($"PASS portable ordering/keyboard preview: {_checks} checks; small synthetic PNG bytes {source.Png.Length}; no real iPhone codec or media validation."); return _checks;
    }
    internal sealed class Source : IPortableMediaSource
    {
        public byte[] Png; public int Pages, Copies, Active, Peak; public bool Block, NewerTail, OnlyPhotos;
        public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void ResetBlock() { Block = true; Started = new(TaskCreationOptions.RunContinuationsAsynchronously); Release = new(TaskCreationOptions.RunContinuationsAsynchronously); }
        public Source()
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8)));
            using var stream = new MemoryStream(); encoder.Save(stream); Png = stream.ToArray();
        }
        public Task<IReadOnlyList<PortableDeviceInfo>> GetDevicesAsync(CancellationToken c = default) => Task.FromResult<IReadOnlyList<PortableDeviceInfo>>([]);
        public Task<PortableMediaPage> ReadPageAsync(string d, string p, int offset, CancellationToken c)
        {
            Pages++; var items = p == "DEVICE" ? new PortableMediaItem[] { new(d, "old", p, "202610__", true, null, null), new(d, "storage", p, "202611__", true, null, null), new(d, "other", p, "100APPLE", true, null, null) }
                : Enumerable.Range(0, 130).Select(i => new PortableMediaItem(d, "p" + i, p, i == 2 ? "movie.mov" : $"photo-{i:D3}.png", false, Png.Length, new DateTime(2026, 11, 12).AddMinutes(NewerTail && i >= 128 ? i : -i)))
                    .Concat(OnlyPhotos ? [] : new PortableMediaItem[] { new(d, "unknown", p, "unknown.png", false, null, null), new(d, "huge", p, "huge.png", false, PortableMediaPolicy.PreviewLimit + 1, null), new(d, "codec", p, "unsupported.heic", false, 2, null) }).ToArray();
            var page = items.Skip(offset).Take(128).ToArray(); return Task.FromResult(new PortableMediaPage(page, offset + page.Length, offset + page.Length < items.Length));
        }
        public Task<byte[]?> ReadThumbnailAsync(PortableMediaItem i, CancellationToken c) => Task.FromResult<byte[]?>(null);
        public async Task<long> CopyToAsync(PortableMediaItem i, Stream target, IProgress<long>? progress, CancellationToken c)
        {
            Copies++; Active++; Peak = Math.Max(Peak, Active);
            try { if (Block) { Started.TrySetResult(); await Release.Task; } c.ThrowIfCancellationRequested(); var bytes = i.Id == "codec" ? new byte[] { 1, 2 } : Png; await target.WriteAsync(bytes, c); return bytes.Length; }
            finally { Active--; }
        }
    }
}
