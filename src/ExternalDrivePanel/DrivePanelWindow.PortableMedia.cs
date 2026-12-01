using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace ExternalDrivePanel;

public partial class DrivePanelWindow
{
    private sealed record PortablePanelContext(PortableDeviceInfo Device, IPortableMediaSource Source);
    private sealed record PortableLocation(string Id, string Name, (string Id, string Name)[] Parents);
    private readonly PortablePanelContext? _portable;
    public bool IsPortable => _portable is not null;
    private readonly string _portableLayoutSession = "session:" + Guid.NewGuid().ToString("N");
    internal string PortableLayoutKey => _portable?.Device.StableId is { } stable ? "phone:" + stable : _portableLayoutSession;
    public IPortableMediaSource? PortableMediaSource => _portable?.Source;
    private PortableLocation _portableLocation = new(PortableMediaPolicy.RootId, "", []);
    private readonly List<PortableLocation> _portableHistory = [];
    private int _portableHistoryIndex = -1, _portableOffset, _portableVersion;
    private bool _portableMore, _portableLoading, _portableConnected = true, _portableClosed, _portableTransferring, _portableClosePending;
    private bool _portableAdding, _portableInitialLoadStarted;
    private string _portableQuery = "", _portableStatus = "", _portablePreviewRoot = "";
    private CancellationTokenSource? _portableBrowse, _portableWork;
    private readonly HashSet<Task> _portableTasks = [];
    private readonly System.Collections.ObjectModel.ObservableCollection<FileSystemEntry> _portableVisible = [];
    internal PortableThumbnailCache PortableThumbnails { get; } = new();
    internal PortableThumbnailViewport? PortableViewport { get; private set; }
    private IPortableFolderReader? _portableReader;
    private long _portablePerformanceOperation, _portablePerformanceStarted;
    private EventHandler? _portableFirstFrame;
    private PortableFileDragSource? _portableDrag;
    private readonly HashSet<PortableDragSession> _portableDrags = [];
    private bool _portableDragStatusQueued;
    private bool _portableFailed, _portableAvailabilityRetried;
    private Task? _portableStalled;
    private bool PortableReadPending => _portableStalled is { IsCompleted: false };
    internal bool PortableListIsLoading => _portableLoading;
    internal string PortableDeviceId => _portable!.Device.Id;
    private QuickPreviewWindow? _portablePreview;
    private PortableTransferSummary? _portableResult;
    private Func<string>? _portableStatusFactory;
    private bool _portablePreviewSelectionQueued;
    public Task PortableLoadTask { get; private set; } = Task.CompletedTask;
    private Task _portableWorkTask = Task.CompletedTask;

