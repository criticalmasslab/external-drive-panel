using System.IO;
using System.Windows.Controls;

namespace ExternalDrivePanel;

public partial class DrivePanelWindow
{
    private PortableMediaItem? _portablePreviewQueued;
    private string? _portablePreviewTarget;
    private CancellationTokenSource? _portablePreviewRequest;
    private Task _portablePreviewPump = Task.CompletedTask;
    private readonly HashSet<Task> _portablePreviewClosing = [];
    private bool _portablePreviewNavigating, _portablePreviewSelecting;
    private static bool IsPortablePhoto(PortableMediaItem item) => !item.IsFolder && QuickPreviewPolicy.Kind(item.Name) == QuickPreviewKind.Image;

    private void InvalidatePortablePreview()
    {
        _portablePreviewQueued = null; _portablePreviewTarget = null; _portablePreviewRequest?.Cancel();
        _portablePreview?.Close();
    }
    private Task RequestPortablePreviewAsync(PortableMediaItem item, bool select = false)
    {
        if (_portableClosed || !_portableConnected || PortableReadPending || _portableTransferring) return Task.CompletedTask;
        if (!_currentItems.Any(entry => entry.PortableItem?.Id == item.Id)) return Task.CompletedTask;
        if (_portablePreview is null)
        {
            var window = _portablePreview = new QuickPreviewWindow { Owner = this, ExternalNavigation = MovePortablePreviewAsync };
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_portablePreview, window))
                { _portablePreview = null; _portablePreviewQueued = null; _portablePreviewTarget = null; _portablePreviewRequest?.Cancel(); }
                var cleanup = FinishPortablePreviewCloseAsync(window, _portablePreviewPump);
                _portablePreviewClosing.Add(cleanup); _ = ObservePortablePreviewCloseAsync(cleanup);
            };
            window.Show(); window.Activate();
        }
        _portablePreviewTarget = item.Id; _portablePreviewQueued = item; _portablePreviewRequest?.Cancel();
        _portablePreview.CancelExternalLoad(); _portablePreview.ExternalLocation = _portableLocation.Name;
        if (select) SelectPortablePreview(item.Id);
        if (_portablePreviewPump.IsCompleted) _portablePreviewPump = PumpPortablePreviewAsync();
        return _portablePreviewPump;
    }
    private async Task ObservePortablePreviewCloseAsync(Task task)
    { try { await task; } catch (Exception error) { DiagnosticLog.Record("portable.preview.cleanup", error); } finally { _portablePreviewClosing.Remove(task); } }
    private async Task FinishPortablePreviewCloseAsync(QuickPreviewWindow window, Task pending)
    {
        await pending; await window.CloseAndReleaseAsync();
        if (_portablePreview is null) CleanupPortablePreview();
    }
    private void SelectPortablePreview(string id)
    {
        _portablePreviewSelecting = true;
        try
        {
            var entry = _currentItems.FirstOrDefault(entry => entry.PortableItem?.Id == id); if (entry is null) return;
            RestoreSelection([entry.Identity]);
            if (DetailsGrid.IsVisible) DetailsGrid.ScrollIntoView(entry); else IconItemsList.ScrollIntoView(entry);
        }
        finally { _portablePreviewSelecting = false; }
    }
    private void UpdatePortablePreviewPosition(QuickPreviewWindow window)
    {
        var photos = _currentItems.Where(entry => entry.PortableItem is { } item && IsPortablePhoto(item)).ToList();
        var index = photos.FindIndex(entry => entry.PortableItem!.Id == _portablePreviewTarget);
        window.SetExternalPosition(_portableLocation.Name,
            Localization.Format("현재 읽은 사진 {0} / {1}", index + 1, photos.Count) + (_portableMore || _portableLoading ? Localization.T(" · 일부 목록") : ""),
            index > 0, index >= 0 && (index + 1 < photos.Count || _portableMore));
    }
    private async Task PumpPortablePreviewAsync()
    {
        await Task.Yield(); // Publish this pump before any synchronous source result can close its window.
        while (_portablePreviewQueued is { } item && _portablePreview is { } window && !_portableClosed && _portableConnected)
        {
            _portablePreviewQueued = null; using var request = new CancellationTokenSource(); _portablePreviewRequest = request;
            try
            {
                await window.ShowExternalNoticeAsync(item.Name, Localization.T("선택한 파일만 읽는 중…"));
                request.Token.ThrowIfCancellationRequested();
                CleanupPortablePreview();
                if (_portablePreviewRoot.Length > 0)
                { await window.ShowExternalNoticeAsync(item.Name, Localization.T("이전 임시 미리보기 파일을 정리하지 못했습니다. 파일을 사용하는 다른 창을 닫고 다시 시도해주세요.")); continue; }
                UpdatePortablePreviewPosition(window);
                if (item.Size is null or < 0 or > PortableMediaPolicy.PreviewLimit)
                { await window.ShowExternalNoticeAsync(item.Name, Localization.T("크기가 불명확하거나 64 MiB보다 큰 파일은 먼저 원하는 드라이브에 복사한 뒤 미리보기해주세요.")); UpdatePortablePreviewPosition(window); continue; }
                _portablePreviewRoot = Path.Combine(Path.GetTempPath(), "ExternalDrivePanel-iPhone-" + Guid.NewGuid().ToString("N"));
                var result = await new PortableMediaTransfer(new PortablePreviewSource(_portable!.Source)).CopyAsync([item], _portablePreviewRoot, PortableConflictChoice.KeepBoth, null, request.Token);
                request.Token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(_portablePreview, window)) continue;
                var file = result.Results.FirstOrDefault(entry => entry.Status == "Verified");
                if (file?.Destination is null)
                { await window.ShowExternalNoticeAsync(item.Name, result.Results.FirstOrDefault()?.Error ?? Localization.T("미리보기 파일을 준비하지 못했습니다.")); }
                else await window.ShowItemsAsync([new(file.Destination, false)], 0);
                if (!request.IsCancellationRequested && ReferenceEquals(_portablePreview, window)) UpdatePortablePreviewPosition(window);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            { if (!request.IsCancellationRequested && ReferenceEquals(_portablePreview, window)) await window.ShowExternalNoticeAsync(item.Name, PortableMediaPolicy.AccessError(error)); }
            finally
            {
                if (ReferenceEquals(_portablePreviewRequest, request)) _portablePreviewRequest = null;
                if (request.IsCancellationRequested)
                { await window.ShowExternalNoticeAsync(item.Name, Localization.T("미리보기를 취소했습니다.")); CleanupPortablePreview(); }
            }
        }
    }
    private async Task MovePortablePreviewAsync(int delta)
    {
        var window = _portablePreview;
        if (window is null || _portablePreviewNavigating || _portableClosed || !_portableConnected || PortableReadPending) return;
        var id = _portablePreviewTarget;
        var photos = _currentItems.Select(entry => entry.PortableItem!).Where(IsPortablePhoto).ToList();
        var index = photos.FindIndex(item => item.Id == id); if (index < 0) return;
        if (delta > 0 && index + 1 >= photos.Count && _portableMore)
        {
            _portablePreviewNavigating = true;
            try
            {
                if (_portableLoading) await PortableLoadTask; else await LoadMorePortableAsync();
                if (!ReferenceEquals(window, _portablePreview) || _portablePreviewTarget != id) return;
                photos = _currentItems.Select(entry => entry.PortableItem!).Where(IsPortablePhoto).ToList();
                index = photos.FindIndex(item => item.Id == id);
            }
            finally { _portablePreviewNavigating = false; }
        }
        if (index >= 0 && index + delta >= 0 && index + delta < photos.Count) _ = RequestPortablePreviewAsync(photos[index + delta], true);
        else if (ReferenceEquals(window, _portablePreview))
        {
            UpdatePortablePreviewPosition(window);
            PortableStatus(() => Localization.T("현재 정렬에서 다음 사진이 없습니다. 추가로 읽은 사진이 현재 위치 앞에 정렬될 수 있습니다. 일부 목록이면 다시 이동하여 한 페이지씩 더 확인할 수 있습니다."));
        }
    }
}
