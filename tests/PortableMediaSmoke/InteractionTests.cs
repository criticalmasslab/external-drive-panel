using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using ExternalDrivePanel;

internal static class InteractionTests
{
    private static int _checks;
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Private)!.GetValue(owner)!;
    private static object? Call(object owner, string name, params object?[] args) => owner.GetType().GetMethod(name, Private)!.Invoke(owner, args);
    private static void Check(bool ok, string message) { _checks++; if (!ok) throw new InvalidOperationException(message); }
    private static async Task Drain() { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(50); }
    private static Selector Active(DrivePanelWindow panel) => (Selector)panel.FindName(panel.EffectiveViewMode == GlobalViewMode.Details ? "DetailsGrid" : "IconItemsList");
    private static System.Collections.IList Selected(Selector view) => view is ListBox list ? list.SelectedItems : ((DataGrid)view).SelectedItems;
    private static object Controller(DrivePanelWindow panel, bool phone) => Field<object>(Field<object>(panel, phone ? "_portableDrag" : "_fileDrag"), "<Selection>k__BackingField");
    private static void Click(object controller, Selector view, int index, ModifierKeys modifiers = ModifierKeys.None, bool release = true)
    {
        var deferred = Call(controller, "PointerDown", view, view.Items[index], modifiers);
        if (release && deferred is not null) Call(controller, "PointerUp", view, deferred);
    }
    private static void SendKey(object controller, Selector view, Key key, ModifierKeys modifiers = ModifierKeys.None) => Call(controller, "HandleKey", view, key, modifiers);
    private static string[] Ids(Selector view) => Selected(view).Cast<FileSystemEntry>().Select(entry => entry.Identity).Order().ToArray();
    private static async Task PhoneFolder(DrivePanelWindow panel)
    {
        await panel.PortableLoadTask;
        await (Task)Call(panel, "OpenPortableAsync", Active(panel).Items.Cast<FileSystemEntry>().Single(entry => entry.PortableItem!.Id == "storage").PortableItem)!;
    }
    private static DrivePanelWindow FilePanel(string root)
    {
        Directory.CreateDirectory(root);
        for (var i = 0; i < 20; i++) File.WriteAllText(Path.Combine(root, $"item-{i:D2}.txt"), "fixture");
        var settings = new GlobalViewSettings(); settings.Restore(new GlobalViewConfig { ViewMode = GlobalViewMode.Details });
        var panel = new DrivePanelWindow(root, "Filesystem selection fixture", settings, new EjectService());
        panel.Show(); ((Button)panel.FindName("DriveTitleButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return panel;
    }
    internal static async Task<int> Run(string root)
    {
        _checks = 0;
        var source = new UsabilityTests.Source { OnlyPhotos = true, NewerTail = true };
        var phone = new DrivePanelWindow(new("preview", "Synthetic selection fixture"), source, new GlobalViewSettings());
        phone.SetPlacement(new(30, 90, 760, 650)); phone.Show(); await PhoneFolder(phone);
        var files = FilePanel(Path.Combine(root, "selection")); files.SetPlacement(new(30, 90, 760, 650));
        try
        {
            foreach (var (panel, portable) in new[] { (files, false), (phone, true) })
            {
                var controller = Controller(panel, portable);
                for (var mode = 0; mode < 2; mode++)
                {
                    await Drain(); var view = Active(panel); Selected(view).Clear(); Call(controller, "Reset");
                    Click(controller, view, 1); Click(controller, view, 4, ModifierKeys.Shift);
                    Check(Selected(view).Count == 4, "both views/backends: Shift range is inclusive");
                    Click(controller, view, 2, ModifierKeys.Control);
                    Check(Selected(view).Count == 3 && !Selected(view).Contains(view.Items[2]), "Ctrl toggles one row");
                    Click(controller, view, 6, ModifierKeys.Control | ModifierKeys.Shift);
                    Check(Selected(view).Count == 6 && Selected(view).Contains(view.Items[1]), "Ctrl+Shift unions from stable Ctrl anchor");
                    var snapshot = Ids(view); Click(controller, view, 3, release: false);
                    Check(Ids(view).SequenceEqual(snapshot), "mouse-down on selected group preserves entire drag selection");
                    Call(controller, "PointerUp", view, view.Items[3]); Check(Selected(view).Count == 1, "plain click without drag collapses on release");
                    SendKey(controller, view, Key.Home); SendKey(controller, view, Key.Down, ModifierKeys.Shift);
                    Check(Selected(view).Count >= 2, "keyboard Shift+Down extends current display range");
                    var pages = source.Pages; var copies = source.Copies;
                    SendKey(controller, view, Key.A, ModifierKeys.Control);
                    Check(Selected(view).Count == view.Items.Count && source.Pages == pages && source.Copies == copies, "Ctrl+A selects loaded scope without metadata/original reads");
                    Click(controller, view, 1); var anchor = ((FileSystemEntry)view.Items[1]).Identity;
                    var grid = (DataGrid)panel.FindName("DetailsGrid");
                    Call(panel, "DetailsGrid_OnSorting", grid, new DataGridSortingEventArgs(grid.Columns.First(column => column.SortMemberPath == nameof(FileSystemEntry.Name))));
                    view = Active(panel); var target = Math.Min(8, view.Items.Count - 1);
                    var anchorIndex = view.Items.Cast<FileSystemEntry>().ToList().FindIndex(entry => entry.Identity == anchor);
                    Click(controller, view, target, ModifierKeys.Shift);
                    Check(Selected(view).Count == Math.Abs(anchorIndex - target) + 1, "sort uses identity anchor with new visible order");
                    snapshot = Ids(view);
                    ((Button)panel.FindName("ViewModeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Drain(); Check(Ids(Active(panel)).SequenceEqual(snapshot), "view switch preserves selected identities");
                }
            }
            var phoneView = Active(phone); var ctrl = Controller(phone, true); Click(ctrl, phoneView, 2);
            var id = ((FileSystemEntry)phoneView.Items[2]).Identity; var beforeCopies = source.Copies;
            await phone.LoadMorePortableAsync();
            Check(Ids(Active(phone)).SequenceEqual([id]) && source.Copies == beforeCopies, "new metadata page preserves selected ID without originals");
            await phone.SearchDriveAsync("photo-00");
            phoneView = Active(phone); Click(ctrl, phoneView, 0); Click(ctrl, phoneView, 4, ModifierKeys.Shift);
            Check(Selected(phoneView).Count == 5 && phoneView.Items.Count == 9, "range selection respects bounded folder search results");
            phone.Activate(); phoneView.Focus(); Keyboard.Focus(phoneView);
            var selectedBefore = Ids(phoneView);
            await (Task)Call(phone, "OpenPortableAsync", ((FileSystemEntry)phoneView.Items[0]).PortableItem)!;
            Check(Ids(phoneView).SequenceEqual(selectedBefore), "opening preview preserves multi-selection");
            phone.Activate(); phoneView.Focus(); Click(ctrl, phoneView, 1); Click(ctrl, phoneView, 5, ModifierKeys.Shift); await Drain();
            Check(Selected(phoneView).Count == 5, "open preview never collapses a range selection");
            foreach (var key in new[] { System.Windows.Input.Key.Delete, System.Windows.Input.Key.F2 })
            {
                var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(phone), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                phone.RaiseEvent(e); Check(e.Handled, "phone destructive keyboard action is explicitly blocked");
            }
            // Measure selection only: no WPD requests, downloaded media, or large disk fixture.
            var list = new PanelListBox { SelectionMode = SelectionMode.Extended };
            for (var i = 0; i < 2000; i++) list.Items.Add(FileSystemEntry.FromPortable(new("scale", i.ToString(), "folder", i + ".jpg", false, 1, null)));
            var type = typeof(DrivePanelWindow).Assembly.GetType("ExternalDrivePanel.PanelItemSelection")!;
            var selection = Activator.CreateInstance(type, Private, null, new object[] { new Selector[] { list } }, null)!;
            var heap = GC.GetTotalMemory(false); var clock = Stopwatch.StartNew(); SendKey(selection, list, System.Windows.Input.Key.A, ModifierKeys.Control); clock.Stop();
            Check(list.SelectedItems.Count == 2000, "2000 loaded items selected without media fixture");
            Console.WriteLine($"SELECTION synthetic 2000: {clock.Elapsed.TotalMilliseconds:F2}ms; managed heap delta={GC.GetTotalMemory(false) - heap}B; metadata/original requests=0; unseen items=0.");
            ((IDisposable)selection).Dispose();
            var largeGrid = new PanelDataGrid { SelectionMode = DataGridSelectionMode.Extended, SelectionUnit = DataGridSelectionUnit.FullRow };
            foreach (var item in list.Items) largeGrid.Items.Add(item);
            selection = Activator.CreateInstance(type, Private, null, new object[] { new Selector[] { largeGrid } }, null)!;
            clock.Restart(); Click(selection, largeGrid, 0); Click(selection, largeGrid, 1999, ModifierKeys.Shift); clock.Stop();
            Check(largeGrid.SelectedItems.Count == 2000, "DataGrid transaction selects 2000-row inclusive range");
            Console.WriteLine($"SELECTION synthetic Details 2000-range: {clock.Elapsed.TotalMilliseconds:F2}ms; metadata/original requests=0.");
            ((IDisposable)selection).Dispose();
        }
        finally { await phone.PrepareForShutdownAsync(); phone.Close(); files.Close(); await Drain(); }
        Console.WriteLine($"PASS interaction parity: {_checks} synthetic checks; Details/Icon × filesystem/phone; GUI physical input reported separately."); return _checks;
    }
    internal static async Task InteractiveAsync(string root)
    {
        var source = new UsabilityTests.Source { OnlyPhotos = true };
        var phone = new DrivePanelWindow(new("preview", "Synthetic selection"), source, new GlobalViewSettings()); phone.SetPlacement(new(30, 90, 760, 650)); phone.Show(); await PhoneFolder(phone);
        var files = FilePanel(Path.Combine(root, "gui-selection")); files.SetPlacement(new(820, 90, 760, 650));
        var closed = new TaskCompletionSource(); var remaining = 2;
        foreach (var (panel, label) in new[] { (phone, "iPhone"), (files, "filesystem") })
        {
            panel.ShowInTaskbar = true;
            panel.Closed += (_, _) => { if (--remaining == 0) closed.TrySetResult(); };
            void Status() => panel.Title = $"EDP selection {label} — {Selected(Active(panel)).Count} selected";
            foreach (var name in new[] { "DetailsGrid", "IconItemsList" }) ((Selector)panel.FindName(name)).SelectionChanged += (_, _) => Status();
            Status();
        }
        Console.WriteLine("INTERACTIVE ready: synthetic panels only; timeout 5min; fixture bytes140; no real media.");
        try { await Task.WhenAny(closed.Task, Task.Delay(TimeSpan.FromMinutes(5))); }
        finally { await phone.PrepareForShutdownAsync(); phone.Close(); files.Close(); }
    }
    internal static async Task DeviceSelection(DrivePanelWindow panel)
    {
        if (Active(panel).Items.Count < 8) { Console.WriteLine("DEVICE selection SKIP: fewer than eight loaded items."); return; }
        var controller = Controller(panel, true);
        for (var i = 0; i < 2; i++)
        {
            var view = Active(panel); Call(controller, "Reset"); Selected(view).Clear();
            Click(controller, view, 0); Click(controller, view, 4, ModifierKeys.Shift);
            var range = Selected(view).Count == 5;
            Click(controller, view, 2, ModifierKeys.Control); var toggle = Selected(view).Count == 4;
            Click(controller, view, 7, ModifierKeys.Control | ModifierKeys.Shift); var union = Selected(view).Count == 8;
            SendKey(controller, view, System.Windows.Input.Key.A, ModifierKeys.Control);
            Console.WriteLine($"DEVICE metadata selection {panel.EffectiveViewMode}: loaded={view.Items.Count}; Shift={range}; Ctrl={toggle}; CtrlShift={union}; CtrlA={Selected(view).Count == view.Items.Count}. Policy calls against real WPD IDs; no physical modifier mouse-click claim; no original stream requested.");
            if (!range || !toggle || !union) throw new InvalidOperationException("Device selection policy mismatch");
            ((Button)panel.FindName("ViewModeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Drain();
        }
    }
}
