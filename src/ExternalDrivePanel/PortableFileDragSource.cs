using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using static ExternalDrivePanel.PortableDragNative;

namespace ExternalDrivePanel;

public sealed class PortableFileDragSource : IDisposable
{
    private readonly Selector[] _views;
    private readonly Func<bool> _canStart;
    private readonly Func<IReadOnlyList<PortableMediaItem>, PortableDragSession> _create;
    private readonly Action<string> _error;
    private Point? _anchor;
    private object? _deferred;
    private bool _dragging, _disposed;
    internal PanelItemSelection Selection { get; }
    internal PortableFileDragSource(Func<bool> canStart, Func<IReadOnlyList<PortableMediaItem>, PortableDragSession> create, Action<string> error, params Selector[] views)
    {
        _views = views; _canStart = canStart; _create = create; _error = error; Selection = new(views);
        foreach (var view in views) { view.PreviewMouseLeftButtonDown += Down; view.PreviewMouseLeftButtonUp += Up; view.PreviewMouseMove += Move; view.IsVisibleChanged += Visibility; }
    }
    private void Down(object sender, MouseButtonEventArgs e)
    {
        _anchor = null; _deferred = null;
        if (_disposed || e.ClickCount != 1 || e.OriginalSource is not DependencyObject original || (Keyboard.Modifiers & ModifierKeys.Alt) != 0) return;
        if (DragDropService.FindTarget(original).Container?.DataContext is not FileSystemEntry item) return;
        var view = (Selector)sender;
        _deferred = Selection.PointerDown(view, item, Keyboard.Modifiers); e.Handled = true;
        if (_canStart()) _anchor = e.GetPosition(view);
    }
    private void Visibility(object sender, DependencyPropertyChangedEventArgs e) { if (!_dragging) { _anchor = null; _deferred = null; } }
    private void Up(object sender, MouseButtonEventArgs e)
    {
        if (_deferred is { } item && !_dragging)
        { Selection.PointerUp((Selector)sender, item); }
        _anchor = null; _deferred = null;
        if (((Selector)sender).IsMouseCaptured) ((Selector)sender).ReleaseMouseCapture();
    }
    private void Move(object sender, MouseEventArgs e)
    {
        if (_disposed || _dragging || !_canStart() || _anchor is not { } anchor || e.LeftButton != MouseButtonState.Pressed) return;
        var view = (Selector)sender; var point = e.GetPosition(view);
        if (Math.Abs(point.X - anchor.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y - anchor.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _anchor = null; _deferred = null; e.Handled = true;
        var selected = ItemContextMenuBuilder.SelectedItems(view).Cast<object>().OfType<FileSystemEntry>().Select(i => i.PortableItem).OfType<PortableMediaItem>().ToArray();
        if (selected.Length == 0 || selected.Any(i => i.IsFolder)) { _error(Localization.T("사진·동영상 파일만 드래그할 수 있습니다. 폴더는 전체 백업을 사용해주세요.")); return; }
        _dragging = true; if (view.IsMouseCaptured) view.ReleaseMouseCapture(); PortableDragSession? session = null;
        try
        {
            session = _create(selected); var data = new PortableVirtualDataObject(session);
            var hr = DoDragDrop(data, new CopyDropSource(session), 1, out var effect);
            session.DragEnded(hr == 0x40100 && effect == 1);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            GC.KeepAlive(data);
        }
        catch (Exception error) { session?.Cancel(); session?.DragEnded(false); _error(PortableMediaPolicy.AccessError(error)); }
        finally { _dragging = false; }
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class CopyDropSource(PortableDragSession session) : IDropSource
    {
        public int QueryContinueDrag(bool escape, uint keys)
        {
            if (escape || session.Cancelled) return 0x40101;
            if ((keys & 1) == 0) { session.CommitDrop(); return 0x40100; }
            return 0;
        }
        public int GiveFeedback(uint effect) => 0x40102;
    }
    public void Dispose()
    {
        _disposed = true;
        Selection.Dispose();
        foreach (var view in _views) if (view.IsMouseCaptured) view.ReleaseMouseCapture();
        foreach (var view in _views) { view.PreviewMouseLeftButtonDown -= Down; view.PreviewMouseLeftButtonUp -= Up; view.PreviewMouseMove -= Move; view.IsVisibleChanged -= Visibility; }
    }
}
