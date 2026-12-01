using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ExternalDrivePanel;

/// <summary>One coalesced viewport calculation per panel, not a scroll handler or timer per icon.</summary>
internal sealed class PortableThumbnailViewport : IDisposable
{
    private readonly DrivePanelWindow _owner;
    private readonly HashSet<PortableThumbnail> _details = [];
    private HashSet<PortableThumbnail> _active = [];
    private bool _queued, _disposed;
    public PortableThumbnailViewport(DrivePanelWindow owner)
    {
        _owner = owner;
        owner.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Scrolled), true);
        owner.SizeChanged += Sized;
    }
    internal void Register(PortableThumbnail thumbnail)
    { if (Parent<DataGrid>(thumbnail) is not null) _details.Add(thumbnail); Invalidate(); }
    internal void Unregister(PortableThumbnail thumbnail)
    { _details.Remove(thumbnail); _active.Remove(thumbnail); thumbnail.SetInViewport(false); }
    internal void Invalidate()
    {
        if (_queued || _disposed) return; _queued = true;
        _owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { _queued = false; if (!_disposed) Update(); }));
    }
    private void Scrolled(object sender, ScrollChangedEventArgs e) { if (e.VerticalChange != 0 || e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) Invalidate(); }
    private void Sized(object sender, SizeChangedEventArgs e) => Invalidate();
    private void Update()
    {
        var next = new HashSet<PortableThumbnail>();
        var icons = (ListBox)_owner.FindName("IconItemsList");
        if (icons.IsVisible && Find<ScrollViewer>(icons) is { } scroll && Find<WrapPanel>(icons) is { } wrap)
        {
            var width = (double)_owner.Resources["IconTileWidth"]; var height = (double)_owner.Resources["IconTileHeight"];
            var columns = Math.Max(1, (int)(wrap.ActualWidth / Math.Max(1, width)));
            var start = Math.Max(0, ((int)(scroll.VerticalOffset / height) - 1) * columns);
            var end = Math.Min(icons.Items.Count, ((int)Math.Ceiling((scroll.VerticalOffset + scroll.ViewportHeight) / height) + 1) * columns);
            for (var i = start; i < end; i++)
                if (icons.ItemContainerGenerator.ContainerFromIndex(i) is DependencyObject container && Find<PortableThumbnail>(container) is { } thumbnail && InViewport(thumbnail)) next.Add(thumbnail);
        }
        else foreach (var thumbnail in _details) if (InViewport(thumbnail)) next.Add(thumbnail);
        foreach (var old in _active) if (!next.Contains(old)) old.SetInViewport(false);
        foreach (var current in next) current.SetInViewport(true);
        _active = next;
    }
    internal static bool InViewport(FrameworkElement element)
    {
        if (!element.IsLoaded || !element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
        if (Parent<ScrollContentPresenter>(element) is not { } viewport) return false;
        try { var rect = element.TransformToAncestor(viewport).TransformBounds(new Rect(element.RenderSize)); rect.Intersect(new Rect(viewport.RenderSize)); return !rect.IsEmpty && rect.Width > 1 && rect.Height > 1; }
        catch (InvalidOperationException) { return false; }
    }
    private static T? Parent<T>(DependencyObject element) where T : DependencyObject
    { for (var p = VisualTreeHelper.GetParent(element); p is not null; p = VisualTreeHelper.GetParent(p)) if (p is T t) return t; return null; }
    private static T? Find<T>(DependencyObject parent) where T : DependencyObject
    { for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) { var child = VisualTreeHelper.GetChild(parent, i); if (child is T t) return t; if (Find<T>(child) is { } nested) return nested; } return null; }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true; foreach (var item in _active) item.SetInViewport(false); _active.Clear(); _details.Clear();
        _owner.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Scrolled)); _owner.SizeChanged -= Sized;
    }
}
