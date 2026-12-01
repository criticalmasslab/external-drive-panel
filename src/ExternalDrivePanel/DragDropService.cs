using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Interop;

namespace ExternalDrivePanel;

public sealed record DropTarget(string Path, bool IsDirectory);

public interface IDropDialogs
{
    void Inform(string message);
    bool ConfirmCopy(string destination);
    CopyConflictChoice ResolveConflict(string source, string target);
}

public sealed class DragDropService : IDisposable
{
    public static readonly DependencyProperty IsDropTargetProperty = DependencyProperty.RegisterAttached(
        "IsDropTarget", typeof(bool), typeof(DragDropService), new PropertyMetadata(false, OnDropTargetChanged));
    public static bool GetIsDropTarget(DependencyObject obj) => (bool)obj.GetValue(IsDropTargetProperty);
    public static void SetIsDropTarget(DependencyObject obj, bool value) => obj.SetValue(IsDropTargetProperty, value);

    private static readonly DependencyProperty HighlightProperty = DependencyProperty.RegisterAttached(
        "Highlight", typeof(DropTargetAdorner), typeof(DragDropService));

    private static void OnDropTargetChanged(DependencyObject obj, DependencyPropertyChangedEventArgs e)
    {
        if (obj is not UIElement element) return;
        if (element.GetValue(HighlightProperty) is DropTargetAdorner previous)
        {
            if (VisualTreeHelper.GetParent(previous) is AdornerLayer oldLayer) oldLayer.Remove(previous);
            element.ClearValue(HighlightProperty);
        }
        if ((bool)e.NewValue && AdornerLayer.GetAdornerLayer(element) is { } layer)
        {
            var adorner = new DropTargetAdorner(element);
            element.SetValue(HighlightProperty, adorner);
            layer.Add(adorner);
        }
    }

    private readonly FrameworkElement _surface;
    private readonly string _root;
    private readonly FavoriteCollection _favorites;
    private readonly Action<string> _refresh;
    private readonly IDropDialogs _dialogs;
    private readonly Func<string?> _currentFolder;
    private readonly CancellationTokenSource _lifetime = new();
    private FrameworkElement? _highlight;
    private bool _busy;
    private bool _disposed;

    public DragDropService(FrameworkElement surface, string root, FavoriteCollection favorites,
        Action<string> refresh, IDropDialogs dialogs, Func<string?>? currentFolder = null)
    {
        _surface = surface;
        _root = root;
        _favorites = favorites;
        _refresh = refresh;
        _dialogs = dialogs;
        _currentFolder = currentFolder ?? (() => null);
        surface.AllowDrop = true;
        surface.PreviewDragOver += OnDragOver;
        surface.PreviewDragEnter += OnDragOver;
        surface.PreviewDragLeave += OnDragLeave;
        surface.PreviewDrop += OnDrop;
    }

