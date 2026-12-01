using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ExternalDrivePanel;

/// <summary>One initial enumeration, then debounced WPD PnP events. No permanent photo/device polling.</summary>
public sealed class PortableDeviceMonitor : IDisposable
{
    private readonly IPortableMediaSource _source;
    private readonly HwndSource _window;
    private readonly DispatcherTimer _debounce;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly IntPtr _registration;
    private bool _refreshing, _again, _disposed;
    private long _revision;
    public IReadOnlyList<PortableDeviceInfo> Devices { get; private set; } = [];
    public event EventHandler? Changed;
    public event Action<string>? Removed;
    public string? LastError { get; private set; }
    public PortableDeviceMonitor(Window owner, IPortableMediaSource source)
    {
        _source = source;
        _window = HwndSource.FromHwnd(new WindowInteropHelper(owner).EnsureHandle())!;
        _window.AddHook(Hook);
        var filter = new DeviceInterface { Size = Marshal.SizeOf<DeviceInterface>(), DeviceType = 5, ClassGuid = new("6AC27878-A6FA-4155-BA85-F98F491D4F33") };
        _registration = RegisterDeviceNotification(new WindowInteropHelper(owner).Handle, ref filter, 0);
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Refresh(); };
        Refresh();
    }
    private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_disposed || message != 0x219) return IntPtr.Zero;
        if (wParam.ToInt64() == 0x8004 && lParam != IntPtr.Zero && Marshal.ReadInt32(lParam, 4) == 5)
        {
            var id = Marshal.PtrToStringUni(lParam + 28);
            if (id is not null) OnDeviceChange(id);
        }
        else if (wParam.ToInt64() is 0x8000 or 7) OnDeviceChange(null);
        return IntPtr.Zero;
    }
    private void OnDeviceChange(string? removed)
    {
        _revision++; PortablePerformance.Lifecycle(removed is null ? "usb.change" : "usb.remove");
        if (removed is not null)
        {
            Devices = Devices.Where(device => !device.Id.Equals(removed, StringComparison.OrdinalIgnoreCase)).ToArray();
            Removed?.Invoke(removed);
        }
        _debounce.Stop(); _debounce.Start();
    }
    public async void Refresh()
    {
        if (_disposed) return;
        if (_refreshing) { _again = true; return; }
        _refreshing = true;
        var revision = _revision;
        try
        {
            var devices = await _source.GetDevicesAsync(_lifetime.Token);
            if (_disposed) return;
            if (revision != _revision) { _again = true; PortablePerformance.Lifecycle("discovery.stale-discard"); return; }
            Devices = devices; LastError = _registration == IntPtr.Zero ? Localization.T("자동 연결 알림을 등록하지 못했습니다. 새로고침으로 다시 확인해주세요.") : null;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or OperationCanceledException or System.IO.IOException)
        { if (!_disposed) { LastError = PortableMediaPolicy.AccessError(ex); Changed?.Invoke(this, EventArgs.Empty); } }
        finally { _refreshing = false; if (_again && !_disposed) { _again = false; _debounce.Start(); } }
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true; _lifetime.Cancel(); _debounce.Stop(); _window.RemoveHook(Hook);
        if (_registration != IntPtr.Zero) UnregisterDeviceNotification(_registration);
        // Pending Dispatcher work observes this token; cancellation source remains valid for that work.
    }
    [StructLayout(LayoutKind.Sequential)] private struct DeviceInterface { public int Size, DeviceType, Reserved; public Guid ClassGuid; public short Name; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "RegisterDeviceNotificationW")]
    private static extern IntPtr RegisterDeviceNotification(IntPtr owner, ref DeviceInterface filter, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterDeviceNotification(IntPtr handle);
}
