using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ExternalDrivePanel;

// The drag transports share selection gestures. WPF's private range anchor is not
// established when a drag source handles mouse-down, and is lost on page refresh.
internal sealed class PanelItemSelection : IDisposable
{
    private readonly Selector[] _views;
    private string? _anchor, _current;
    internal static bool IsUpdating { get; private set; }
    internal PanelItemSelection(params Selector[] views)
    {
        _views = views;
        foreach (var view in views) view.PreviewKeyDown += KeyDown;
    }
    internal static string? Identity(object? item) => item is FileSystemEntry entry ? entry.Identity : ItemMenuTarget.FromItem(item)?.Path;
    private static bool Same(string? left, string? right) => StringComparer.Ordinal.Equals(left, right);
    internal void Reset() { _anchor = _current = null; }
    internal object? PointerDown(Selector view, object item, ModifierKeys modifiers)
    {
        var selected = ItemContextMenuBuilder.SelectedItems(view);
        var previous = selected.Cast<object>().ToArray();
        if (view is DataGrid grid && grid.Columns.FirstOrDefault(column => column.Visibility == Visibility.Visible) is { } column)
        {
            grid.CurrentCell = new DataGridCellInfo(item, column);
            grid.ScrollIntoView(item, column); grid.UpdateLayout();
            if (grid.ItemContainerGenerator.ContainerFromItem(item) is DependencyObject row && Cell(row) is { } cell) Keyboard.Focus(cell);
            else Keyboard.Focus(grid);
        }
        else if (view.ItemContainerGenerator.ContainerFromItem(item) is IInputElement container) Keyboard.Focus(container);
        else Keyboard.Focus(view);
        // Focusing an unfocused DataGrid may select its current row.
        Apply(view, previous);
        var shift = (modifiers & ModifierKeys.Shift) != 0;
        var control = (modifiers & ModifierKeys.Control) != 0;
        object? deferred = null;
        if (shift) Range(view, item, control);
        else
        {
            _anchor = Identity(item);
            if (control) { if (selected.Contains(item)) selected.Remove(item); else selected.Add(item); }
            else if (selected.Contains(item)) deferred = item;
            else Apply(view, [item]);
        }
        _current = Identity(item);
        return deferred;
    }
    private static DataGridCell? Cell(DependencyObject parent)
    {
        if (parent is DataGridCell cell) return cell;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (Cell(VisualTreeHelper.GetChild(parent, i)) is { } found) return found;
        return null;
    }
    internal void PointerUp(Selector view, object item) => Apply(view, [item]);
    private void Range(Selector view, object item, bool combine)
    {
        var items = view.Items.Cast<object>().ToArray();
        var start = Array.FindIndex(items, value => Same(Identity(value), _anchor));
        if (start < 0)
        {
            start = Array.FindIndex(items, value => Same(Identity(value), _current));
            if (start < 0) start = Math.Max(0, Array.IndexOf(items, view.SelectedItem ?? item));
            _anchor = Identity(items[start]);
        }
        var end = Array.IndexOf(items, item); if (end < 0) return;
        var range = items.Skip(Math.Min(start, end)).Take(Math.Abs(end - start) + 1);
        Apply(view, combine ? ItemContextMenuBuilder.SelectedItems(view).Cast<object>().Concat(range) : range);
    }
    internal static void Apply(Selector view, IEnumerable<object> items)
    {
        var wanted = items.ToHashSet();
        var selected = ItemContextMenuBuilder.SelectedItems(view);
        var existing = selected.Cast<object>().ToHashSet();
        if (existing.SetEquals(wanted)) return;
        var updating = IsUpdating; IsUpdating = true;
        try
        {
            if (view is PanelListBox panelList) panelList.ReplaceSelection(wanted.ToArray());
            else if (view is PanelDataGrid panelGrid) panelGrid.ReplaceSelection(wanted);
            else if (wanted.Count == view.Items.Count && view is ListBox list) list.SelectAll();
            else
            {
                foreach (var item in existing) if (!wanted.Contains(item)) selected.Remove(item);
                foreach (var item in wanted) if (!existing.Contains(item)) selected.Add(item);
            }
        }
        finally { IsUpdating = updating; }
        if (!updating) view.RaiseEvent(new SelectionChangedEventArgs(Selector.SelectionChangedEvent, Array.Empty<object>(), Array.Empty<object>()));
    }
    internal bool HandleKey(Selector view, Key key, ModifierKeys modifiers)
    {
        if (view.Items.Count == 0 || (modifiers & (ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return false;
        if (key == Key.A && modifiers == ModifierKeys.Control)
        { Apply(view, view.Items.Cast<object>()); return true; }
        var items = view.Items.Cast<object>().ToArray();
        var index = Array.FindIndex(items, item => Same(Identity(item), _current));
        if (index < 0) index = Array.IndexOf(items, view.SelectedItem);
        var columns = 1;
        if (view is ListBox list && list.ItemContainerGenerator.ContainerFromIndex(Math.Max(0, index)) is FrameworkElement tile && tile.ActualWidth > 0)
            columns = Math.Max(1, (int)((list.ActualWidth - list.Padding.Left - list.Padding.Right - SystemParameters.VerticalScrollBarWidth) / tile.ActualWidth));
        var step = key switch { Key.Down => columns, Key.Up => -columns, Key.Right when view is ListBox => 1, Key.Left when view is ListBox => -1, _ => 0 };
        if (step == 0 && key is not (Key.Home or Key.End)) return false;
        var next = key == Key.Home ? 0 : key == Key.End ? items.Length - 1 : index < 0 ? 0 : Math.Clamp(index + step, 0, items.Length - 1);
        var target = items[next];
        if ((modifiers & ModifierKeys.Shift) != 0) Range(view, target, (modifiers & ModifierKeys.Control) != 0);
        else if ((modifiers & ModifierKeys.Control) == 0) { Apply(view, [target]); _anchor = Identity(target); }
        _current = Identity(target);
        if (view is ListBox box) box.ScrollIntoView(target);
        else if (view is DataGrid grid) grid.ScrollIntoView(target);
        return true;
    }
    private void KeyDown(object sender, KeyEventArgs e)
    {
        if (Window.GetWindow((Selector)sender) is DrivePanelWindow { IsInlineRenaming: true }) return;
        if (e.Handled || Keyboard.FocusedElement is TextBoxBase or PasswordBox) return;
        if (HandleKey((Selector)sender, e.Key, Keyboard.Modifiers)) e.Handled = true;
    }
    public void Dispose() { foreach (var view in _views) view.PreviewKeyDown -= KeyDown; }
}
