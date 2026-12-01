using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ExternalDrivePanel;
using System.Windows.Interop;

internal static class Program
{
    [STAThread] private static int Main(string[] args)
    {
        Logic();
        if (args.Contains("--logic-only")) return 0;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; var result = 0;
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try { Icons(); await Native(); }
            catch (Exception ex) { Console.Error.WriteLine(ex); result = 1; }
            finally { app.Shutdown(); }
        }));
        app.Run(); return result;
    }
    private static void Logic()
    {
        LayoutRect group = new(0, 0, 300, 300);
        OcclusionWindow panel = new(1, group, true);
        LayoutRect[] screens = [new(-2000, -2000, 4000, 4000)];
        bool Accessible(params OcclusionWindow[] windows) => PanelOcclusionPolicy.HasAccessibleEdge(group, windows, screens);
        Require(Accessible(panel), "uncovered panel has an accessible edge");
        Require(!Accessible(new(2, group, false), panel), "fully covered panel needs button");
        Require(Accessible(panel, new(2, group, false)), "windows behind panel do not occlude it");
        Require(!Accessible(new(2, new(0, 0, 259, 300), false), panel), "41px strip is insufficient");
        Require(Accessible(new(2, new(0, 0, 258, 300), false), panel), "42px strip is sufficient");
        Require(!Accessible(new(2, new(0, 83, 300, 217), false), new(3, new(42, 0, 258, 83), false), panel), "42x83 corner is too short");
        Require(!Accessible(new(2, new(0, 0, 150, 300), false), new(3, new(150, 0, 150, 300), false), panel), "multiple covering windows combine");
        Require(PanelOcclusionPolicy.HasAccessibleEdge(new(0, 0, 100, 85), [new(2, new(42, 0, 58, 85), false),
            new(1, new(0, 0, 100, 42), true), new(3, new(0, 42, 100, 43), true)], screens), "adjoining panels form one 85px accessible strip");
        Require(!PanelOcclusionPolicy.HasAccessibleEdge(new(-299, 0, 300, 300), [new(1, new(-299, 0, 300, 300), true)], [new(0, 0, 1000, 1000)]), "offscreen pixels do not count");
        var delay = new RevealButtonDelay();
        Require(!delay.Update(true, TimeSpan.Zero) && !delay.Update(true, TimeSpan.FromMilliseconds(499))
            && delay.Update(true, TimeSpan.FromMilliseconds(500)), "500ms continuous occlusion delay");
        Require(!delay.Update(false, TimeSpan.FromSeconds(1)) && !delay.Update(true, TimeSpan.FromSeconds(2)), "uncovering resets delay");
        Console.WriteLine("PASS occlusion geometry: z-order, combined windows, edge thresholds, corner length, panel seams, offscreen and delay.");
    }
    private static void Icons()
    {
        var settings = new GlobalViewSettings(); var bar = new TopBarWindow(settings);
        var stateIcon = (SymbolIcon)bar.FindName("PreviewIcon");
        Require(!stateIcon.IsColorized, "preview off starts outlined");
        settings.TogglePreviews(); Require(stateIcon.IsColorized, "preview enabled uses color");
        settings.TogglePreviews(); Require(!stateIcon.IsColorized, "preview disabled restores outline");
        bar.Close();
        var icon = new SymbolIcon { Kind = "Preview", IsColorized = true, Width = 130, Height = 130, Foreground = Brushes.White };
        icon.Measure(new Size(130, 130)); icon.Arrange(new Rect(0, 0, 130, 130)); icon.UpdateLayout();
        var bitmap = new RenderTargetBitmap(130, 130, 96, 96, PixelFormats.Pbgra32); bitmap.Render(icon);
        var bytes = new byte[130 * 130 * 4]; bitmap.CopyPixels(bytes, 130 * 4, 0);
        bool Pixel(int x, int y, Color color) { var i = (y * 130 + x) * 4; return bytes[i] == color.B && bytes[i + 1] == color.G && bytes[i + 2] == color.R && bytes[i + 3] == 255; }
        Require(Pixel(30, 30, Colors.SkyBlue) && Pixel(85, 40, Colors.DarkOrange) && Pixel(50, 95, Colors.ForestGreen), "rendered sky, sun and mountains use requested solid colors");
        Require(Pixel(17, 30, Colors.SkyBlue) && Pixel(17, 95, Colors.ForestGreen), "color fills retain the former outer stroke footprint");
        Require(!Enumerable.Range(0, 130 * 130).Any(pixel => bytes[pixel * 4] == 255 && bytes[pixel * 4 + 1] == 255
            && bytes[pixel * 4 + 2] == 255 && bytes[pixel * 4 + 3] != 0), "active preview has no white outline pixels");
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = System.IO.File.Create(System.IO.Path.Combine(AppContext.BaseDirectory, "preview-colored.png")); png.Save(output);
        Console.WriteLine("PASS preview: toggle propagation and rendered sky-blue/orange/green pixels.");
    }
    private static async Task Native()
    {
        var monitor = new MonitorService().GetMonitors().First();
        var bounds = new LayoutRect(monitor.Left + 100, monitor.Top + 100, 300, 220);
        var panel = Fixture("Panel fixture"); var cover = Fixture("Cover fixture");
        PanelRevealService? service = null;
        Window? transparentOverlay = null;
        try
        {
            Place(panel, bounds); Place(cover, bounds); cover.Activate();
            // The first WPF render may apply DIP dimensions after Show(). Test
            // native occlusion thresholds only after the fixture HWNDs settle.
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Place(panel, bounds); Place(cover, bounds);
            var reveals = 0;
            service = new PanelRevealService(() => [panel], () => bounds, () =>
            { reveals++; cover.Hide(); panel.Topmost = false; PanelActivation.Raise(panel, [panel]); }, ownForeground: () => false);
            service.Check(); Require(!service.IsButtonVisible, "no instant flash before delay");
            await Task.Delay(1000); service.Check();
            Require(service.IsButtonVisible, "native covering window triggers helper");
            var helper = Application.Current.Windows.OfType<PanelRevealWindow>().Single();
            var button = (Button)helper.Content; button.ApplyTemplate();
            var hover = button.Template.Triggers.OfType<Trigger>().Single(trigger => trigger.Property == UIElement.IsMouseOverProperty);
            var setter = hover.Setters.OfType<Setter>().Single();
            Require(setter.Property == UIElement.RenderTransformProperty && setter.TargetName == "IconPresenter"
                && setter.Value is ScaleTransform { ScaleX: 1.2, ScaleY: 1.2 }, "hover enlarges the icon by twenty percent, without theme hover chrome");
            var presenter = (ContentPresenter)button.Template.FindName("IconPresenter", button);
            var restingSize = button.RenderSize;
            var normalSnapshot = SaveHelper(helper, "reveal-normal.png");
            presenter.RenderTransform = (ScaleTransform)setter.Value;
            helper.UpdateLayout();
            var hoverSnapshot = SaveHelper(helper, "reveal-hover.png");
            SaveHoverComparison(normalSnapshot, hoverSnapshot);
            Require(button.RenderSize == restingSize && button.FocusVisualStyle is null, "hover enlargement keeps button layout and hit target unchanged");
            presenter.ClearValue(UIElement.RenderTransformProperty);
            Require(helper.Topmost && !helper.ShowInTaskbar && !helper.ShowActivated && cover.IsActive, "helper stays accessible without stealing focus");
            GetWindowRect(new WindowInteropHelper(helper).Handle, out var rect);
            Require(rect.Right <= monitor.Right - 12 && rect.Bottom <= monitor.Bottom - 12 && rect.Right - rect.Left == 44, "helper is above taskbar inside work area");
            var geometryOnRaise = 0;
            var revealSource = HwndSource.FromHwnd(new WindowInteropHelper(helper).Handle);
            IntPtr ObserveRaise(IntPtr hwnd, int message, IntPtr wp, IntPtr lp, ref bool handled)
            {
                if (message == 0x46 && (Marshal.PtrToStructure<WindowPosition>(lp).Flags & 3) != 3) geometryOnRaise++;
                return IntPtr.Zero;
            }
            revealSource.AddHook(ObserveRaise);
            var blocker = Fixture("Later topmost window fixture");
            try
            {
                Place(blocker, new(rect.Left - 10, rect.Top - 10, 64, 64)); blocker.Activate();
                var helperHandle = new WindowInteropHelper(helper).Handle;
                var blockerHandle = new WindowInteropHelper(blocker).Handle;
                Require(Above(blockerHandle, helperHandle), "later topmost window actually covers existing helper");
                var foreground = GetForegroundWindow();
                service.Check();
                Require(Above(helperHandle, blockerHandle), "existing visible helper recovers above later topmost window");
                Require(GetForegroundWindow() == foreground, "z-order recovery keeps foreground focus");
                helper.Topmost = false;
                service.Check();
                Require(helper.Topmost && Above(helperHandle, blockerHandle), "helper recovers lost topmost state");
                Require(GetForegroundWindow() == foreground, "topmost state repair also keeps foreground focus");
                GetWindowRect(helperHandle, out var restored);
                Require(restored.Left == rect.Left && restored.Top == rect.Top && restored.Right == rect.Right && restored.Bottom == rect.Bottom,
                    "topmost repair keeps helper position and 44px size");
            }
            finally { blocker.Close(); revealSource.RemoveHook(ObserveRaise); }
            Require(geometryOnRaise == 0, "Z-order-only repair preserves NOMOVE/NOSIZE before first ContentRendered");
            // Closing the covering HWND can restore WPF's owner/topmost order once.
            // Finish that transition before measuring repeated unchanged polling.
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            service.Check();
            transparentOverlay = new Window { Title = "Click-through layered fixture", WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent,
                ShowActivated = false, ShowInTaskbar = false, Topmost = true, Width = 64, Height = 64 };
            transparentOverlay.Show();
            var overlayHandle = new WindowInteropHelper(transparentOverlay).Handle;
            SetWindowLongPtrW(overlayHandle, -20, new nint(GetWindowLongPtrW(overlayHandle, -20).ToInt64() | 0x20));
            Place(transparentOverlay, new(rect.Left - 10, rect.Top - 10, 64, 64));
            var positionChanges = 0;
            IntPtr CountPositionChanges(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
            { if (message == 0x47) positionChanges++; return IntPtr.Zero; }
            var helperSource = HwndSource.FromHwnd(new WindowInteropHelper(helper).Handle);
            helperSource.AddHook(CountPositionChanges);
            try { for (var check = 0; check < 3; check++) service.Check(); }
            finally { helperSource.RemoveHook(CountPositionChanges); }
            Require(positionChanges == 0, "uncovered helper does not repeatedly reorder or resize on timer checks");
            ((Button)helper.Content).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(reveals == 1 && !service.IsButtonVisible && !panel.Topmost, "click raises panels and hides helper, not permanent topmost panels");
            service.Check(); Require(!service.IsButtonVisible, "uncovered panel keeps helper hidden");
            panel.Topmost = true; cover.Show(); Place(cover, bounds with { Width = 259 });
            await Task.Delay(900); service.Check();
            Require(service.IsButtonVisible, "native 41px edge still needs helper");
            Place(cover, bounds with { Width = 258 });
            Place(transparentOverlay, bounds);
            await Task.Delay(80); service.Check();
            Require(!service.IsButtonVisible, "native 42px edge hides helper");
            Console.WriteLine("PASS native: occlusion detection, delayed topmost/no-focus helper, placement, reveal click, click-through layered overlays.");
        }
        finally { transparentOverlay?.Close(); service?.Dispose(); cover.Close(); panel.Close(); }
    }
    private static Window Fixture(string title)
    {
        var window = new Window { Title = title, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Width = 300, Height = 220, Topmost = true, Background = Brushes.SlateGray };
        window.Show(); return window;
    }
    private static BitmapSource SaveHelper(Window window, string fileName)
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        var bitmap = new RenderTargetBitmap((int)Math.Round(window.ActualWidth * dpi.DpiScaleX), (int)Math.Round(window.ActualHeight * dpi.DpiScaleY),
            96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = System.IO.File.Create(System.IO.Path.Combine(AppContext.BaseDirectory, fileName)); png.Save(output);
        return bitmap;
    }
    private static void SaveHoverComparison(BitmapSource normal, BitmapSource hover)
    {
        // Two-times magnification of the real 44px WPF renders for visual review.
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            draw.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(0, 0, 244, 128));
            void Label(string text, double x) => draw.DrawText(new FormattedText(text,
                System.Globalization.CultureInfo.GetCultureInfo("ko-KR"), FlowDirection.LeftToRight,
                new Typeface("Malgun Gothic"), 12, Brushes.Black, 1), new Point(x, 6));
            Label("기본", 12); Label("호버 +20%", 132);
            draw.DrawImage(normal, new Rect(12, 28, 88, 88));
            draw.DrawImage(hover, new Rect(132, 28, 88, 88));
        }
        var bitmap = new RenderTargetBitmap(244, 128, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = System.IO.File.Create(System.IO.Path.Combine(AppContext.BaseDirectory, "reveal-comparison.png")); png.Save(output);
    }
    private static void Place(Window window, LayoutRect bounds) => SetWindowPos(new WindowInteropHelper(window).Handle, new nint(-1), (int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height, 0x10);
    private static void Require(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static bool Above(nint first, nint second)
    {
        var current = GetWindow(second, 3);
        for (var i = 0; current != 0 && i < 1024; i++, current = GetWindow(current, 3))
            if (current == first) return true;
        return false;
    }
    [DllImport("user32.dll")] private static extern nint GetWindow(nint handle, uint relation);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint handle, int index);
    [DllImport("user32.dll")] private static extern nint SetWindowLongPtrW(nint handle, int index, nint value);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct WindowPosition { public nint Window, After; public int X, Y, Width, Height; public uint Flags; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint handle, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint handle, nint after, int x, int y, int width, int height, uint flags);
}
