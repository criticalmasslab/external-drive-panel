using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ExternalDrivePanel;

// Only filesystem panels construct this controller. Labels in the shared phone
// templates remain ordinary read-only TextBlocks.
public sealed class InlineRenameController : IDisposable
{
    internal static readonly DependencyProperty IsNameLabelProperty = DependencyProperty.RegisterAttached(
        "IsNameLabel", typeof(bool), typeof(InlineRenameController), new PropertyMetadata(false));
    public static bool GetIsNameLabel(DependencyObject value) => (bool)value.GetValue(IsNameLabelProperty);
    public static void SetIsNameLabel(DependencyObject value, bool enabled) => value.SetValue(IsNameLabelProperty, enabled);
    private readonly Window _owner;
    private readonly Selector[] _views;
    private readonly Func<bool> _available;
    private readonly Func<ItemMenuTarget, string, Task<bool>> _rename;
    private readonly DispatcherTimer _delay;
    private Candidate? _pressed, _pending;
    private EditAdorner? _adorner;
    private AdornerLayer? _layer;
    private Selector? _editingView;
    private TextBlock? _label;
    private ItemMenuTarget? _target;
    private bool _committing, _disposed;
    private sealed record Candidate(Selector View, object Item, TextBlock Label, Point Start);
    internal bool IsEditing => _adorner is not null;
    internal TextBox? Editor => _adorner?.Editor;
    internal uint DoubleClickMilliseconds => GetDoubleClickTime();