    private void InitializePortablePanel()
    {
        _viewModeOverride = GlobalViewMode.Details;
        _sortProperty = nameof(FileSystemEntry.ModifiedDate); _sortDirection = System.ComponentModel.ListSortDirection.Descending;
        _contentMode = PanelContentMode.Folder; _portableLocation = new(PortableMediaPolicy.RootId, _portable!.Device.Name, []);
        PortableViewport = new(this);
        TitleText.Text = VolumeLabel = _portable.Device.Name; DeviceTypeIcon.Visibility = Visibility.Visible;
        _marquee = [new(IconItemsList), new(DetailsGrid)];
        _portableDrag = new(() => _portableConnected && !_portableClosed && !_portableTransferring && !PortableReadPending && _portableDrags.Count == 0,
            BeginPortableDrag, text => PortableStatus(text), IconItemsList, DetailsGrid);
        Closed += async (_, _) =>
        {
            _portableClosed = true; _portableConnected = false; _portableVersion++; _portableBrowse?.Cancel(); _portableWork?.Cancel();
            _portableDrag.Dispose(); foreach (var drag in _portableDrags.ToArray()) drag.Cancel();
            PortableViewport.Dispose();
            if (_portableFirstFrame is not null) System.Windows.Media.CompositionTarget.Rendering -= _portableFirstFrame;
            foreach (var selection in _marquee) selection.Dispose();
            await PreparePortableShutdownAsync();
        };
        Closing += (_, e) =>
        {
            if (_portableTransferring) { e.Cancel = true; _portableClosePending = true; _portableWork?.Cancel(); }
        };
        CopyButton.Click += async (_, _) => await AskPortableCopyAsync(false);
        NewItemButton.Click += async (_, _) => await PrepareApplePhotosAsync();
        ShareButton.Click += (_, _) => ShowPortableResults();
        foreach (var view in new System.Windows.Controls.Primitives.Selector[] { IconItemsList, DetailsGrid })
        {
            view.ContextMenu = new ContextMenu();
            view.PreviewMouseRightButtonDown += (_, e) =>
            {
                var item = DragDropService.FindTarget(e.OriginalSource as DependencyObject).Container?.DataContext;
                if (item is not FileSystemEntry) return;
                var selected = ItemContextMenuBuilder.SelectedItems(view);
                if (!selected.Contains(item)) { selected.Clear(); view.SelectedItem = item; }
                e.Handled = true;
            };
            view.ContextMenuOpening += (_, _) => PopulatePortableMenu(view.ContextMenu);
            view.SelectionChanged += (_, _) =>
            {
                if (PanelItemSelection.IsUpdating || _portablePreviewSelecting || _portablePreviewSelectionQueued || _portablePreview is null || !view.IsKeyboardFocusWithin) return;
                _portablePreviewSelectionQueued = true;
                // Coalesce selection transactions; intermediate single rows during a
                // range update must not collapse the final multi-selection.
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _portablePreviewSelectionQueued = false;
                    var selection = PortableSelection();
                    if (_portablePreview is not null && view.IsKeyboardFocusWithin && selection.Count == 1
                        && selection[0] is { } selected && selected.Id != _portablePreviewTarget && IsPortablePhoto(selected))
                        _ = RequestPortablePreviewAsync(selected);
                }), System.Windows.Threading.DispatcherPriority.Background);
            };
            view.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(async (_, e) =>
            {
                if (e.VerticalChange > 0 && e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 2 && _portableMore && !_portableLoading && _portableQuery.Length == 0)
                    await LoadMorePortableAsync();
            }));
        }
        PreviewKeyDown += PortableKeyDown;
        Loaded += async (_, _) =>
        {
            if (_portableInitialLoadStarted) return; _portableInitialLoadStarted = true;
            if (_portable.Device.DeferStorageAccess)
            {
                _portableHistory.Add(_portableLocation); _portableHistoryIndex = 0;
                PortableStatus(() => Localization.T("USB 기기를 감지했습니다. 저장소 준비 상태는 아직 확인하지 않았습니다. 기기 이름을 누르거나 새로고침하면 읽기를 시작합니다."));
                UpdatePortableControls();
            }
            else await NavigatePortableAsync(PortableMediaPolicy.RootId, _portable.Device.Name, []);
        };
        Localization.Attach(this, RefreshPortableLanguage);
        ApplyGlobalViewSettings(); RefreshPortableLanguage();
    }
    private void RefreshPortableLanguage()
    {
        _portableStatus = string.IsNullOrEmpty(_portableStatus) ? Localization.T("iPhone을 읽는 중입니다. 잠금 해제와 신뢰 승인을 확인해주세요.") : _portableStatus;
        NewItemButton.ToolTip = Localization.T("iPhone에 추가…"); ShareButton.ToolTip = Localization.T("전송 결과");
        CopyButton.ToolTip = Localization.T("선택 복사…");
        ((SymbolIcon)NewItemButton.Content).Kind = "Plus"; ((SymbolIcon)ShareButton.Content).Kind = "List";
        System.Windows.Automation.AutomationProperties.SetName(NewItemButton, Localization.T("iPhone에 추가…"));
        System.Windows.Automation.AutomationProperties.SetName(ShareButton, Localization.T("전송 결과"));
        SearchTextBox.ToolTip = SearchButton.ToolTip = Localization.T("현재 폴더의 모든 페이지 검색 (하위 폴더 제외)");
        DetailsGrid.Columns[1].Header = Localization.T("장치 생성일 (촬영일 아님)");
        foreach (var button in new[] { CutButton, PasteButton, RenameButton, DeleteButton, AddFavoritesButton, EjectButton })
        {
            button.IsEnabled = false; ToolTipService.SetShowOnDisabled(button, true);
            button.ToolTip = button == DeleteButton ? PortableMediaPolicy.DeleteReason : Localization.T("이 장치에서는 지원하지 않는 작업입니다.");
        }
        UpdatePortableControls();
        if (_portableStatusFactory is { } status) PortableStatus(status());
        DetailsGrid.Items.Refresh();
    }
    private IReadOnlyList<PortableMediaItem> PortableSelection() => ItemContextMenuBuilder.SelectedItems(ActiveItemsView).Cast<object>()
        .OfType<FileSystemEntry>().Select(i => i.PortableItem).OfType<PortableMediaItem>().ToArray();
    private void PortableStatus(string value)
    {
        if (_portableClosed) return; _portableStatus = value;
        SearchStatus.Visibility = Visibility.Visible; SearchStatusText.Text = value;
        SearchStatusText.ToolTip = Localization.T("범위 선택과 Ctrl+A는 현재 표시된 항목에만 적용됩니다. 아직 읽지 않은 항목과 하위 폴더는 선택하지 않습니다.");
        SearchStopButton.Visibility = _portableLoading || _portableTransferring ? Visibility.Visible : Visibility.Collapsed;
        LayoutMetricsChanged?.Invoke(this, EventArgs.Empty);
    }
    private void PortableStatus(Func<string> text) { _portableStatusFactory = text; PortableStatus(text()); }
    private void UpdatePortableControls()
    {
        if (!IsPortable || SearchStatus is null) return;
        var available = _portableConnected && !_portableClosed && !_portableTransferring && !PortableReadPending;
        CopyButton.IsEnabled = available && PortableSelection().Count > 0;
        NewItemButton.IsEnabled = available && !_portableAdding; ShareButton.IsEnabled = !_portableTransferring && _portableResult is not null;
        BackButton.IsEnabled = available && (_portableQuery.Length > 0 || _portableHistoryIndex > 0);
        ForwardButton.IsEnabled = available && _portableQuery.Length == 0 && _portableHistoryIndex + 1 < _portableHistory.Count;
        UpButton.IsEnabled = available && _portableLocation.Parents.Length > 0;
        HomeButton.IsEnabled = DriveTitleButton.IsEnabled = available;
        SearchButton.IsEnabled = SearchTextBox.IsEnabled = available;
        CapacityBar.SetDeviceStatus(_portableConnected ? Localization.T("USB 연결 · 용량 정보 없음") : Localization.T("USB 연결 해제 · 용량 정보 없음"));
        SearchStopButton.Visibility = _portableLoading || _portableTransferring ? Visibility.Visible : Visibility.Collapsed;
        SearchStopButton.ToolTip = Localization.T("작업 취소");
    }
    private void PortableBreadcrumb()
    {
        BreadcrumbPanel.Children.Clear();
        var parents = _portableLocation.Parents;
        foreach (var (node, index) in parents.Select((value, index) => (value, index)).Append(((_portableLocation.Id, _portableLocation.Name), parents.Length)))
        {
            if (index > 0) BreadcrumbPanel.Children.Add(new TextBlock { Text = "›", VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Content = node.Item2, Padding = new Thickness(5, 1, 5, 1), BorderThickness = new Thickness(0), Background = null };
            button.Click += async (_, _) => await NavigatePortableAsync(node.Item1, node.Item2, parents.Take(index).ToArray());
            BreadcrumbPanel.Children.Add(button);
        }
    }
    private Task NavigatePortableAsync(string id, string name, (string Id, string Name)[] parents, bool addHistory = true)
    {
        if (!_portableConnected || _portableTransferring || _portableClosed || PortableReadPending) return Task.CompletedTask;
        InvalidatePortablePreview();
        _portableLocation = new(id, name, parents); _portableQuery = ""; _contentMode = PanelContentMode.Folder;
        _searchEditing = true; SearchTextBox.Clear(); _searchEditing = false;
        if (addHistory && (_portableHistoryIndex < 0 || _portableHistory[_portableHistoryIndex].Id != id))
        {
            _portableHistory.RemoveRange(_portableHistoryIndex + 1, _portableHistory.Count - _portableHistoryIndex - 1);
            _portableHistory.Add(_portableLocation); _portableHistoryIndex = _portableHistory.Count - 1;
        }
        PortableBreadcrumb(); return StartPortableLoad(false);
    }
    public Task RefreshPortableAsync() => IsPortable ? NavigatePortableAsync(_portableLocation.Id, _portableLocation.Name, _portableLocation.Parents, false) : Task.CompletedTask;
    public Task LoadMorePortableAsync() => IsPortable && _portableMore && !_portableLoading && !_portableTransferring ? StartPortableLoad(true) : Task.CompletedTask;
    private Task MovePortableHistoryAsync(int direction)
    {
        if (_portableQuery.Length > 0 && direction < 0) return RefreshPortableAsync();
        var index = _portableHistoryIndex + direction;
        if (index < 0 || index >= _portableHistory.Count) return Task.CompletedTask;
        _portableHistoryIndex = index; var node = _portableHistory[index];
        return NavigatePortableAsync(node.Id, node.Name, node.Parents, false);
    }
    private Task PortableUpAsync()
    {
        var parents = _portableLocation.Parents; if (parents.Length == 0) return Task.CompletedTask;
        return NavigatePortableAsync(parents[^1].Id, parents[^1].Name, parents[..^1]);
    }
    private Task SearchPortableAsync(string query)
    {
        if (_portableTransferring || !_portableConnected || _portableClosed || PortableReadPending) return Task.CompletedTask;
        InvalidatePortablePreview();
        query = query.Trim(); if (query.Length == 0) return RefreshPortableAsync();
        _portableQuery = query; _contentMode = PanelContentMode.Search;
        _searchEditing = true; SearchTextBox.Text = query; _searchEditing = false;
        return StartPortableLoad(false);
    }
    private Task StartPortableLoad(bool append)
    {
        if (PortableReadPending) return Task.CompletedTask;
        _portableBrowse?.Cancel(); var request = _portableBrowse = new(); var version = ++_portableVersion;
        _portableLoading = true;
        IPortableFolderReader? previous = null;
        if (!append)
        {
            _portableDrag!.Selection.Reset();
            if (_portableFirstFrame is not null) System.Windows.Media.CompositionTarget.Rendering -= _portableFirstFrame;
            _portableFirstFrame = null;
            _currentItems = []; _portableOffset = 0; _portableMore = false;
            previous = _portableReader; _portableReader = null;
            _portablePerformanceOperation = PortablePerformance.NewOperation(); _portablePerformanceStarted = PortablePerformance.Timestamp();
        }
        var location = _portableLocation; var query = _portableQuery;
        PortableLoadTask = ReadPortablePagesAsync(location, query, append, version, request, previous);
        _ = WatchPortableReadAsync(PortableLoadTask, version, request);
        _portableTasks.Add(PortableLoadTask); _ = ObservePortableTask(PortableLoadTask); return PortableLoadTask;
    }
    private async Task WatchPortableReadAsync(Task work, int version, CancellationTokenSource request)
    {
        using var deadline = new CancellationTokenSource();
        var first = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(15), deadline.Token)); deadline.Cancel();
        if (first == work || work.IsCompleted || version != _portableVersion || _portableClosed) return;
        _portableStalled = work; _portableVersion++; request.Cancel(); _portableLoading = false; _portableFailed = true;
        var timeoutVersion = _portableVersion;
        PortablePerformance.Failure(PortableAccessStage.ReadDeadline, unchecked((int)0x800705B4), _portablePerformanceOperation);
        PortableStatus(() => Localization.T("기기 응답 대기 시간이 초과되었습니다. 진행 중인 네이티브 호출의 정리를 기다리는 중입니다. 다른 드라이브는 계속 사용할 수 있습니다."));
        UpdatePortableControls();
        try { await work; } catch (Exception error) { DiagnosticLog.Record("portable.timeout.cleanup", error); }
        if (_portableClosed || !_portableConnected || !ReferenceEquals(_portableStalled, work)) return;
        _portableStalled = null;
        if (_portableVersion != timeoutVersion) return;
        PortableStatus(() => Localization.T("기기 호출 정리가 끝났습니다. 잠금 해제·신뢰 승인 후 새로고침해주세요.")); UpdatePortableControls();
    }
    private async Task ObservePortableTask(Task task) { try { await task; } finally { _portableTasks.Remove(task); } }
    private async Task ReadPortablePagesAsync(PortableLocation location, string query, bool append, int version, CancellationTokenSource request, IPortableFolderReader? previous)
    {
        var token = request.Token;
        try
        {
            try { await ReadPortablePagesPassAsync(location, query, append, version, request, previous); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                if (token.IsCancellationRequested || version != _portableVersion || _portableClosed) return;
                var fault = (PortableAccessException)PortableRecovery.Failure(PortableAccessStage.FolderRead, error, _portablePerformanceOperation);
                if (!PortableRecovery.Retryable(fault.HResult)) throw fault;
                InvalidatePortablePreview();
                _portableMore = false;
                foreach (var drag in _portableDrags.ToArray()) drag.Cancel();
                await Task.WhenAll(_portableDrags.Select(drag => drag.Completion).ToArray());
                _currentItems = []; _portableOffset = 0; PortableThumbnails.Clear(); ApplySort();
                _portableHistory.Clear(); _portableHistoryIndex = -1;
                _portableLocation = new(PortableMediaPolicy.RootId, _portable!.Device.Name, []); PortableBreadcrumb();
                PortableStatus(() => Localization.Format("저장소 연결을 다시 확인하는 중… {0} · 0x{1:X8} · 자동 재시도 1/1", fault.Stage, fault.HResult));
                if (_portable.Source is IPortableRecoverySource recovery)
                {
                    try { await recovery.InvalidateDeviceAsync(_portable.Device.Id, token); }
                    catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
                    { throw PortableRecovery.Failure(PortableAccessStage.RecoveryReset, failure, _portablePerformanceOperation); }
                }
                await Task.Delay(500, token); token.ThrowIfCancellationRequested();
                if (version != _portableVersion || _portableClosed) return;
                await using var held = _portable.Source is IPortableStreamSource streams ? await streams.HoldReadSessionAsync(_portable.Device.Id, token) : null;
                var names = location.Parents.Where(parent => parent.Id != PortableMediaPolicy.RootId).Select(parent => parent.Name).ToList();
                if (location.Id != PortableMediaPolicy.RootId) names.Add(location.Name);
                PortableRecovery.Location resolved;
                try { resolved = await PortableRecovery.ResolveAsync(_portable.Source, _portable.Device.Id, _portable.Device.Name, names, _portablePerformanceOperation, token); }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
                { throw PortableRecovery.Failure(PortableAccessStage.RecoveryEnumeration, failure, _portablePerformanceOperation); }
                token.ThrowIfCancellationRequested(); if (version != _portableVersion || _portableClosed) return;
                _portableLocation = location = new(resolved.Id, resolved.Name, resolved.Parents); PortableBreadcrumb();
                if (resolved.Id == PortableMediaPolicy.RootId && names.Count > 0)
                { query = _portableQuery = ""; _searchEditing = true; SearchTextBox.Clear(); _searchEditing = false; }
                _portableHistory.Add(location); _portableHistoryIndex = 0;
                await ReadPortablePagesPassAsync(location, query, false, version, request, null);
            }
            if (version == _portableVersion && !token.IsCancellationRequested) { _portableFailed = false; _portableAvailabilityRetried = false; }
        }
        catch (OperationCanceledException) { if (version == _portableVersion) { _portableMore = false; PortableStatus(() => Localization.T("작업을 중지했습니다. 현재까지 읽은 결과만 표시합니다.")); } }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            if (version == _portableVersion)
            {
                _portableFailed = true; _portableMore = false;
                var fault = (PortableAccessException)PortableRecovery.Failure(PortableAccessStage.FolderRead, error, _portablePerformanceOperation);
                PortableStatus(() => Localization.Format("읽기 실패: {0} · 0x{1:X8}. 잠금 해제·신뢰 승인 후 새로고침해주세요.", fault.Stage, fault.HResult));
            }
        }
        finally
        {
            if (ReferenceEquals(_portableBrowse, request)) _portableBrowse = null;
            if (version == _portableVersion) { _portableLoading = false; UpdatePortableControls(); }
            request.Dispose();
        }
    }
    internal void PortableAvailabilityChanged()
    {
        if (!_portableFailed || _portableAvailabilityRetried || _portableLoading || _portableTransferring || PortableReadPending || !_portableConnected || _portableClosed) return;
        _portableAvailabilityRetried = true; _ = RefreshPortableAsync();
    }
    private async Task ReadPortablePagesPassAsync(PortableLocation location, string query, bool append, int version, CancellationTokenSource request, IPortableFolderReader? previous)
    {
        var token = request.Token; var offset = _portableOffset; var examined = offset; var skipped = 0;
        var segmentStart = offset; IPortableFolderReader? reader = null;
        var completed = false;
        try
        {
            if (!append) { ApplySort(); ApplyViewVisibility(); }
            PortableStatus(() => Localization.T("현재 폴더를 읽는 중… 하위 폴더는 검색하지 않습니다.")); UpdatePortableControls();
            if (previous is not null) await previous.DisposeAsync();
            reader = append ? _portableReader : null;
            if (reader is null)
                reader = _portable!.Source is IPortableIdleReleaseSource idle
                    ? await idle.OpenFolderAtAsync(_portable.Device.Id, location.Id, append ? offset : 0, _portablePerformanceOperation, token)
                    : await PortableFolderReader.OpenAsync(_portable.Source, _portable.Device.Id, location.Id, _portablePerformanceOperation, token);
            token.ThrowIfCancellationRequested();
            if (version != _portableVersion) return; // The finally block owns cursor disposal exactly once.
            if (reader is null) return; _portableReader = reader;
            do
            {
                var maximum = query.Length == 0 ? Math.Max(1, PortableMediaPolicy.PageSize - (offset - segmentStart)) : PortableMediaPolicy.PageSize;
                var page = await reader.ReadNextAsync(maximum, token);
                token.ThrowIfCancellationRequested(); if (version != _portableVersion || _portableClosed) return;
                if (page.Items.Count == 0 && !page.HasMore && (page.UnreadableItems > 0 || location.Id == PortableMediaPolicy.RootId && page.NextOffset == 0))
                    throw PortableRecovery.Failure(PortableAccessStage.FolderRead, new IOException("Storage readiness is unconfirmed.", unchecked((int)0x80070015)), _portablePerformanceOperation, "EmptyOrUnreadableStorageResult");
                if (page.HasMore && page.NextOffset <= offset) throw new InvalidDataException("Non-advancing WPD page.");
                examined = page.NextOffset; skipped += page.UnreadableItems;
                var seen = _currentItems.Select(e => e.Identity).ToHashSet(StringComparer.Ordinal);
                foreach (var item in page.Items)
                {
                    if (item.DeviceId != _portable!.Device.Id || item.ParentId != location.Id) continue;
                    if (query.Length > 0 && !DriveSearchService.Matches(item.Name, item.IsFolder, query)) continue;
                    var entry = FileSystemEntry.FromPortable(item with { PerformanceOperation = _portablePerformanceOperation, PerformanceStarted = _portablePerformanceStarted }); if (seen.Add(entry.Identity)) _currentItems.Add(entry);
                    if (_currentItems.Count >= DriveSearchService.MaximumResults) break;
                }
                _portableOffset = offset = page.NextOffset;
                _portableMore = page.HasMore && _currentItems.Count < DriveSearchService.MaximumResults;
                var applyStarted = PortablePerformance.Timestamp();
                var selected = SelectedIdentities();
                ApplySort(); RestoreSelection(selected); LayoutMetricsChanged?.Invoke(this, EventArgs.Empty);
                PortablePerformance.Record(PortableStage.UiApply, applyStarted, _portablePerformanceOperation, _currentItems.Count);
                PortableViewport?.Invalidate(); QueuePortableFirstFrame();
                var limited = _currentItems.Count >= DriveSearchService.MaximumResults || examined >= 100_000;
                PortableStatus(() => Localization.Format("현재 폴더 · {0:N0}개 표시 / {1:N0}개 확인 / 읽기 실패 {2:N0}개", _currentItems.Count, examined, skipped)
                    + (limited ? Localization.T(" · 표시/탐색 한도에 도달했습니다. 검색 범위를 줄여주세요.")
                        : query.Length > 0 ? Localization.T(" · 모든 페이지 검색 (하위 폴더 제외)") : _portableMore ? Localization.T(" · 현재까지 읽은 항목만 정렬했습니다. 아래로 스크롤하면 더 읽습니다.") : ""));
                if (limited) { _portableMore = false; break; }
                if (query.Length == 0 && offset - segmentStart >= PortableMediaPolicy.PageSize) break;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                token.ThrowIfCancellationRequested();
            } while (_portableMore);
            completed = true;
        }
        finally
        {
            if (reader is not null && (!completed || token.IsCancellationRequested || !_portableMore || _portable?.Source is IPortableIdleReleaseSource))
            {
                if (ReferenceEquals(_portableReader, reader)) _portableReader = null;
                await reader.DisposeAsync();
            }
        }
    }
    private void QueuePortableFirstFrame()
    {
        if (_portableFirstFrame is not null || _currentItems.Count == 0) return;
        var operation = _portablePerformanceOperation; var started = _portablePerformanceStarted;
        _portableFirstFrame = (_, _) =>
        {
            if (ActiveItemsView.ItemContainerGenerator.ContainerFromIndex(0) is not FrameworkElement { ActualHeight: > 0 }) return;
            System.Windows.Media.CompositionTarget.Rendering -= _portableFirstFrame; _portableFirstFrame = null;
            if (operation == _portablePerformanceOperation) PortablePerformance.MarkOnce(PortableStage.FirstItemRendered, started, operation);
        };
        System.Windows.Media.CompositionTarget.Rendering += _portableFirstFrame;
    }
    public void SetPortableConnected(bool connected)
    {
        if (!IsPortable) return; _portableConnected = connected;
        if (!connected)
        {
            InvalidatePortablePreview();
            foreach (var drag in _portableDrags.ToArray()) drag.Cancel();
            _portableVersion++; _portableBrowse?.Cancel(); _portableWork?.Cancel(); _portableLoading = false;
            _currentItems = []; _portableMore = false; ApplySort(); _portablePreview?.Close();
            PortableStatus(() => Localization.T("iPhone 연결이 해제되었습니다. 다시 연결하고 새로고침해주세요."));
        }
        UpdatePortableControls();
    }
    private async Task OpenPortableAsync(PortableMediaItem item)
    {
        if (_portableTransferring || !_portableConnected || _portableClosed || PortableReadPending) return;
        if (item.IsFolder)
        { await NavigatePortableAsync(item.Id, item.Name, [.._portableLocation.Parents, (_portableLocation.Id, _portableLocation.Name)]); return; }
        await RequestPortablePreviewAsync(item);
    }
    private async Task PortableWorkAsync(Func<CancellationToken, Task> action)
    {
        if (_portableTransferring || _portableClosed || !_portableConnected) return;
        _portableBrowse?.Cancel(); _portableTransferring = true; var work = _portableWork = new(); UpdatePortableControls();
        try { _portableWorkTask = action(work.Token); await _portableWorkTask; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException or System.Runtime.InteropServices.COMException)
        { PortableStatus(PortableMediaPolicy.AccessError(ex)); }
        finally { _portableTransferring = false; _portableWork = null; work.Dispose(); UpdatePortableControls(); if (_portableClosePending && !_portableClosed) Close(); }
    }
    public async Task<PortableTransferSummary?> CopyPortableToAsync(string destination, PortableConflictChoice choice, bool wholeFolder = false)
    {
        var selected = wholeFolder ? new[] { new PortableMediaItem(_portable!.Device.Id, _portableLocation.Id, "", _portableLocation.Name, true, null, null) } : PortableSelection();
        return await CopyPortableSnapshotAsync(selected, destination, choice, CancellationToken.None);
    }
    private async Task<PortableTransferSummary?> CopyPortableSnapshotAsync(IReadOnlyList<PortableMediaItem> selected, string destination, PortableConflictChoice choice, CancellationToken cancellation)
    {
        if (selected.Count == 0 || !_portableConnected || _portableTransferring) return null;
        PortableTransferSummary? summary = null;
        await PortableWorkAsync(async token =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellation);
            var progress = new Progress<PortableTransferProgress>(p => { if (_portableTransferring) PortableStatus(() => $"{p.Name} · {p.Bytes:N0} / {p.Total?.ToString("N0") ?? "—"} B · {p.Completed}"); });
            summary = _portableResult = await new PortableMediaTransfer(_portable!.Source).CopyAsync(selected, destination, choice, progress, linked.Token);
            PortableStatus(() => Localization.Format("복사본 검증 {0}개 / 건너뜀 {1}개 / 실패 {2}개 / 취소 {3}. 원본 변환 여부·iCloud 동기화는 미확인. 전송 결과에서 상세 내용을 확인하세요.", summary.Copied, summary.Skipped, summary.Failed, summary.Cancelled));
        });
        return summary;
    }
    private PortableDragSession BeginPortableDrag(IReadOnlyList<PortableMediaItem> selected)
    {
        var session = new PortableDragSession(_portable!.Source, selected,
            (items, destination, token) => CopyPortableSnapshotAsync(items, destination, PortableConflictChoice.KeepBoth, token),
            drag =>
            {
                lock (_portableDrags) { if (_portableDragStatusQueued) return; _portableDragStatusQueued = true; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    lock (_portableDrags) _portableDragStatusQueued = false;
                    if (!_portableClosed && drag.InternalResult is null)
                        PortableStatus(() => Localization.Format("외부 대상 스트림 제공 {0}/{1}개 · 실패 {2} · 취소 {3}. 목적지 파일 검증은 대상 프로그램이 담당합니다.", drag.Provided, drag.Items.Count, drag.Failed, drag.Cancelled));
                }));
            });
        _portableDrags.Add(session); _ = ObservePortableDragAsync(session); return session;
    }
    private async Task ObservePortableDragAsync(PortableDragSession session)
    { await session.Completion; _portableDrags.Remove(session); }
    private async Task AskPortableCopyAsync(bool wholeFolder)
    {
        if (!_portableConnected || _portableTransferring) return;
        var picker = new OpenFolderDialog { Title = Localization.T("복사할 PC 또는 외장 드라이브 폴더 선택") };
        if (picker.ShowDialog(this) != true) return;
        var answer = MessageBox.Show(this, Localization.T("같은 이름이 있으면 별도 이름으로 모두 보존할까요?\n예: 둘 다 보존 / 아니요: 기존 항목 건너뛰기 / 취소: 중단\n장치가 제공한 바이트를 검증합니다. iPhone 원본 형식과 변환 여부는 보장하지 않습니다. 원본은 삭제하지 않습니다."), "iPhone USB", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.Cancel) await CopyPortableToAsync(picker.FolderName, answer == MessageBoxResult.Yes ? PortableConflictChoice.KeepBoth : PortableConflictChoice.Skip, wholeFolder);
    }
    private void PopulatePortableMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        void Add(string text, Func<Task>? action, bool enabled = true)
        {
            var item = new MenuItem { Header = Localization.T(text), IsEnabled = enabled && !_portableTransferring && _portableConnected };
            if (action is not null) item.Click += async (_, _) => await action(); menu.Items.Add(item);
        }
        var first = PortableSelection().FirstOrDefault();
        Add("열기", () => first is null ? Task.CompletedTask : OpenPortableAsync(first), first is not null);
        Add("선택 복사…", () => AskPortableCopyAsync(false), first is not null);
        Add("현재 폴더 전체 백업…", () => AskPortableCopyAsync(true));
        Add("새로고침", RefreshPortableAsync); Add("iPhone에 추가…", PrepareApplePhotosAsync);
        Add("전송 결과", () => { ShowPortableResults(); return Task.CompletedTask; }, _portableResult is not null);
        menu.Items.Add(new Separator());
        Add("읽기 성능 진단 저장…", SavePortableDiagnosticsAsync);
        foreach (var text in new[] { "잘라내기", "붙여넣기", "이름 바꾸기…", "폴더…", "삭제 (잠김)" }) Add(text, null, false);
        menu.ToolTip = PortableMediaPolicy.DeleteReason;
    }
    private async void PortableKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.IsRepeat) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; SearchTextBox.Focus(); SearchTextBox.SelectAll(); return; }
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Delete or Key.F2 || Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && key is Key.X or Key.V
            || Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.N)
        { e.Handled = true; PortableStatus(() => Localization.T("iPhone 원본 변경은 지원하지 않습니다. PC로 복사하거나 공식 앱으로 사진 추가를 준비해주세요.")); return; }
        if (e.Key == Key.Space && !ActiveItemsView.IsKeyboardFocusWithin) return;
        if (e.Key == Key.F5) { e.Handled = true; await RefreshPortableAsync(); }
        else if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None && _portablePreview is not null) { e.Handled = true; _portablePreview.Close(); }
        else if (e.Key is Key.Enter or Key.Space && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; if (PortableSelection().FirstOrDefault() is { } item) await OpenPortableAsync(item); }
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; await AskPortableCopyAsync(false); }
        else if (key == Key.Escape) { e.Handled = true; if (_portablePreview is not null) _portablePreview.Close(); else if (_portableLoading || _portableTransferring) { _portableBrowse?.Cancel(); _portableWork?.Cancel(); } else if (_portableQuery.Length > 0) await RefreshPortableAsync(); }
        else if (key == Key.Back && Keyboard.Modifiers == ModifierKeys.None || key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt) { e.Handled = true; await MovePortableHistoryAsync(-1); }
        else if (key == Key.Right && Keyboard.Modifiers == ModifierKeys.Alt) { e.Handled = true; await MovePortableHistoryAsync(1); }
        else if (key == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt) { e.Handled = true; await PortableUpAsync(); }
    }
    private async Task PrepareApplePhotosAsync()
    {
        if (_portableTransferring || _portableClosed || _portableAdding) return;
        _portableAdding = true; UpdatePortableControls();
        try { var dialog = new ApplePhotoAddWindow { Owner = this }; await dialog.InitializeAsync(); if (!_portableClosed) dialog.ShowDialog(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { PortableStatus(PortableMediaPolicy.AccessError(ex)); }
        finally { _portableAdding = false; if (!_portableClosed) UpdatePortableControls(); }
    }
    private void ShowPortableResults()
    {
        if (_portableResult is not { } result) return;
        var panel = new DockPanel(); var note = new TextBlock { Margin = new Thickness(12), TextWrapping = TextWrapping.Wrap,
            Text = Localization.Format("Verified: 장치 제공 바이트와 복사본의 크기·SHA-256 확인. 기기 원본 해시와 비교한 것은 아닙니다. 생략된 상세 결과 {0}건. 원본은 삭제하지 않았습니다.", result.OmittedResults) };
        DockPanel.SetDock(note, Dock.Top); panel.Children.Add(note);
        panel.Children.Add(new DataGrid { IsReadOnly = true, CanUserAddRows = false, ItemsSource = result.Results });
        new Window { Owner = this, Title = Localization.T("전송 결과"), Width = 850, Height = 440, Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog();
    }
    private async Task PreparePortableShutdownAsync()
    {
        InvalidatePortablePreview();
        if (_portable!.Source is IPortableDeviceLifecycle lifecycle) lifecycle.BlockDevice(_portable.Device.Id);
        foreach (var drag in _portableDrags.ToArray()) drag.Cancel();
        await Task.WhenAll(_portableDrags.Select(drag => drag.Completion).ToArray());
        _portableBrowse?.Cancel(); _portableWork?.Cancel();
        await Task.WhenAll(_portableTasks.ToArray());
        if (_portableReader is { } reader) { _portableReader = null; await reader.DisposeAsync(); }
        try { await _portableWorkTask; } catch (Exception ex) when (ex is IOException or OperationCanceledException or System.Runtime.InteropServices.COMException) { }
        await _portablePreviewPump;
        await Task.WhenAll(_portablePreviewClosing.ToArray());
        if (_portable.Source is IPortableDeviceLifecycle life) await life.DrainDeviceAsync(_portable.Device.Id);
        CleanupPortablePreview();
    }
    private async Task SavePortableDiagnosticsAsync()
    {
        var picker = new SaveFileDialog { Filter = "JSON|*.json", FileName = "iPhone-performance.json" };
        if (picker.ShowDialog(this) == true)
        {
            try { await PortablePerformance.SaveAsync(picker.FileName); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { PortableStatus(PortableMediaPolicy.AccessError(ex)); }
        }
    }
    private void CleanupPortablePreview()
    {
        if (_portablePreviewRoot.Length == 0) return;
        try { foreach (var file in Directory.EnumerateFiles(_portablePreviewRoot)) File.Delete(file); Directory.Delete(_portablePreviewRoot); _portablePreviewRoot = ""; }
        catch (DirectoryNotFoundException) { _portablePreviewRoot = ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { PortableStatus(() => Localization.T("임시 미리보기 파일 정리가 지연되었습니다. 파일 사용을 마친 뒤 창을 다시 닫아주세요.")); }
    }
}