    public static (FrameworkElement? Container, DropTarget? Target) FindTarget(DependencyObject? source)
    {
        for (var current = source; current is not null; current = current is Visual
                 ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
        {
            if (current is not ListBoxItem && current is not DataGridRow) continue;
            var container = (FrameworkElement)current;
            var target = container.DataContext switch
            {
                FavoriteItem favorite => new DropTarget(favorite.Path, favorite.IsDirectory),
                FavoriteDetailsRow row => new DropTarget(row.FullPath, row.IsDirectory),
                FileSystemEntry entry => new DropTarget(entry.FullPath, entry.IsDirectory),
                _ => null
            };
            return (container, target);
        }
        return (null, null);
    }

    private static string[] Paths(IDataObject data) => data.GetDataPresent(DataFormats.FileDrop)
        ? data.GetData(DataFormats.FileDrop) as string[] ?? [] : [];

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (_busy || _disposed) { SetHighlight(null); return; }
        FrameworkElement? highlight = null;
        try
        {
            if (PortableDragSession.FromData(e.Data) is not null)
            {
                var portableHit = FindTarget(e.OriginalSource as DependencyObject);
                var destination = PanelTransferPolicy.Destination(_root, _currentFolder(), portableHit.Target);
                if ((e.AllowedEffects & DragDropEffects.Copy) != 0 && destination is not null && Directory.Exists(destination) && FileCopyService.IsWithin(destination, _root))
                { e.Effects = DragDropEffects.Copy; if (portableHit.Target?.IsDirectory == true) highlight = portableHit.Container; }
                return;
            }
            var paths = Paths(e.Data);
            if (paths.Length == 0) return;
            var hit = FindTarget(e.OriginalSource as DependencyObject);
            if (PanelFileDragSource.Session(e.Data) is { } session)
            {
                var destination = PanelTransferPolicy.Destination(_root, _currentFolder(), hit.Target);
                if (destination is null || !Directory.Exists(destination) || !FileCopyService.IsWithin(destination, _root)
                    || paths.Any(path => Directory.Exists(path) && FileCopyService.IsWithin(destination, path))) return;
                if (PanelTransferPolicy.ActionableSources(paths, destination).Length == 0) return;
                e.Effects = PanelTransferPolicy.Effect(session.Root, _root, e.KeyStates, e.AllowedEffects);
                if (e.Effects != DragDropEffects.None && hit.Target?.IsDirectory == true) highlight = hit.Container;
                return;
            }
            if ((e.AllowedEffects & DragDropEffects.Copy) == 0) return;
            var local = paths.Any(path => FileCopyService.IsWithin(path, _root));
            var external = paths.Any(path => !FileCopyService.IsWithin(path, _root));
            var folder = hit.Target is { IsDirectory: true } target
                && FileCopyService.IsWithin(target.Path, _root) && Directory.Exists(target.Path);
            // Accept blank-space drops so the user can receive the requested guidance.
            if (local || folder || hit.Target is null) e.Effects = DragDropEffects.Copy;
            if (external && folder) highlight = hit.Container;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException
            or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        finally { SetHighlight(highlight); }
    }

    private void OnDragLeave(object sender, DragEventArgs e) => SetHighlight(null);

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        SetHighlight(null);
        if (_busy || _disposed) return;
        try
        {
            if (PortableDragSession.FromData(e.Data) is { } portable)
            {
                var hit = FindTarget(e.OriginalSource as DependencyObject);
                var destination = PanelTransferPolicy.Destination(_root, _currentFolder(), hit.Target);
                if ((e.AllowedEffects & DragDropEffects.Copy) == 0 || destination is null || !Directory.Exists(destination) || !FileCopyService.IsWithin(destination, _root)) return;
                e.Effects = DragDropEffects.Copy; _busy = true;
                try { await portable.CopyToPanelAsync(destination, _lifetime.Token); }
                finally { _busy = false; if (!_disposed) _refresh(destination); }
                return;
            }
            var paths = Paths(e.Data);
            var target = FindTarget(e.OriginalSource as DependencyObject).Target;
            if (PanelFileDragSource.Session(e.Data) is { } session)
            {
                var effect = PanelTransferPolicy.Effect(session.Root, _root, e.KeyStates, e.AllowedEffects);
                if (effect == DragDropEffects.None) return;
                e.Effects = effect;
                await ProcessPanelDropAsync(paths, target, effect == DragDropEffects.Move, session.RefreshSource);
                return;
            }
            if ((e.AllowedEffects & DragDropEffects.Copy) == 0) return;
            e.Effects = DragDropEffects.Copy; // Never request a move from Explorer.
            await ProcessDropAsync(paths, target);
        }
        catch (Exception ex)
        {
            if (!_disposed) _dialogs.Inform(Localization.Format("드롭 처리에 실패했습니다.\n{0}", ex.Message));
        }
    }

    public async Task ProcessPanelDropAsync(IEnumerable<string> paths, DropTarget? target, bool move, Action? refreshSource = null)
    {
        if (_busy || _disposed) return;
        var destination = PanelTransferPolicy.Destination(_root, _currentFolder(), target);
        if (destination is null || !Directory.Exists(destination) || !FileCopyService.IsWithin(destination, _root)) return;
        var sources = PanelTransferPolicy.ActionableSources(paths, destination);
        if (sources.Length == 0) return;
        if (sources.Any(path => Directory.Exists(path) && FileCopyService.IsWithin(destination, path))) return;
        _busy = true;
        try
        {
            var owner = Window.GetWindow(_surface);
            var handle = owner is null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
            await ShellFileOperations.PasteAsync(handle, new(sources, move), destination);
        }
        catch (Exception ex) { if (!_disposed) _dialogs.Inform(Localization.Format("{0}를 완료하지 못했습니다.\n{1}", (move ? Localization.T("이동") : Localization.T("복사")), ex.Message)); }
        finally
        {
            _busy = false;
            if (!_disposed) _refresh(destination);
            refreshSource?.Invoke();
        }
    }