    internal InlineRenameController(Window owner, Func<bool> available, Func<ItemMenuTarget, string, Task<bool>> rename, params Selector[] views)
    {
        _owner = owner; _available = available; _rename = rename; _views = views;
        _delay = new DispatcherTimer(DispatcherPriority.Input, owner.Dispatcher);
        _delay.Tick += DelayElapsed;
        owner.AddHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler(Down), true);
        owner.AddHandler(UIElement.PreviewMouseUpEvent, new MouseButtonEventHandler(Up), true);
        owner.AddHandler(UIElement.PreviewMouseMoveEvent, new MouseEventHandler(Move), true);
        owner.PreviewKeyDown += KeyDown; owner.Deactivated += Deactivated;
        foreach (var view in views)
        {
            view.SelectionChanged += SelectionChanged; view.IsVisibleChanged += VisibilityChanged;
            view.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Scrolled), true);
        }
    }
    private static TextBlock? NameLabel(DependencyObject? source)
    {
        for (var node = source; node is not null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is TextBlock text && GetIsNameLabel(text)) return text;
        return null;
    }
    private static bool Mutable(ItemMenuTarget? item) => item is not null
        && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(item.Path)) is not null
        && (item.IsDirectory ? Directory.Exists(item.Path) : File.Exists(item.Path));
    private bool Valid(Candidate value) => !_disposed && _available() && value.View.IsVisible && value.Label.IsLoaded
        && ItemContextMenuBuilder.SelectedItems(value.View).Count == 1
        && ReferenceEquals(value.View.SelectedItem, value.Item) && Mutable(ItemMenuTarget.FromItem(value.Item));
    private void Down(object sender, MouseButtonEventArgs e)
    {
        CancelPending();
        if (IsEditing)
        {
            if (_adorner!.IsMouseOver) return;
            Cancel();
        }
        if (e.ChangedButton != MouseButton.Left || e.ClickCount != 1 || Keyboard.Modifiers != ModifierKeys.None || !_available()) return;
        var label = NameLabel(e.OriginalSource as DependencyObject); if (label is null) return;
        if (label.GetPositionFromPoint(e.GetPosition(label), false) is null) return;
        var item = DragDropService.FindTarget(label).Container?.DataContext;
        var view = _views.FirstOrDefault(view => view.IsVisible && item is not null && view.Items.Contains(item));
        if (view is null || item is null) return;
        var candidate = new Candidate(view, item, label, e.GetPosition(view));
        if (Valid(candidate)) _pressed = candidate;
    }
    private void Up(object sender, MouseButtonEventArgs e)
    {
        var candidate = _pressed; _pressed = null;
        if (candidate is null || e.ChangedButton != MouseButton.Left || Keyboard.Modifiers != ModifierKeys.None
            || !ReferenceEquals(NameLabel(e.OriginalSource as DependencyObject), candidate.Label) || !Valid(candidate)) return;
        _pending = candidate;
        // Wait for the complete OS double-click interval after release. A second
        // down, any keyboard action or a drag cancels this pending rename.
        _delay.Interval = TimeSpan.FromMilliseconds(Math.Max(1, GetDoubleClickTime())); _delay.Start();
    }
    private void Move(object sender, MouseEventArgs e)
    {
        if (_pressed is not { } candidate) return;
        var point = e.GetPosition(candidate.View);
        if (Math.Abs(point.X - candidate.Start.X) >= SystemParameters.MinimumHorizontalDragDistance
            || Math.Abs(point.Y - candidate.Start.Y) >= SystemParameters.MinimumVerticalDragDistance) CancelPending();
    }
    private void DelayElapsed(object? sender, EventArgs e)
    {
        _delay.Stop(); var candidate = _pending; _pending = null;
        if (candidate is not null && Keyboard.Modifiers == ModifierKeys.None && Mouse.LeftButton == MouseButtonState.Released && Valid(candidate))
            Begin(candidate.View, candidate.Item, candidate.Label);
    }
    internal bool BeginSelection(IReadOnlyList<ItemMenuTarget> targets)
    {
        if (targets.Count != 1 || !_available()) return false;
        var view = _views.FirstOrDefault(view => view.IsVisible && ItemContextMenuBuilder.SelectedTargets(view)
            .Any(item => string.Equals(item.Path, targets[0].Path, StringComparison.OrdinalIgnoreCase)));
        var item = view?.Items.Cast<object>().FirstOrDefault(item => ItemMenuTarget.FromItem(item) is { } target
            && string.Equals(target.Path, targets[0].Path, StringComparison.OrdinalIgnoreCase));
        if (view is null || item is null) return false;
        if (view is DataGrid grid)
        {
            grid.CurrentCell = new DataGridCellInfo(item, grid.Columns[0]);
            grid.ScrollIntoView(item, grid.Columns[0]);
        }
        else ((ListBox)view).ScrollIntoView(item);
        view.UpdateLayout();
        var container = view.ItemContainerGenerator.ContainerFromItem(item) as DependencyObject;
        var label = container is null ? null : FindLabel(container);
        return label is not null && Begin(view, item, label);
    }
    private static TextBlock? FindLabel(DependencyObject parent)
    {
        if (parent is TextBlock text && GetIsNameLabel(text)) return text;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindLabel(VisualTreeHelper.GetChild(parent, i)) is { } found) return found;
        return null;
    }
    private bool Begin(Selector view, object item, TextBlock label)
    {
        CancelPending(); if (_committing || !_available() || !Mutable(ItemMenuTarget.FromItem(item))) return false;
        Cancel(); var target = ItemMenuTarget.FromItem(item)!;
        var layer = AdornerLayer.GetAdornerLayer(label); if (layer is null) return false;
        _editingView = view; _label = label; _target = target; _layer = layer;
        var initial = Path.GetFileName(Path.TrimEndingDirectorySeparator(target.Path));
        _adorner = new EditAdorner(label, initial, view is DataGrid); layer.Add(_adorner);
        label.Unloaded += LabelUnloaded;
        _adorner.Editor.AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler(EditorKeyDown), true);
        _adorner.Editor.LostKeyboardFocus += EditorLostFocus;
        _adorner.Editor.Focus(); Keyboard.Focus(_adorner.Editor);
        _adorner.Editor.Select(0, !target.IsDirectory && Path.GetExtension(initial).Length > 0 ? Path.GetFileNameWithoutExtension(initial).Length : initial.Length);
        return true;
    }
    private async void EditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await CommitAsync(); }
        else if (e.Key == Key.Escape) { e.Handled = true; Cancel(true); }
    }
    internal async Task CommitAsync()
    {
        if (_committing || _adorner is not { } edit || _target is not { } target) return;
        _committing = true; edit.Editor.IsReadOnly = true;
        try
        {
            if (await _rename(target, edit.Editor.Text)) Cancel(true);
            else if (ReferenceEquals(_adorner, edit)) edit.ShowError(Localization.T("이름 변경이 취소되었습니다."));
        }
        catch (Exception error)
        {
            if (ReferenceEquals(_adorner, edit)) edit.ShowError(error.Message);
        }
        finally
        {
            _committing = false;
            if (ReferenceEquals(_adorner, edit)) { edit.Editor.IsReadOnly = false; edit.Editor.Focus(); }
        }
    }
    private void EditorLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    { if (!_committing) Cancel(); } // The existing rename prompt requires explicit confirmation: never write implicitly.
    private void LabelUnloaded(object sender, RoutedEventArgs e) => Cancel();
    private async void KeyDown(object sender, KeyEventArgs e)
    {
        CancelPending();
        if (!IsEditing) return;
        if (e.Key == Key.Enter) { e.Handled = true; await CommitAsync(); }
        else if (e.Key == Key.Escape) { e.Handled = true; Cancel(true); }
    }
    private void Deactivated(object? sender, EventArgs e) { CancelPending(); if (!_committing) Cancel(); }
    private void Scrolled(object sender, ScrollChangedEventArgs e)
    {
        // A long single-line name scrolls inside its own TextBox. Only scrolling
        // the item view should end editing, not moving the editor's caret.
        if (e.OriginalSource is DependencyObject source && _adorner?.Editor.IsAncestorOf(source) == true) return;
        if (e.VerticalChange != 0 || e.HorizontalChange != 0) { CancelPending(); if (!_committing) Cancel(); }
    }
    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) { if (!(bool)e.NewValue) Cancel(); }
    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PanelItemSelection.IsUpdating) return;
        _owner.Dispatcher.BeginInvoke(new Action(() =>
        { if (_pending is { } value && !Valid(value)) CancelPending(); if (IsEditing && !_committing && _editingView?.SelectedItem is { } selected && !string.Equals(ItemMenuTarget.FromItem(selected)?.Path, _target?.Path, StringComparison.OrdinalIgnoreCase)) Cancel(); }), DispatcherPriority.Background);
    }
    private void CancelPending() { _delay.Stop(); _pressed = _pending = null; }
    internal void Cancel(bool focusView = false)
    {
        CancelPending(); var edit = _adorner; var view = _editingView;
        _adorner = null; _editingView = null; _target = null;
        if (_label is not null) _label.Unloaded -= LabelUnloaded;
        _label = null;
        if (edit is not null)
        {
            edit.CloseError();
            edit.Editor.RemoveHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler(EditorKeyDown)); edit.Editor.LostKeyboardFocus -= EditorLostFocus; _layer?.Remove(edit);
        }
        _layer = null;
        if (focusView && view?.IsVisible == true) Keyboard.Focus(view);
    }
    public void Dispose()
    {
        _disposed = true; Cancel(); _delay.Tick -= DelayElapsed;
        _owner.RemoveHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler(Down));
        _owner.RemoveHandler(UIElement.PreviewMouseUpEvent, new MouseButtonEventHandler(Up));
        _owner.RemoveHandler(UIElement.PreviewMouseMoveEvent, new MouseEventHandler(Move));
        _owner.PreviewKeyDown -= KeyDown; _owner.Deactivated -= Deactivated;
        foreach (var view in _views)
        {
            view.SelectionChanged -= SelectionChanged; view.IsVisibleChanged -= VisibilityChanged;
            view.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Scrolled));
        }
    }
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    private sealed class EditAdorner : Adorner
    {
        private readonly StackPanel _surface;
        private readonly TextBlock _nameLabel;
        private readonly bool _details;
        private readonly ToolTip _errorTip;
        internal TextBox Editor { get; }
        internal TextBlock Error { get; } = new() { Foreground = Brushes.Firebrick, Background = Brushes.White, TextWrapping = TextWrapping.Wrap, FontSize = 11 };
        internal EditAdorner(TextBlock label, string initial, bool details) : base(Target(label, details))
        {
            _nameLabel = label; _details = details && AdornedElement is DataGridCell;
            _surface = new StackPanel();
            Editor = new TextBox { Text = initial, FontSize = label.FontSize, Padding = new Thickness(2), Background = Brushes.White, Foreground = Brushes.Black,
                MinHeight = 22, TextWrapping = label.TextWrapping, AcceptsReturn = false };
            System.Windows.Automation.AutomationProperties.SetName(Editor, Localization.T("이름 바꾸기"));
            _surface.Children.Add(Editor);
            ClipToBounds = true; UseLayoutRounding = true; SnapsToDevicePixels = true;
            Editor.MinHeight = 0; Editor.MinWidth = 0; Editor.Padding = new Thickness(0); Editor.Margin = new Thickness(0);
            if (_details)
            {
                // Adorn the cell, not the vertically centered glyph-sized label.
                // Padding/min-height/theme scrollbars must not enlarge the line.
                Editor.TextWrapping = TextWrapping.NoWrap; Editor.VerticalContentAlignment = VerticalAlignment.Center;
                Editor.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden; Editor.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            }
            else
            {
                // The caption already reserves two lines in the unchanged tile.
                // Wrap and scroll within that slot, never measure an unbounded
                // editor (or validation text) into the neighboring icon rows.
                Editor.TextWrapping = TextWrapping.Wrap; Editor.TextAlignment = label.TextAlignment;
                Editor.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                Editor.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            }
            _errorTip = new ToolTip { Content = Error, PlacementTarget = Editor, Placement = PlacementMode.Top, StaysOpen = true, MaxWidth = 360 };
            AddVisualChild(_surface); AddLogicalChild(_surface);
        }
        private static UIElement Target(TextBlock label, bool details)
        {
            if (details)
                for (var node = VisualTreeHelper.GetParent(label); node is not null; node = VisualTreeHelper.GetParent(node))
                    if (node is DataGridCell cell) return cell;
            return label;
        }
        private Rect NameBounds()
        {
            if (!_details) return new Rect(new Point(), _nameLabel.RenderSize);
            var cell = (DataGridCell)AdornedElement;
            var point = _nameLabel.TransformToAncestor(cell).Transform(new Point());
            var right = Math.Max(point.X, cell.RenderSize.Width - cell.Padding.Right - cell.BorderThickness.Right);
            if (VisualTreeHelper.GetParent(_nameLabel) is FrameworkElement area)
                right = Math.Min(right, area.TransformToAncestor(cell).TransformBounds(new Rect(area.RenderSize)).Right - _nameLabel.Margin.Right);
            var bottom = Math.Max(point.Y, cell.RenderSize.Height - cell.Padding.Bottom - cell.BorderThickness.Bottom);
            return new Rect(point, new Size(Math.Max(1, right - point.X), Math.Max(1, Math.Min(_nameLabel.RenderSize.Height, bottom - point.Y))));
        }
        internal void ShowError(string message)
        {
            Error.Text = message;
            Editor.ToolTip = _errorTip; _errorTip.IsOpen = true;
        }
        internal void CloseError() => _errorTip.IsOpen = false;
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _surface;
        protected override Size MeasureOverride(Size constraint)
        {
            var bounds = NameBounds(); Editor.Height = Editor.MaxHeight = bounds.Height;
            Editor.Width = Editor.MaxWidth = bounds.Width;
            _surface.Measure(bounds.Size); return AdornedElement.RenderSize;
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            _surface.Arrange(NameBounds()); return finalSize;
        }
    }
}
