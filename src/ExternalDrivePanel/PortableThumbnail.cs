using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace ExternalDrivePanel;

// Per connection/panel, decoded 128px images only; never shared across reconnects.
internal sealed class PortableThumbnailCache
{
    private readonly Dictionary<string, System.Windows.Media.Imaging.BitmapSource> _images = [];
    private readonly Queue<string> _order = [];
    internal bool TryGet(string id, out System.Windows.Media.Imaging.BitmapSource? image) => _images.TryGetValue(id, out image);
    internal void Clear() { _images.Clear(); _order.Clear(); }
    internal void Add(string id, System.Windows.Media.Imaging.BitmapSource image)
    {
        if (_images.ContainsKey(id)) return;
        while (_images.Count >= 256 && _order.TryDequeue(out var old)) _images.Remove(old);
        _images[id] = image; _order.Enqueue(id);
    }
}

/// <summary>Only the current (bounded) page is realized. Unloading cancels queued requests.</summary>
public sealed class PortableThumbnail : Grid
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(nameof(Item), typeof(PortableMediaItem), typeof(PortableThumbnail), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(IPortableMediaSource), typeof(PortableThumbnail), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty PreviewEnabledProperty = DependencyProperty.Register(nameof(PreviewEnabled), typeof(bool), typeof(PortableThumbnail), new PropertyMetadata(true, Changed));
    public PortableMediaItem? Item { get => (PortableMediaItem?)GetValue(ItemProperty); set => SetValue(ItemProperty, value); }
    public IPortableMediaSource? Source { get => (IPortableMediaSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public bool PreviewEnabled { get => (bool)GetValue(PreviewEnabledProperty); set => SetValue(PreviewEnabledProperty, value); }
    private readonly Image _image = new() { Stretch = System.Windows.Media.Stretch.Uniform };
    private readonly SymbolIcon _fallback = new() { Kind = "Preview", Width = 28, Height = 28 };
    private CancellationTokenSource? _request;
    private static readonly SemaphoreSlim Slots = new(2);
    private bool _inViewport;
    private PortableThumbnailViewport? _viewport;
    private EventHandler? _renderSample;
    internal PortableThumbnailCache? Cache { get; set; }
    public double GlyphSize { set { _fallback.Width = _fallback.Height = Math.Clamp(value, 8, 256); } }
    public PortableThumbnail()
    {
        Children.Add(_fallback); Children.Add(_image);
        Loaded += (_, _) => { _viewport = (Window.GetWindow(this) as DrivePanelWindow)?.PortableViewport; _viewport?.Register(this); };
        Unloaded += (_, _) => { _viewport?.Unregister(this); _viewport = null; if (_renderSample is not null) System.Windows.Media.CompositionTarget.Rendering -= _renderSample; _renderSample = null; };
        IsVisibleChanged += (_, _) => { if (!IsVisible) SetInViewport(false); _viewport?.Invalidate(); };
        SizeChanged += (_, _) => _viewport?.Invalidate();
    }
    private static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e) { if (d is PortableThumbnail t && t.IsLoaded) { t.Load(); t._viewport?.Invalidate(); } }
    internal void SetInViewport(bool visible)
    {
        if (_inViewport == visible) return; _inViewport = visible;
        if (visible) Load(); else { _request?.Cancel(); _image.Source = null; }
    }
    private async void Load()
    {
        _request?.Cancel(); var request = _request = new(); var entered = false; _image.Source = null;
        var item = Item; var source = Source; _fallback.Kind = item?.IsFolder == true ? "Folder" : "Preview";
        if (item is null || item.IsFolder || source is null || !PreviewEnabled || !IsVisible || !_inViewport) { _request = null; request.Dispose(); return; }
        try
        {
            if (Cache?.TryGet(item.Id, out var cached) == true) { Publish(cached!, item); return; }
            // Newest-first batches can insert ahead of the viewport every ~75ms.
            // Let a visible cache miss settle briefly, then cancel it if displaced.
            // A paused enumeration still gets a thumbnail; we never await the whole list.
            if (Window.GetWindow(this) is DrivePanelWindow { PortableListIsLoading: true }) await Task.Delay(90, request.Token);
            await Slots.WaitAsync(request.Token); entered = true;
            if (!_inViewport || !PortableThumbnailViewport.InViewport(this)) return;
            var data = await source.ReadThumbnailAsync(item, request.Token);
            if (data is null || request.IsCancellationRequested || data.Length > PortableMediaPolicy.ThumbnailLimit) return;
            var decodeStarted = PortablePerformance.Timestamp();
            var bitmap = await Task.Run(() =>
            {
                using var memory = new MemoryStream(data);
                var result = new BitmapImage(); result.BeginInit(); result.CacheOption = BitmapCacheOption.OnLoad;
                result.DecodePixelWidth = result.DecodePixelHeight = 128; result.StreamSource = memory; result.EndInit(); result.Freeze(); return result;
            }, request.Token);
            PortablePerformance.Record(PortableStage.ThumbnailDecode, decodeStarted, item.PerformanceOperation);
            if (!request.IsCancellationRequested && IsLoaded && _inViewport)
            {
                Cache?.Add(item.Id, bitmap); Publish(bitmap, item);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or System.Runtime.InteropServices.COMException or NotSupportedException or ArgumentException or System.IO.FileFormatException)
        { /* No thumbnail/codec: keep the format icon; never download full media. */ }
        finally { if (entered) Slots.Release(); if (_request == request) _request = null; request.Dispose(); }
    }
    private void Publish(System.Windows.Media.Imaging.BitmapSource bitmap, PortableMediaItem item)
    {
        _image.Source = bitmap;
        if (_renderSample is not null) System.Windows.Media.CompositionTarget.Rendering -= _renderSample;
        _renderSample = (_, _) =>
        {
            System.Windows.Media.CompositionTarget.Rendering -= _renderSample; _renderSample = null;
            if (_inViewport && IsVisible && IsLoaded) PortablePerformance.MarkOnce(PortableStage.FirstThumbnailRendered, item.PerformanceStarted, item.PerformanceOperation);
        };
        System.Windows.Media.CompositionTarget.Rendering += _renderSample;
    }
}
