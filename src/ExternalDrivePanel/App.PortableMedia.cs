using System.Windows;
using System.Windows.Controls;

namespace ExternalDrivePanel;

public partial class App
{
    private readonly IPortableMediaSource _portableSource;
    private readonly bool _customPortableSource;
    private PortableDeviceMonitor? _portableMonitor;
    private readonly Dictionary<string, DrivePanelWindow> _portableWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<DrivePanelWindow> _portableRetiring = [];
    private IReadOnlyList<PortableDeviceInfo> _portableKnownDevices = [];
    private long _portableChangeVersion, _portableRefreshVersion;
    private readonly HashSet<string> _portableDraining = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyCollection<DrivePanelWindow> PortablePanels => _portableWindows.Values;
    private async void StartPortableMedia()
    {
        if (_topBar is null || _customSnapshotProvider && !_customPortableSource) return;
        if (_customPortableSource) { await RefreshPortableDevicesAsync(); return; }
        _portableMonitor = new(_topBar, _portableSource);
        _portableMonitor.Removed += id =>
        {
            _portableChangeVersion++;
            if (_portableSource is IPortableDeviceLifecycle lifecycle) lifecycle.BlockDevice(id);
            _portableKnownDevices = _portableKnownDevices.Where(device => !device.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (_portableWindows.TryGetValue(id, out var window))
            { _portableWindows.Remove(id); RetirePortablePanel(window); RepositionWindows(); }
        };
        _portableMonitor.Changed += (_, _) => { _portableChangeVersion++; ApplyPortableDevices(_portableMonitor.Devices); };
    }
    public async Task RefreshPortableDevicesAsync()
    {
        var topology = _portableChangeVersion; var refresh = ++_portableRefreshVersion;
        try
        {
            var devices = await _portableSource.GetDevicesAsync();
            if (topology == _portableChangeVersion && refresh == _portableRefreshVersion) ApplyPortableDevices(devices);
            else PortablePerformance.Lifecycle("discovery.stale-discard");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.IO.IOException or InvalidOperationException)
        { DiagnosticLog.Record("portable.discovery.failed", ex); }
    }
    private void ApplyPortableDevices(IReadOnlyList<PortableDeviceInfo> devices)
    {
        if (_isExiting || _exitRequested || _topBar is null) return;
        var unique = devices.Where(d => !string.IsNullOrWhiteSpace(d.Id)).DistinctBy(d => d.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        _portableKnownDevices = unique;
        var connected = unique.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var id in _portableWindows.Keys.Where(id => !connected.Contains(id)).ToArray())
        { var window = _portableWindows[id]; _portableWindows.Remove(id); RetirePortablePanel(window); }
        foreach (var device in unique)
        {
            if (_portableWindows.TryGetValue(device.Id, out var existing)) { existing.PortableAvailabilityChanged(); continue; }
            if (_portableRetiring.Any(old => old.PortableDeviceId.Equals(device.Id, StringComparison.OrdinalIgnoreCase)
                || device.StableId is { } stable && old.PortableLayoutKey == "phone:" + stable)) continue;
            if (_portableSource is IPortableDeviceLifecycle lifecycle)
            {
                try { lifecycle.ConnectDevice(device.Id); }
                catch (InvalidOperationException)
                {
                    if (_portableDraining.Add(device.Id)) _ = ResumePortableAfterDrainAsync(device.Id, lifecycle);
                    continue;
                }
            }
            var panel = new DrivePanelWindow(device, _portableSource, _viewSettings);
            _portableWindows.Add(device.Id, panel);
            PanelActivation.Attach(panel, PanelWindows); _resizeController.Attach(panel);
            panel.LayoutMetricsChanged += (_, _) => ScheduleLayoutRefresh();
            panel.NotificationRequested += ShowNotification;
            panel.Closed += (_, _) =>
            {
                if (_portableWindows.GetValueOrDefault(device.Id) == panel) _portableWindows.Remove(device.Id);
                if (!_isExiting) RepositionWindows();
            };
            RepositionWindows(); panel.Show();
        }
        RepositionWindows();
    }
    private async Task ResumePortableAfterDrainAsync(string id, IPortableDeviceLifecycle lifecycle)
    {
        try { await lifecycle.DrainDeviceAsync(id); }
        catch (Exception error) { DiagnosticLog.Record("portable.drain.failed", error); return; }
        finally { _portableDraining.Remove(id); }
        if (!_isExiting && !_exitRequested) ApplyPortableDevices(_portableKnownDevices);
    }
    private async void RetirePortablePanel(DrivePanelWindow panel)
    {
        _portableRetiring.Add(panel);
        if (_portableSource is IPortableDeviceLifecycle lifecycle) lifecycle.BlockDevice(panel.PortableDeviceId);
        panel.SetPortableConnected(false); panel.Hide();
        try
        {
            var invalidation = _portableSource is IPortableDeviceLifecycle life ? life.DrainDeviceAsync(panel.PortableDeviceId)
                : _portableSource is IPortableRecoverySource recovery ? recovery.InvalidateDeviceAsync(panel.PortableDeviceId, CancellationToken.None) : Task.CompletedTask;
            await panel.PrepareForShutdownAsync(); await invalidation; panel.Close();
        }
        catch (Exception ex) { DiagnosticLog.Record("portable.disconnect.cleanup.failed", ex); }
        finally
        {
            _portableRetiring.Remove(panel);
            if (!_isExiting && !_exitRequested) _ = Dispatcher.BeginInvoke(new Action(() => ApplyPortableDevices(_portableKnownDevices)));
        }
    }
    private void AddPortableMediaMenu(ContextMenu menu)
    {
        if (_portableWindows.Count == 0) return;
        var devices = new MenuItem { Header = Localization.T("iPhone / Apple USB 사진") };
        foreach (var window in _portableWindows.Values)
        {
            var item = new MenuItem { Header = new TextBlock { Text = window.VolumeLabel + " · USB" } };
            item.Click += (_, e) => { e.Handled = true; if (!_exitRequested) { RestorePanels(); window.Activate(); } };
            devices.Items.Add(item);
        }
        menu.Items.Insert(Math.Max(0, menu.Items.Count - 2), devices);
    }
}
