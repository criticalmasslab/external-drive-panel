using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ExternalDrivePanel;

internal static class FixedSizingTests
{
    private static int _checks;
    private static void Check(bool value, string message) { _checks++; if (!value) throw new InvalidOperationException(message); }
    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;
    private static void Call(object owner, string method) => owner.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(owner, null);
    private static readonly FavoriteLayoutProfile Profile = new(10, false, 124, 116, 1, 1, 0, 0);
    private static double Extent(LayoutRect rect, SplitDirection direction) => direction == SplitDirection.Horizontal ? rect.Width : rect.Height;
    internal static void Drag(PanelLayoutState state, int boundary, double delta)
    {
        var panel = state.Panels()[boundary]; var horizontal = state.Direction == SplitDirection.Horizontal;
        var x = horizontal ? panel.X + panel.Width : panel.X + 20; var y = horizontal ? panel.Y + 20 : panel.Y + panel.Height;
        Check(state.HitTest(x, y)?.Boundary == boundary, "fixed divider hover hit");
        state.Drag(state.Begin(new(ResizeEdges.None, boundary), x, y), x + (horizontal ? delta : 0), y + (horizontal ? 0 : delta));
    }
    internal static void Model(string root)
    {
        foreach (var direction in Enum.GetValues<SplitDirection>())
        {
            var saved = new Dictionary<string, double>(); var keys = new[] { "volume:1", "volume:2", "volume:3" };
            var cell = new LayoutRect(-1600, 20, 1800, 1242); var state = new PanelLayoutState();
            state.Configure(cell, Enumerable.Repeat(Profile, 3).ToArray(), direction, false, keys, saved);
            var equal = state.Panels(); Check(equal.Max(p => Extent(p, direction)) - equal.Min(p => Extent(p, direction)) <= 1, "initial equal allocation");
            var extent = direction == SplitDirection.Horizontal ? 1800 : 1200;
            Drag(state, 0, extent / 6); Drag(state, 1, extent / 12);
            var adjusted = state.Panels().ToArray();
            Check(Math.Abs(Extent(adjusted[0], direction) - 2 * Extent(adjusted[1], direction)) <= 1, "manual 2:1:1 split");
            state.Configure(cell, Enumerable.Repeat(new FavoriteLayoutProfile(500, false, 124, 116, 1, 1, 0, 0), 3).ToArray(), direction, false, keys, saved);
            Check(state.Panels().SequenceEqual(adjusted), "content changes do not reset manual ratios");
            var config = new AppConfig { FixedPanelSizes = new() }; config.FixedPanelSizes.For(direction).Clear();
            foreach (var pair in saved) config.FixedPanelSizes.For(direction)[pair.Key] = pair.Value;
            var store = new ConfigStore(Path.Combine(root, "fixed-" + direction + ".json")); Check(store.Save(config), "fixed profile writes existing v1 schema");
            var restored = new PanelLayoutState(); var loaded = store.Load();
            restored.Configure(cell, Enumerable.Repeat(Profile, 3).ToArray(), direction, false, keys, loaded.FixedPanelSizes!.For(direction));
            Check(restored.Panels().SequenceEqual(adjusted), "restart restores exact division");
            state.Configure(cell, Enumerable.Repeat(Profile, 2).ToArray(), direction, false, keys[..2], saved);
            Check(Math.Abs(Extent(state.Panels()[0], direction) / Extent(state.Panels()[1], direction) - 2) < .01, "removal preserves remaining relative sizes");
            state.Configure(cell, Enumerable.Repeat(Profile, 3).ToArray(), direction, false, keys, saved);
            Check(state.Panels().SequenceEqual(adjusted), "reconnection restores old device share");
            state.Configure(cell, Enumerable.Repeat(Profile, 4).ToArray(), direction, false, [.. keys, "volume:4"], saved);
            Check(Math.Abs(Extent(state.Panels()[0], direction) / Extent(state.Panels()[1], direction) - 2) < .01, "new device gets an average share without resetting existing ratios");
            var beforeAuto = JsonSerializer.Serialize(saved);
            state.Configure(cell, Enumerable.Repeat(Profile, 3).ToArray(), direction, false, keys, saved);
            state.Configure(cell, Enumerable.Repeat(Profile, 3).ToArray(), direction, true, keys, saved);
            if (direction == SplitDirection.Horizontal)
                Check(state.Panels().Max(p => p.Width) - state.Panels().Min(p => p.Width) <= 1, "automatic horizontal mode does not inherit manual shares");
            Drag(state, 0, -10);
            Check(JsonSerializer.Serialize(saved) == beforeAuto, "automatic mode never writes fixed profile");
            state.Configure(cell, Enumerable.Repeat(Profile, 3).ToArray(), direction, false, keys, saved);
            Check(state.Panels().SequenceEqual(adjusted), "switching back restores fixed profile");
            var resized = cell with { Width = 1000, Height = 750 };
            state.Configure(resized, Enumerable.Repeat(Profile, 3).ToArray(), direction, false, keys, saved);
            Check(state.Panels().All(p => Extent(p, direction) >= (direction == SplitDirection.Horizontal ? 300 : 164)), "monitor shrink clamps minimum sizes");
            state.ResetFixedSizes(); state.Configure(cell, Enumerable.Repeat(Profile, 3).ToArray(), direction, false, keys, saved);
            Check(saved.Count == 0 && state.Panels().Max(p => Extent(p, direction)) - state.Panels().Min(p => Extent(p, direction)) <= 1, "explicit equal reset clears this direction's profile");
            state.Configure(cell, [Profile], direction, false, [keys[0]], saved);
            Check(state.HitTest(cell.X + cell.Width / 2, cell.Y + cell.Height / 2) is null, "one device has no split divider");
        }
        var transient = new PanelLayoutState(); var persistent = new Dictionary<string, double>(); var profiles = new[] { Profile, Profile };
        transient.Configure(new(0, 0, 1200, 1000), profiles, SplitDirection.Vertical, false, ["volume:1", "session:phone"], persistent);
        Drag(transient, 0, 30); Check(persistent.Keys.SequenceEqual(["volume:1"]), "unknown phone connection IDs never enter saved settings");
        Console.WriteLine($"PASS fixed retained sizing model: {_checks} checks, restart/removal/reconnection/minima/mode isolation/reset.");
    }
    internal static async Task AppBehavior(App app, ConfigStore store, Func<DriveSnapshot[]> getSnapshots, Action<DriveSnapshot[]> setSnapshots)
    {
        var zone = Field<ZoneSettings>(app, "_zoneSettings"); var originalZone = zone.Clone(); var originalSnapshots = getSnapshots();
        var state = Field<PanelLayoutState>(app, "_panelLayout");
        try
        {
            zone.GridCols = 1; zone.CellCol = 0; zone.ResponsivePanels = false; zone.MarginAll = 8; zone.MarginUniform = true;
            foreach (var direction in Enum.GetValues<SplitDirection>())
            {
                zone.SplitDirection = direction; Call(app, "ResetManualLayout"); await Settle();
                var extent = state.Panels().Sum(p => Extent(p, direction)); Drag(state, 0, extent / 6); Drag(state, 1, extent / 12);
                Call(app, "RepositionWindows"); await Settle(); var adjusted = state.Panels().ToArray();
                var panels = Field<Dictionary<uint, DrivePanelWindow>>(app, "_panels"); var panel = panels[1];
                var navigate = panel.GetType().GetMethod("NavigateTo", BindingFlags.Instance | BindingFlags.NonPublic)!;
                navigate.Invoke(panel, [originalSnapshots[0].Root, true]); await Settle();
                await panel.SearchDriveAsync("*missing*"); await Settle();
                await panel.SearchDriveAsync(""); await Settle();
                Field<GlobalViewSettings>(app, "_viewSettings").SetViewMode(GlobalViewMode.Details); await Settle();
                Field<GlobalViewSettings>(app, "_viewSettings").SetViewMode(GlobalViewMode.Icon); await Settle();
                Check(state.Panels().SequenceEqual(adjusted), "navigation/search/view/real content events preserve fixed geometry");
                setSnapshots(originalSnapshots[..2]); Call(app, "RefreshPanels"); await Settle();
                Check(Math.Abs(Extent(state.Panels()[0], direction) / Extent(state.Panels()[1], direction) - 2) < .02, "real disconnect preserves visible proportions");
                setSnapshots(originalSnapshots); Call(app, "RefreshPanels"); await Settle();
                Check(state.Panels().SequenceEqual(adjusted), "real reconnection restores proportions without equal reset");
                Call(app, "SaveConfig"); await store.FlushAsync();
                var config = store.Load(); Check(config.FixedPanelSizes!.For(direction).Count >= 3, "app saves stable volume shares");
                Exception? dialogFailure = null;
                _ = app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    var dialog = app.Windows.OfType<ZoneSettingsWindow>().Single();
                    try
                    {
                        var reset = (Button)dialog.FindName("EqualSizesResetButton");
                        Check(reset.IsEnabled, "equal reset is available in retained mode");
                        reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Check(state.Panels().Max(p => Extent(p, direction)) - state.Panels().Min(p => Extent(p, direction)) <= 1, "settings reset immediately restores equal sizes");
                    }
                    catch (Exception error) { dialogFailure = error; }
                    finally { ((Button)dialog.FindName("CancelButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
                }));
                app.GetType().GetMethod("TopBar_OnSettingsRequested", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(app, [null, EventArgs.Empty]);
                if (dialogFailure is not null) throw dialogFailure;
                await Settle();
                Check(state.Panels().SequenceEqual(adjusted), "cancelling settings restores saved manual sizes after reset");
            }
            Console.WriteLine("PASS fixed retained sizing WPF: navigation/search/view, device removal/reconnection and persisted profiles.");
        }
        finally { setSnapshots(originalSnapshots); zone.CopyFrom(originalZone); Call(app, "RefreshPanels"); Call(app, "ResetManualLayout"); }
    }
    private static async Task Settle() { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(70); }
}
