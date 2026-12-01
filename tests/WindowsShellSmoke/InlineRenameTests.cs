using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using ExternalDrivePanel;

internal static class InlineRenameTests
{
    internal const string LongFolderName = "긴 한글 폴더명_외장 드라이브 현장 검측 사진 정리와 개발 이력 보관_수평 스크롤 및 이름 변경 편집 높이 확인용_2026년 12월 자료";
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int _checks;
    private static void Check(bool ok, string text) { _checks++; if (!ok) throw new Exception(text); }
    private static object? Call(object owner, string name, params object?[] args) => owner.GetType().GetMethod(name, Hidden)!.Invoke(owner, args);
    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Hidden)!.GetValue(owner)!;
    private static Selector View(DrivePanelWindow panel) => (Selector)panel.FindName(panel.EffectiveViewMode == GlobalViewMode.Details ? "DetailsGrid" : "IconItemsList");
    private static bool Editing(object editor) => (bool)editor.GetType().GetProperty("IsEditing", Hidden)!.GetValue(editor)!;
    private static TextBox Text(object editor) => (TextBox)editor.GetType().GetProperty("Editor", Hidden)!.GetValue(editor)!;
    private static void Cancel(object editor) => Call(editor, "Cancel", false);
    private static Task Commit(object editor) => (Task)Call(editor, "CommitAsync")!;
    private static async Task Drain(int ms = 40) { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(ms); }
    private static void Key(UIElement surface, Key key) => surface.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(surface), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    private static async Task Begin(DrivePanelWindow panel, object controller, string path)
    {
        panel.Activate();
        var view = View(panel); view.SelectedItem = view.Items.Cast<FileSystemEntry>().Single(item => item.FullPath == path);
        view.Focus(); Keyboard.Focus(view); await Drain();
        Check((bool)Call(controller, "BeginSelection", new object[] { new ItemMenuTarget[] { new(path, Directory.Exists(path)) } })!, "selected row exposes inline name label");
        Check(Editing(controller) && Text(controller).IsKeyboardFocused, "inline textbox receives keyboard focus");
    }
    internal static async Task HeightAsync(DrivePanelWindow panel, string root)
    {
        var startChecks = _checks;
        var commands = Field<object>(panel, "_fileCommands");
        var controller = commands.GetType().GetProperty("InlineRename", Hidden)!.GetValue(commands)!;
        var folder = Directory.CreateDirectory(Path.Combine(root, LongFolderName)).FullName;
        var file = Path.Combine(root, LongFolderName + ".txt"); File.WriteAllText(file, "height fixture");
        try
        {
            Call(panel, "SetPanelViewMode", GlobalViewMode.Details); Call(panel, "NavigateTo", root, false); await Drain();
            foreach (var path in new[] { folder, file })
            {
                await Begin(panel, controller, path); await Drain();
                var editor = Text(controller); var adorner = Field<Adorner>(controller, "_adorner"); var label = Field<TextBlock>(controller, "_label");
                var grid = (DataGrid)View(panel); var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(grid.SelectedItem);
                var cell = Ancestor<DataGridCell>(label)!;
                var boxInRow = editor.TransformToVisual(row).TransformBounds(new Rect(editor.RenderSize));
                var boxInCell = editor.TransformToVisual(cell).TransformBounds(new Rect(editor.RenderSize));
                var labelInCell = label.TransformToVisual(cell).TransformBounds(new Rect(label.RenderSize));
                var pixel = 1 / VisualTreeHelper.GetDpi(editor).DpiScaleY;
                Console.WriteLine($"DETAILS GEOMETRY: row={row.ActualHeight:F2}; label={label.ActualHeight:F2}; editor={editor.ActualHeight:F2}; top={boxInRow.Top:F2}; bottom={boxInRow.Bottom:F2}; left={boxInCell.Left:F2}; name-left={labelInCell.Left:F2}; right={boxInCell.Right:F2}; cell={cell.ActualWidth:F2}; dpi={VisualTreeHelper.GetDpi(editor).DpiScaleY:F2}");
                Check(boxInRow.Top >= -pixel && boxInRow.Bottom <= row.ActualHeight + pixel, "Details editor stays within the actual rendered row");
                Check(editor.ActualHeight <= label.ActualHeight + pixel && editor.TextWrapping == TextWrapping.NoWrap, "Details editor has filename single-line height and no wrapping");
                Check(Math.Abs(boxInCell.Left - labelInCell.Left) <= pixel && boxInCell.Right <= cell.ActualWidth + pixel, "Details editor aligns with name region and stays inside its column");
                Check(editor.ToolTip is null, "no empty error tooltip during normal editing");
                editor.CaretIndex = editor.Text.Length; editor.ScrollToHorizontalOffset(double.MaxValue); await Drain();
                Console.WriteLine($"DETAILS SCROLL: editing={Editing(controller)}; offset={editor.HorizontalOffset:F2}; lines={editor.LineCount}; text={editor.Text.Length}; width={editor.ActualWidth:F2}");
                Check(Editing(controller) && editor.HorizontalOffset > 0 && editor.LineCount == 1, "long Korean name scrolls horizontally on one line without cancelling");
                editor.Text = "bad?.txt"; await Commit(controller); await Drain();
                boxInRow = editor.TransformToVisual(row).TransformBounds(new Rect(editor.RenderSize));
                Check(Editing(controller) && boxInRow.Bottom <= row.ActualHeight + pixel, "validation feedback does not enlarge the row editor");
                var errorTip = editor.ToolTip as ToolTip;
                Check(errorTip?.IsOpen == true, "Details validation feedback is visible outside row layout");
                Key(editor, System.Windows.Input.Key.Escape); Check(!Editing(controller) && (Directory.Exists(path) || File.Exists(path)), "long-name edit cancels without changing source");
                Check(errorTip?.IsOpen == false, "cancel closes detached validation popup");
            }
            await Begin(panel, controller, folder); Text(controller).Text = LongFolderName + "_변경"; await Commit(controller); await Drain();
            var renamed = Path.Combine(root, LongFolderName + "_변경");
            Check(Directory.Exists(renamed) && !Directory.Exists(folder), "long Korean folder rename succeeds through existing Shell operation");
            Call(panel, "SetPanelViewMode", GlobalViewMode.Icon); await Drain(); await Begin(panel, controller, file); await Drain();
            Check(Text(controller).TextWrapping == TextWrapping.Wrap && Text(controller).ActualHeight <= Field<TextBlock>(controller, "_label").ActualHeight, "Icon editor wraps within its reserved caption height");
            Key(Text(controller), System.Windows.Input.Key.Escape);
        }
        finally { Cancel(controller); }
        Console.WriteLine($"PASS inline height: {_checks - startChecks} checks; rendered Details file/folder row bounds, Korean horizontal scrolling, error feedback, cancel/rename and unchanged Icon layout.");
    }
    private static T? Ancestor<T>(DependencyObject item) where T : DependencyObject
    {
        for (var node = VisualTreeHelper.GetParent(item); node is not null; node = VisualTreeHelper.GetParent(node)) if (node is T match) return match;
        return null;
    }
    internal static async Task IconBoundsAsync(DrivePanelWindow panel, string root)
    {
        var start = _checks;
        var controller = Field<object>(panel, "_fileCommands").GetType().GetProperty("InlineRename", Hidden)!.GetValue(Field<object>(panel, "_fileCommands"))!;
        var paths = Enumerable.Range(0, 12).Select(i => Path.Combine(root, $"{i:00}_" + LongFolderName + (i % 2 == 0 ? "" : ".txt"))).ToArray();
        foreach (var path in paths) { if (path.EndsWith(".txt")) File.WriteAllText(path, "icon fixture"); else Directory.CreateDirectory(path); }
        try
        {
            foreach (var monitor in new MonitorService().GetMonitors())
            {
                panel.SetPlacement(new(monitor.Left + 30, monitor.Top + 100, 760, 620));
                Call(panel, "SetPanelViewMode", GlobalViewMode.Icon); Call(panel, "NavigateTo", root, false); await Drain();
                foreach (var size in new[] { 16, 32, 64 })
                {
                    var settings = Field<GlobalViewSettings>(panel, "_viewSettings");
                    settings.Restore(new GlobalViewConfig { IconSize = size }); panel.ApplyGlobalViewSettings(); await Drain();
                    foreach (var path in paths.Take(8))
                    {
                        var list = (ListBox)View(panel); var item = list.Items.Cast<FileSystemEntry>().Single(x => x.FullPath == path);
                        list.ScrollIntoView(item); await Drain();
                        var containers = list.Items.Cast<object>().Select(x => (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(x)).ToArray();
                        var before = containers.Select(x => x.TransformToVisual(list).TransformBounds(new Rect(x.RenderSize))).ToArray();
                        await Begin(panel, controller, path); await Drain();
                        var text = Text(controller); var label = Field<TextBlock>(controller, "_label");
                        var bounds = text.TransformToVisual(list).TransformBounds(new Rect(text.RenderSize));
                        var caption = label.TransformToVisual(list).TransformBounds(new Rect(label.RenderSize));
                        var pixel = 1 / VisualTreeHelper.GetDpi(text).DpiScaleY;
                        Console.WriteLine($"ICON GEOMETRY: dpi={VisualTreeHelper.GetDpi(text).DpiScaleY:F2}; size={size}; caption={caption}; editor={bounds}; lines={text.LineCount}");
                        Check(Math.Abs(bounds.Left - caption.Left) <= pixel && Math.Abs(bounds.Top - caption.Top) <= pixel && bounds.Right <= caption.Right + pixel && bounds.Bottom <= caption.Bottom + pixel, "Icon editor stays inside exact filename caption bounds");
                        // Watcher refresh may recreate containers before Begin;
                        // compare current geometry, not detached visual instances.
                        containers = list.Items.Cast<object>().Select(x => (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(x)).ToArray();
                        Check(containers.Select(x => x.TransformToVisual(list).TransformBounds(new Rect(x.RenderSize))).SequenceEqual(before), "editing does not change tile grid, spacing or selection bounds");
                        foreach (var neighbor in containers.Where(x => !ReferenceEquals(x, Ancestor<ListBoxItem>(label))))
                        {
                            var neighborBounds = neighbor.TransformToVisual(list).TransformBounds(new Rect(neighbor.RenderSize));
                            var overlap = Rect.Intersect(bounds, neighborBounds);
                            Check(overlap.IsEmpty || overlap.Width <= pixel || overlap.Height <= pixel, $"editor does not overlap adjacent icons: {neighborBounds}, overlap={overlap}");
                        }
                        text.CaretIndex = text.Text.Length; text.ScrollToVerticalOffset(double.MaxValue); await Drain();
                        Check(Editing(controller) && text.TextWrapping == TextWrapping.Wrap && text.LineCount > 2 && text.VerticalOffset > 0, "long wrapped Korean name scrolls inside fixed editor without cancelling");
                        text.ScrollToVerticalOffset(0); await Drain(); Check(Editing(controller) && text.VerticalOffset == 0, "name prefix is reachable by internal scrolling");
                        text.Text = "bad?.txt"; await Commit(controller); await Drain();
                        var error = text.ToolTip as ToolTip;
                        Check(Editing(controller) && error?.IsOpen == true && text.ActualHeight <= caption.Height + pixel, "Icon validation does not enlarge editor");
                        Key(text, System.Windows.Input.Key.Escape); Check(!Editing(controller) && error?.IsOpen == false && (Directory.Exists(path) || File.Exists(path)), "Icon cancel preserves source and closes error popup");
                    }
                }
            }
        }
        finally { Cancel(controller); Call(panel, "SetPanelViewMode", GlobalViewMode.Details); }
        Console.WriteLine($"PASS Icon bounds: {_checks - start} checks; actual monitor DPI, icons16/32/64, file/folder caption, neighbors/grid unchanged, multiline scroll/error/cancel.");
    }
    internal static async Task Run(DrivePanelWindow panel, string root)
    {
        _checks = 0;
        panel.Activate();
        var commands = Field<object>(panel, "_fileCommands");
        var controller = commands.GetType().GetProperty("InlineRename", Hidden)!.GetValue(commands)!;
        Check((uint)controller.GetType().GetProperty("DoubleClickMilliseconds", Hidden)!.GetValue(controller)! == GetDoubleClickTime(), "uses current Windows double-click interval");
        for (var mode = 0; mode < 2; mode++)
        {
            Call(panel, "SetPanelViewMode", mode == 0 ? GlobalViewMode.Details : GlobalViewMode.Icon);
            var original = Path.Combine(root, $"inline-{mode}.txt"); var renamed = Path.Combine(root, $"renamed-{mode}.txt");
            File.WriteAllText(original, "owned test payload"); File.WriteAllText(Path.Combine(root, $"existing-{mode}.txt"), "preserve destination");
            Call(panel, "NavigateTo", root, false); await Drain(); await Begin(panel, controller, original);
            Check(Text(controller).SelectedText == $"inline-{mode}", "file basename selected without extension");
            var menuKey = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(panel), 0, System.Windows.Input.Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            Call(Field<object>(panel, "_itemMenus"), "OnKeyDown", panel, menuKey);
            Check(!menuKey.Handled, "context-menu Enter does not open files while inline editing");
            Text(controller).Text = "bad?.txt"; await Commit(controller);
            Check(Editing(controller) && File.Exists(original), "invalid name stays editable and original intact");
            Text(controller).Text = $"existing-{mode}.txt"; await Commit(controller);
            Check(Editing(controller) && File.ReadAllText(Path.Combine(root, $"existing-{mode}.txt")) == "preserve destination" && File.Exists(original), "collision preserves both files");
            Text(controller).Text = Path.GetFileName(renamed); Key(Text(controller), System.Windows.Input.Key.Escape);
            Check(!Editing(controller) && File.Exists(original) && !File.Exists(renamed), "routed ESC cancels without rename");
            await Begin(panel, controller, original); Text(controller).Text = Path.GetFileName(renamed); Key(Text(controller), System.Windows.Input.Key.Enter);
            for (var i = 0; i < 100 && (Editing(controller) || !File.Exists(renamed)); i++) await Drain(30);
            if (!File.Exists(renamed)) Console.WriteLine($"Rename diagnostic: editing={Editing(controller)}, committing={Field<bool>(controller, "_committing")}, old={File.Exists(original)}, busy={Field<bool>(commands, "_busy")}, error=" + (Editing(controller) ? ((TextBlock)Field<object>(controller, "_adorner").GetType().GetProperty("Error", Hidden)!.GetValue(Field<object>(controller, "_adorner"))!).Text : "editor closed"));
            Check(File.Exists(renamed) && !File.Exists(original) && File.ReadAllText(renamed) == "owned test payload", "routed Enter performs real Shell rename with payload intact");
            Check(((FileSystemEntry)View(panel).SelectedItem).FullPath == renamed, "post-rename selection follows new path");
            await Begin(panel, controller, renamed); Text(controller).Text = "focus-cancel.txt"; Keyboard.Focus((TextBox)panel.FindName("SearchTextBox")); await Drain();
            Check(!Editing(controller) && File.Exists(renamed) && !File.Exists(Path.Combine(root, "focus-cancel.txt")), "focus loss cancels without implicit write");
            var folder = Directory.CreateDirectory(Path.Combine(root, $"inline-folder-{mode}")).FullName;
            Call(panel, "NavigateTo", root, false); await Drain(); await Begin(panel, controller, folder);
            Check(Editing(controller), "long single-line editor scroll does not cancel folder edit");
            Check(Text(controller).SelectedText == Path.GetFileName(folder), "folder selects full name");
            Text(controller).Text = $"renamed-folder-{mode}"; await Commit(controller);
            Check(Directory.Exists(Path.Combine(root, $"renamed-folder-{mode}")) && !Directory.Exists(folder), "real Shell folder rename in both views");
            Check(Path.TrimEndingDirectorySeparator(Field<string>(panel, "_currentPath")) == Path.TrimEndingDirectorySeparator(root), "folder rename never enters the selected folder");
            var target = Path.Combine(root, $"renamed-folder-{mode}");
            await Begin(panel, controller, target);
            File.WriteAllText(Path.Combine(root, $"watcher-{mode}.txt"), "watch"); await Drain(700);
            Check(Editing(controller), "watcher refresh does not tear down active name input");
            Cancel(controller); await Drain(700);
            Check(View(panel).Items.Cast<FileSystemEntry>().Any(item => item.Name == $"watcher-{mode}.txt"), "deferred watcher refresh resumes after cancel");
            View(panel).SelectedItem = View(panel).Items.Cast<FileSystemEntry>().Single(item => item.FullPath == target); View(panel).Focus(); Keyboard.Focus(View(panel)); Key(panel, System.Windows.Input.Key.F2);
            Check(Editing(controller), "F2 routes to the same inline controller"); Cancel(controller);
        }
        // Inject errors at the existing async rename boundary; no ACL modifications
        // or native error dialog automation on a user's drive.
        var views = new Selector[] { View(panel) };
        foreach (var code in new[] { unchecked((int)0x80070005), unchecked((int)0x80070020) })
        {
            var fail = Activator.CreateInstance(typeof(InlineRenameController), Hidden, null, new object[] { panel, (Func<bool>)(() => true),
                (Func<ItemMenuTarget, string, Task<bool>>)((_, _) => Task.FromException<bool>(new COMException("Injected access/sharing error", code))), views }, null)!;
            var path = Path.Combine(root, "renamed-1.txt"); await Begin(panel, fail, path); Text(fail).Text = "never-created.txt"; await Commit(fail);
            Check(Editing(fail) && File.Exists(path) && !File.Exists(Path.Combine(root, "never-created.txt")), "access/sharing failure keeps editor and original"); ((IDisposable)fail).Dispose();
        }
        var find = Path.Combine(root, "find-before.txt"); File.WriteAllText(find, "search fixture");
        await panel.SearchDriveAsync("find"); await Drain(); await Begin(panel, controller, find); Text(controller).Text = "find-after.txt"; await Commit(controller); await Drain(700);
        Check(View(panel).Items.Cast<FileSystemEntry>().Any(item => item.Name == "find-after.txt") && ((FileSystemEntry)View(panel).SelectedItem).Name == "find-after.txt", "search filter/order and renamed selection survive refresh");
        await Begin(panel, controller, Path.Combine(root, "find-after.txt")); Text(controller).Text = "outside-filter.txt"; await Commit(controller); await Drain(700);
        Check(View(panel).Items.Count == 0 && View(panel).SelectedItem is null && File.Exists(Path.Combine(root, "outside-filter.txt")), "renamed item outside search filter disappears without stale selection");
        Call(panel, "NavigateTo", root, false); await Drain();
        Console.WriteLine($"PASS inline rename: {_checks} checks; actual Shell file/folder rename, both views, F2/Enter/ESC/focus, invalid/collision, watcher/search; access/sharing errors injected. Physical reclick/double-click GUI reported separately.");
    }
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
}