    public async Task ProcessDropAsync(IEnumerable<string> paths, DropTarget? target)
    {
        if (_busy || _disposed) return;
        _busy = true;
        string? destination = null;
        try
        {
            var external = new List<string>();
            using (_favorites.BeginUpdate())
            foreach (var path in paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (FileCopyService.IsWithin(path, _root))
                {
                    if (File.Exists(path) || Directory.Exists(path)) _favorites.Add(path, Directory.Exists(path));
                }
                else external.Add(path);
            }
            if (external.Count == 0) return;
            // Only empty space falls back to the current folder; file items remain invalid.
            if (target is null && _currentFolder() is { } currentFolder)
                target = new DropTarget(currentFolder, true);
            if (target is null)
            {
                _dialogs.Inform(Localization.T("이 외장하드로 복사하려면 폴더 위에 정확히 놓아주세요."));
                return;
            }
            if (!target.IsDirectory) return;
            if (!FileCopyService.IsWithin(target.Path, _root) || !Directory.Exists(target.Path))
                throw new IOException(Localization.T("복사 대상 폴더가 이 드라이브에 없거나 더 이상 존재하지 않습니다."));
            if (!_dialogs.ConfirmCopy(target.Path)) return;
            destination = target.Path;
            var report = await Task.Run(() => new FileCopyService().Copy(external, destination,
                (source, existing) => _surface.Dispatcher.Invoke(() => _disposed
                    ? CopyConflictChoice.Cancel : _dialogs.ResolveConflict(source, existing)), _lifetime.Token));
            if (!_disposed) _dialogs.Inform(Localization.Format("{0}.\n파일 {1}개 복사, 항목 {2}개 건너뜀.\n이미 복사한 항목은 유지됩니다.", (report.Cancelled ? Localization.T("복사를 중단했습니다") : Localization.T("복사가 완료되었습니다")), report.FilesCopied, report.ItemsSkipped));
        }
        catch (Exception ex)
        {
            if (!_disposed) _dialogs.Inform(Localization.Format("복사를 완료하지 못했습니다. 이미 복사한 항목은 유지됩니다.\n{0}", ex.Message));
        }
        finally
        {
            _busy = false;
            if (!_disposed && destination is not null) _refresh(destination);
        }
    }

    private void SetHighlight(FrameworkElement? item)
    {
        if (ReferenceEquals(_highlight, item)) return;
        if (_highlight is not null) SetIsDropTarget(_highlight, false);
        _highlight = item;
        if (item is not null) SetIsDropTarget(item, true);
    }

    public void Dispose()
    {
        _disposed = true;
        _lifetime.Cancel();
        SetHighlight(null);
        _surface.PreviewDragOver -= OnDragOver;
        _surface.PreviewDragEnter -= OnDragOver;
        _surface.PreviewDragLeave -= OnDragLeave;
        _surface.PreviewDrop -= OnDrop;
    }
}

public sealed class DropDialogs(Window owner) : IDropDialogs
{
    public void Inform(string message) => DialogActivation.Show(owner,
        () => MessageBox.Show(owner, message, Localization.T("드래그 앤 드롭"), MessageBoxButton.OK, MessageBoxImage.Information));
    public bool ConfirmCopy(string destination) => DialogActivation.Show(owner,
        () => MessageBox.Show(owner, Localization.Format("'{0}' 폴더로 복사하시겠습니까?", destination),
        Localization.T("파일 복사 확인"), MessageBoxButton.YesNo, MessageBoxImage.Question)) == MessageBoxResult.Yes;
    public CopyConflictChoice ResolveConflict(string source, string target)
    {
        var dialog = new CopyConflictWindow(owner, source, target);
        DialogActivation.Show(owner, () => dialog.ShowDialog());
        return dialog.Choice;
    }
}
