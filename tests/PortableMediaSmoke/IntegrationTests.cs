using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using ExternalDrivePanel;
using Localization = ExternalDrivePanel.Localization;

internal static class IntegrationTests
{
    private static int _checks;
    private static void Check(bool value, string message) { _checks++; if (!value) throw new InvalidOperationException(message); }
    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
    private static void Arrange(App app) => typeof(App).GetMethod("RepositionWindows", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(app, null);
    [STAThread]
    public static int Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "EDP-IntegratedPanels-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var config = new AppConfig { NotifyNewDrive = false }; var snapshots = new List<DriveSnapshot>();
        for (uint i = 1; i <= 3; i++)
        {
            var drive = Directory.CreateDirectory(Path.Combine(root, "volume-" + i)).FullName + "\\";
            snapshots.Add(new(i, drive, "Synthetic drive " + i, DriveType.Fixed));
            config.Drives[i.ToString()] = new DriveConfig { Registered = true }; config.DriveOrder.Add(i.ToString());
        }
        config.Zone.GridCols = 1; config.Zone.CellCol = 0; config.Zone.MarginAll = 12;
        var store = new ConfigStore(Path.Combine(root, "config.json")); Check(store.Save(config), "fixture settings");
        var source = new Source { Devices = [new("fake", "Synthetic iPhone") { StableId = new string('A', 64) }, new("FAKE", "Duplicate notification")] };
        var app = new App(store, () => snapshots.ToArray(), development: true, portableSource: source); var exit = 0;
        app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
        {
            try
            {
                await app.RefreshPortableDevicesAsync(); await Settle();
                Check(app.PortablePanels.Count == 1, "duplicate/case-varying device IDs coalesce");
                var phone = app.PortablePanels.Single(); await phone.PortableLoadTask;
                Localization.SetLanguage("en"); await Settle();
                Check(((TextBlock)phone.FindName("SearchStatusText")).Text.Contains("Current folder") && ((Button)phone.FindName("NewItemButton")).ToolTip!.ToString()!.Contains("iPhone"), "portable status and common actions translate live");
                Localization.SetLanguage("ko"); await Settle();
                Check(Field<DrivePanelWindow[]>(app, "_layoutPanels").Length == 4, "three volumes plus iPhone share one layout");
                var zone = Field<ZoneSettings>(app, "_zoneSettings");
                var monitors = new MonitorService().GetMonitors();
                for (var monitor = 0; monitor < monitors.Count; monitor++)
                foreach (var direction in new[] { SplitDirection.Vertical, SplitDirection.Horizontal })
                foreach (var responsive in new[] { false, true })
                {
                    zone.MonitorIndex = monitor; zone.SplitDirection = direction; zone.ResponsivePanels = responsive;
                    Arrange(app); await Settle(); Verify(app);
                    Check(phone.LayoutItemCount == 6, "phone content contributes to automatic sizing");
                }
                var state = Field<PanelLayoutState>(app, "_panelLayout");
                foreach (var retainedDirection in Enum.GetValues<SplitDirection>())
                {
                    zone.SplitDirection = retainedDirection; zone.ResponsivePanels = false; Arrange(app); await Settle();
                    var rectangles = state.Panels(); var lastBoundary = 2;
                    var horizontal = retainedDirection == SplitDirection.Horizontal;
                    var x = horizontal ? rectangles[lastBoundary].X + rectangles[lastBoundary].Width : rectangles[lastBoundary].X + 20;
                    var y = horizontal ? rectangles[lastBoundary].Y + 20 : rectangles[lastBoundary].Y + rectangles[lastBoundary].Height;
                    var delta = (horizontal ? state.Cell.Width : state.Cell.Height - 42) * -.05;
                    state.Drag(state.Begin(new(ResizeEdges.None, lastBoundary), x, y), x + (horizontal ? delta : 0), y + (horizontal ? 0 : delta));
                    Arrange(app); await Settle(); var retained = state.Panels().ToArray();
                    source.ItemCount = 30; await phone.RefreshPortableAsync(); await phone.SearchDriveAsync("*.HEIC"); await Settle();
                    Check(state.Panels().SequenceEqual(retained), "phone progressive content/search does not reset fixed device shares");
                    source.Devices = []; await app.RefreshPortableDevicesAsync(); await Settle();
                    source.Devices = [new("changed-connection", "Synthetic iPhone") { StableId = new string('A', 64) }];
                    await app.RefreshPortableDevicesAsync(); await Settle(); phone = app.PortablePanels.Single();
                    Check(state.Panels().SequenceEqual(retained), "stable phone identity restores fixed share across changed connection IDs");
                    typeof(App).GetMethod("SaveConfig", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(app, null); await store.FlushAsync();
                    var fixedMap = store.Load().FixedPanelSizes!.For(retainedDirection);
                    Check(fixedMap.ContainsKey("phone:" + new string('A', 64)) && !fixedMap.Keys.Any(k => k.Contains("connection") || k.StartsWith("session:")), "phone persistence uses stable identity, never WPD object/connection IDs");
                }
                source.ItemCount = 6;
                zone.SplitDirection = SplitDirection.Vertical; zone.ResponsivePanels = true;
                Arrange(app); await Settle();
                var cell = state.Cell; var hit = state.HitTest(cell.X, cell.Y + cell.Height / 2)!;
                state.Drag(state.Begin(hit, cell.X, cell.Y + cell.Height / 2), cell.X + 20, cell.Y + cell.Height / 2);
                Arrange(app); await Settle(); Verify(app);
                Check(state.Cell.X != cell.X, "shared outer-edge resize affects integrated phone");
                var group = (IEnumerable<Window>)typeof(App).GetMethod("PanelWindows", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(app, null)!;
                Check(group.Contains(phone), "phone participates in panel reveal/activation group");
                var views = Field<GlobalViewSettings>(app, "_viewSettings"); views.SetViewMode(GlobalViewMode.Details); await Settle();
                Check(Field<DrivePanelWindow[]>(app, "_layoutPanels").All(p => ((DataGrid)p.FindName("DetailsGrid")).IsVisible), "global details view reaches every device");
                views.SetViewMode(GlobalViewMode.Icon); views.IncreaseIconSize(); await Settle();
                Check(Field<DrivePanelWindow[]>(app, "_layoutPanels").All(p => (double)p.Resources["IconGlyphSize"] == views.IconSize), "global icon metrics identical");
                source.Devices = []; await app.RefreshPortableDevicesAsync(); await Settle();
                Check(Field<DrivePanelWindow[]>(app, "_layoutPanels").Length == 3 && app.PortablePanels.Count == 0, "volume-only after phone removal"); Verify(app);
                source.Devices = [new("fake", "Synthetic iPhone")]; await app.RefreshPortableDevicesAsync(); await Settle(); phone = app.PortablePanels.Single();
                snapshots.Clear(); typeof(App).GetMethod("RefreshPanels", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(app, null); await Settle();
                Check(Field<DrivePanelWindow[]>(app, "_layoutPanels").SequenceEqual([phone]), "iPhone-only layout"); Verify(app);
                source.Devices = []; await app.RefreshPortableDevicesAsync(); await Settle();
                Check(app.PortablePanels.Count == 0 && Field<DrivePanelWindow[]>(app, "_layoutPanels").Length == 0, "disconnect removes panel and reallocates");
                source.Devices = [new("fake", "Reconnected iPhone")]; await app.RefreshPortableDevicesAsync(); await Settle();
                Check(app.PortablePanels.Count == 1 && !ReferenceEquals(phone, app.PortablePanels.Single()), "reconnect creates a fresh object-ID session");
                source.Devices = []; await app.RefreshPortableDevicesAsync(); await Settle();
                var saved = store.Load(); Check(saved.Drives.Count == 3 && saved.DriveOrder.SequenceEqual(new[] { "1", "2", "3" }), "phone never enters volume settings schema");
                Console.WriteLine($"PASS PortablePanelIntegration: {_checks} checks; mixed/phone-only/no-phone, {monitors.Count} monitors, both directions and sizing modes, physical bounds, resize and lifecycle.");
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); exit = 1; }
            finally
            {
                foreach (var phone in app.PortablePanels.ToArray()) await phone.PrepareForShutdownAsync();
                app.Shutdown();
            }
        }));
        app.Run();
        if (!Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)) throw new IOException("Unsafe test cleanup path.");
        Directory.Delete(root, true); Console.WriteLine("Synthetic integration files removed; no user config or hardware accessed."); return exit;
    }
    private static void Verify(App app)
    {
        var panels = Field<DrivePanelWindow[]>(app, "_layoutPanels"); var state = Field<PanelLayoutState>(app, "_panelLayout"); var bounds = state.Panels();
        Check(panels.Length == bounds.Count, "one rectangle per device");
        for (var i = 0; i < panels.Length; i++)
        {
            GetWindowRect(new WindowInteropHelper(panels[i]).Handle, out var actual); var expected = bounds[i];
            Check(Math.Abs(actual.Left - expected.X) <= 1 && Math.Abs(actual.Top - expected.Y) <= 1 && Math.Abs(actual.Right - actual.Left - expected.Width) <= 1 && Math.Abs(actual.Bottom - actual.Top - expected.Height) <= 1, "native device rectangle matches common layout");
        }
    }
    private static async Task Settle() { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(80); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rectangle);
    private sealed class Source : IPortableMediaSource
    {
        public IReadOnlyList<PortableDeviceInfo> Devices = [];
        public int ItemCount = 6;
        public Task<IReadOnlyList<PortableDeviceInfo>> GetDevicesAsync(CancellationToken c = default) => Task.FromResult(Devices);
        public Task<PortableMediaPage> ReadPageAsync(string device, string parent, int offset, CancellationToken c) => Task.FromResult(new PortableMediaPage(
            Enumerable.Range(0, ItemCount).Select(i => new PortableMediaItem(device, i.ToString(), parent, "Photo " + i + ".HEIC", false, null, null)).ToArray(), ItemCount, false));
        public Task<byte[]?> ReadThumbnailAsync(PortableMediaItem i, CancellationToken c) => Task.FromResult<byte[]?>(null);
        public Task<long> CopyToAsync(PortableMediaItem i, Stream s, IProgress<long>? p, CancellationToken c) => throw new InvalidOperationException("Listing must never read originals");
    }
}
