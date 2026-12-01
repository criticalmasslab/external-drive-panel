using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ExternalDrivePanel;
using static ExternalDrivePanel.PortableDragNative;
using NativeDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

internal static class DragTests
{
    private static int _checks;
    private static void Check(bool value, string message) { _checks++; if (!value) throw new InvalidOperationException(message); }
    internal static async Task<int> Run(string root)
    {
        var source = new Source(); var items = source.Items;
        var originalHashes = Enumerable.Range(0, 4).Select(i => Convert.ToHexString(SHA256.HashData(source.Payload(i)))).ToArray();
        PortableDragSession Session(IReadOnlyList<PortableMediaItem>? selected = null) => new(source, selected ?? items,
            async (chosen, destination, token) => await new PortableMediaTransfer(source).CopyAsync(chosen, destination, PortableConflictChoice.KeepBoth, null, token));
        var session = Session(); var data = new PortableVirtualDataObject(session);
        var format = PortableVirtualDataObject.Format(15, TYMED.TYMED_HGLOBAL);
        Check(data.QueryGetData(ref format) < 0, "never advertises fake CF_HDROP paths");
        format = PortableVirtualDataObject.Format(PortableVirtualDataObject.DescriptorFormat, TYMED.TYMED_HGLOBAL);
        data.GetData(ref format, out var descriptor); var pointer = GlobalLock(descriptor.unionmember);
        try { Check(Marshal.ReadInt32(pointer) == 4 && Marshal.PtrToStringUni(pointer + 4 + 72) == "single.jpg", "Unicode FILEGROUPDESCRIPTOR contains frozen names"); }
        finally { GlobalUnlock(descriptor.unionmember); ReleaseStgMedium(ref descriptor); }
        Check(source.Opens == 0 && source.Bytes == 0, "drag data creation does not read originals");
        var dropSource = new PortableFileDragSource.CopyDropSource(session);
        var dropPointer = Marshal.GetComInterfaceForObject(dropSource, typeof(IDropSource));
        try { Check(dropPointer != IntPtr.Zero && dropSource.QueryContinueDrag(false, 5) == 0 && dropSource.QueryContinueDrag(true, 1) == 0x40101, "native drop source preserves COPY with Shift and cancels ESC"); }
        finally { Marshal.Release(dropPointer); }
        var unknown = Marshal.GetIUnknownForObject(data); var asyncIid = typeof(IAsyncCapability).GUID;
        try { var queried = Marshal.QueryInterface(unknown, in asyncIid, out var capability); Check(queried == 0, "real COM exposes async extraction interface"); Marshal.Release(capability); }
        finally { Marshal.Release(unknown); }
        var duplicate = Session([items[0], items[0] with { Id = "copy" }]);
        Check(duplicate.Names.SequenceEqual(["single.jpg", "single (1).jpg"]), "duplicate source names are unambiguous"); duplicate.DragEnded(false); await duplicate.Completion;
        format = PortableVirtualDataObject.Format(PortableVirtualDataObject.ContentsFormat, TYMED.TYMED_ISTREAM, 4);
        Check(data.QueryGetData(ref format) == IndexError, "invalid FileContents index rejected");
        data.StartOperation(IntPtr.Zero); session.CommitDrop();
        for (var index = 0; index < items.Length; index++)
        {
            format = PortableVirtualDataObject.Format(PortableVirtualDataObject.ContentsFormat, TYMED.TYMED_ISTREAM, index); data.GetData(ref format, out var medium);
            var stream = (IReadStream)Marshal.GetObjectForIUnknown(medium.unionmember);
            stream.Stat(out var stat, 1); Check(stat.cbSize == source.Payload(index).Length, "stream Stat size");
            var copy = await Task.Run(() => Consume(stream, 200000));
            Check(copy.SequenceEqual(source.Payload(index)), "JPEG/HEIC/MOV/MP4 native stream bytes match");
            Check(stream.Seek(0, 0, IntPtr.Zero) == 0, "lazy seek reset");
            var replay = await Task.Run(() => Consume(stream, 31777)); Check(replay.SequenceEqual(copy), "seek/repeated request preserves bytes");
            ReleaseStgMedium(ref medium);
        }
        Check(session.Provided == 4 && session.Failed == 0 && source.MaxRead <= 65536 && source.HeldConnections == 1, "bounded reads and one held connection across all file requests");
        session.DragEnded(true); Check(!session.IsFinished, "async data survives DoDragDrop returning"); data.EndOperation(0, IntPtr.Zero, 1); await session.Completion;
        Check(source.OpenHandles == 0 && source.HeldConnections == 0, "EndOperation releases all source handles and held connection");

        var prohibited = Session([items[0]]); var prohibitedData = new PortableVirtualDataObject(prohibited);
        format = PortableVirtualDataObject.Format(PortableVirtualDataObject.DescriptorFormat, TYMED.TYMED_HGLOBAL); prohibitedData.GetData(ref format, out var binMedium);
        pointer = GlobalLock(binMedium.unionmember); Marshal.StructureToPtr(new Guid("645FF040-5081-101B-9F08-00AA002F954E"), pointer, false); GlobalUnlock(binMedium.unionmember);
        format = PortableVirtualDataObject.Format(unchecked((short)RegisterClipboardFormat("TargetCLSID")), TYMED.TYMED_HGLOBAL);
        var rejectedBin = false;
        try { prohibitedData.SetData(ref format, ref binMedium, false); } catch (COMException error) { rejectedBin = error.HResult == AccessDenied; }
        finally { ReleaseStgMedium(ref binMedium); prohibited.DragEnded(false); await prohibited.Completion; }
        Check(rejectedBin && prohibited.Cancelled, "Recycle Bin target is rejected without any device mutation");

        var metadataClock = System.Diagnostics.Stopwatch.StartNew(); var opensBeforeMetadata = source.Opens;
        var many = Session(Enumerable.Range(0, 5000).Select(i => items[0] with { Id = i.ToString() }).ToArray()); var manyData = new PortableVirtualDataObject(many);
        format = PortableVirtualDataObject.Format(PortableVirtualDataObject.DescriptorFormat, TYMED.TYMED_HGLOBAL); manyData.GetData(ref format, out var manyMedium); ReleaseStgMedium(ref manyMedium);
        metadataClock.Stop(); Check(many.Names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 5000 && source.Opens == opensBeforeMetadata, "5000 duplicate names are bounded metadata-only descriptors");
        Console.WriteLine($"5000-file drag metadata: {metadataClock.Elapsed.TotalMilliseconds:F1}ms, descriptor 2960004 bytes, no original reads."); many.DragEnded(false); await many.Completion;

        var interrupted = Session([items[2]]); interrupted.CommitDrop(); var interruptedData = new PortableVirtualDataObject(interrupted);
        format = PortableVirtualDataObject.Format(PortableVirtualDataObject.ContentsFormat, TYMED.TYMED_ISTREAM, 0); interruptedData.GetData(ref format, out var interruptedMedium);
        var interruptedStream = (IReadStream)Marshal.GetObjectForIUnknown(interruptedMedium.unionmember);
        Check(await Task.Run(() => { var p = Marshal.AllocCoTaskMem(65536); try { var first = interruptedStream.Read(p, 65536, IntPtr.Zero); source.Disconnected = true; return first == 0 && interruptedStream.Read(p, 65536, IntPtr.Zero) < 0; } finally { Marshal.FreeCoTaskMem(p); } }), "external stream fails when device disconnects mid-file");
        source.Disconnected = false; ReleaseStgMedium(ref interruptedMedium); interrupted.DragEnded(true); await interrupted.Completion;
        Check(interrupted.Provided == 0 && interrupted.Failed == 1 && source.OpenHandles == 0, "interrupted stream never reports success and releases handle");

        var ui = Session([items[0]]); ui.CommitDrop(); var uiData = new PortableVirtualDataObject(ui);
        format = PortableVirtualDataObject.Format(PortableVirtualDataObject.ContentsFormat, TYMED.TYMED_ISTREAM, 0); uiData.GetData(ref format, out var uiMedium);
        var uiStream = (IReadStream)Marshal.GetObjectForIUnknown(uiMedium.unionmember); var memory = Marshal.AllocCoTaskMem(1);
        try { var opens = source.Opens; Check(uiStream.Read(memory, 1, IntPtr.Zero) == InvalidFunction && source.Opens == opens, "UI-thread file download is rejected"); }
        finally { Marshal.FreeCoTaskMem(memory); ReleaseStgMedium(ref uiMedium); ui.DragEnded(false); await ui.Completion; }

        var cancelled = Session(); cancelled.DragEnded(false); await cancelled.Completion; Check(cancelled.Cancelled && source.OpenHandles == 0, "ESC/unsupported target has no download or leaked handle");
        var failed = Session([items[0] with { Size = 999 }]); failed.CommitDrop();
        var failData = new PortableVirtualDataObject(failed); format = PortableVirtualDataObject.Format(PortableVirtualDataObject.ContentsFormat, TYMED.TYMED_ISTREAM, 0); failData.GetData(ref format, out var failMedium);
        var failStream = (IReadStream)Marshal.GetObjectForIUnknown(failMedium.unionmember);
        Check(await Task.Run(() => ReadFailure(failStream)), "short stream is an error, never successful EOF");
        ReleaseStgMedium(ref failMedium); failed.DragEnded(true); await failed.Completion; Check(failed.Failed == 1 && failed.Provided == 0, "failed file never counted as provided");

        var panel = Session(); var target = Path.Combine(root, "portable-drag-panel"); Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Combine(target, "single.jpg"), "preserve existing");
        var result = await panel.CopyToPanelAsync(target, default); panel.DragEnded(true); await panel.Completion;
        Check(result is { Copied: 4, Failed: 0 } && result.Results.All(r => r.Status == "Verified" && r.Sha256 is not null), "internal multi-copy uses existing SHA256 verification");
        Check(await File.ReadAllTextAsync(Path.Combine(target, "single.jpg")) == "preserve existing", "existing destination file preserved");
        Check(result!.Results.All(r => File.ReadAllBytes(r.Destination!).SequenceEqual(source.Payload(Array.FindIndex(items, i => i.Name == r.Name)))) , "internal copies match all four originals");
        source.Disconnected = true; var disconnected = Session(); var result2 = await disconnected.CopyToPanelAsync(Path.Combine(root, "drag-disconnect"), default); disconnected.DragEnded(true); await disconnected.Completion;
        Check(result2 is { Copied: 0, Failed: 4 } && !Directory.EnumerateFiles(Path.Combine(root, "drag-disconnect"), "*.partial").Any(), "disconnect reports failure and cleans owned partial files"); source.Disconnected = false;
        source.FailCopyId = 1; var partial = Session(items[..2]); var partialResult = await partial.CopyToPanelAsync(Path.Combine(root, "drag-partial"), default); partial.DragEnded(true); await partial.Completion;
        Check(partialResult is { Copied: 1, Failed: 1 } && !Directory.EnumerateFiles(Path.Combine(root, "drag-partial"), "*.partial").Any(), "mixed success/failure retains completed verified file only"); source.FailCopyId = -1;
        var huge = Session([items[0] with { Id = "large", Name = "large.mp4", Size = (long)uint.MaxValue + 2 }]); var hugeData = new PortableVirtualDataObject(huge);
        format = PortableVirtualDataObject.Format(PortableVirtualDataObject.DescriptorFormat, TYMED.TYMED_HGLOBAL); hugeData.GetData(ref format, out var hugeMedium); pointer = GlobalLock(hugeMedium.unionmember);
        try { Check(Marshal.ReadInt32(pointer + 4 + 64) == 1 && Marshal.ReadInt32(pointer + 4 + 68) == 1, ">4GiB descriptor uses high/low size without media allocation"); }
        finally { GlobalUnlock(hugeMedium.unionmember); ReleaseStgMedium(ref hugeMedium); huge.DragEnded(false); await huge.Completion; }

        await ShellDrop(source, Path.Combine(root, "native-shell-drop"));
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (Directory.Exists(desktop))
        {
            var prefix = "EDP-DragTest-" + Guid.NewGuid().ToString("N") + "-";
            var desktopItems = source.Items.Select(i => i with { Name = prefix + i.Name }).ToArray();
            try { await ShellDrop(source, desktop, desktopItems); }
            finally { foreach (var item in desktopItems) { var path = Path.Combine(desktop, item.Name); if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(source.Payload(int.Parse(item.Id)))) File.Delete(path); } }
        }
        else Console.WriteLine("SKIP desktop Shell target: desktop directory unavailable");
        Check(Enumerable.Range(0, 4).All(i => Convert.ToHexString(SHA256.HashData(source.Payload(i))) == originalHashes[i]), "all synthetic original hashes remain unchanged");
        Check(!FileOperationRegistry.IsBusy() && source.OpenHandles == 0 && source.HeldConnections == 0, "all drag lifetimes leave registry/handles idle");
        Console.WriteLine($"PASS portable virtual drag: {_checks} checks; source originals unchanged; no disk spool; synthetic payload {source.TotalPayloadBytes} bytes."); return _checks;
    }
    private static bool ReadFailure(IReadStream stream) { var p = Marshal.AllocCoTaskMem(4096); try { return stream.Read(p, 4096, IntPtr.Zero) < 0; } finally { Marshal.FreeCoTaskMem(p); } }
    [STAThread]
    internal static int Interactive(bool shell = false)
    {
        var root = Path.Combine(Path.GetTempPath(), "EDP-PortableDragGui-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; var source = new Source();
        app.Startup += (_, _) =>
        {
            var settings = new GlobalViewSettings(); settings.Restore(new GlobalViewConfig { IconSize = 48, ViewMode = GlobalViewMode.Icon });
            var window = new DrivePanelWindow(new PortableDeviceInfo("drag", "Synthetic iPhone drag"), source, settings) { Title = "EDP virtual drag source — synthetic", ShowInTaskbar = true, AllowsTransparency = shell, Topmost = shell };
            ((System.Windows.Controls.Button)window.FindName("ViewModeButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            if (shell)
            {
                window.Background = System.Windows.Media.Brushes.Transparent;
                ((FrameworkElement)window.Content).Clip = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, 550, 650));
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", root) { UseShellExecute = true });
            }
            window.SetPlacement(new(80, 100, 1500, 650)); window.Show();
            var destination = new DrivePanelWindow(root, "Synthetic drag destination", settings, new EjectService()) { Title = "EDP virtual drag destination — synthetic", ShowInTaskbar = true, Topmost = true };
            if (!shell) { destination.SetPlacement(new(800, 100, 640, 650)); destination.Show(); }
            window.Closed += async (_, _) => { await destination.PrepareForShutdownAsync(); destination.Close(); app.Shutdown(); };
            Console.WriteLine("GUI synthetic destination: " + root);
        };
        app.Run();
        var originalNames = source.Items.Select(i => i.Name).ToArray();
        foreach (var file in Directory.EnumerateFiles(root))
        {
            var name = Path.GetFileName(file); var index = Array.FindIndex(originalNames, n => Path.GetFileNameWithoutExtension(name).StartsWith(Path.GetFileNameWithoutExtension(n), StringComparison.Ordinal) && Path.GetExtension(name) == Path.GetExtension(n));
            if (index >= 0 && File.ReadAllBytes(file).SequenceEqual(source.Payload(index))) File.Delete(file);
        }
        if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        Console.WriteLine("GUI fixture finished; generated matching files cleaned. Source payload " + source.TotalPayloadBytes + " bytes. Handles " + source.OpenHandles);
        return 0;
    }
    private static byte[] Consume(IReadStream stream, int block)
    {
        using var result = new MemoryStream(); var p = Marshal.AllocCoTaskMem(block); var n = Marshal.AllocCoTaskMem(4);
        try
        {
            while (true)
            {
                var hr = stream.Read(p, (uint)block, n); Marshal.ThrowExceptionForHR(hr); var count = Marshal.ReadInt32(n);
                if (count > 0) { var bytes = new byte[count]; Marshal.Copy(p, bytes, 0, count); result.Write(bytes); }
                if (hr == 1 || count == 0) return result.ToArray();
            }
        }
        finally { Marshal.FreeCoTaskMem(p); Marshal.FreeCoTaskMem(n); }
    }
    private static async Task ShellDrop(Source source, string path, PortableMediaItem[]? selected = null)
    {
        var items = selected ?? source.Items;
        Directory.CreateDirectory(path); var session = new PortableDragSession(source, items, (_, _, _) => throw new InvalidOperationException("External target must consume streams"));
        var data = new PortableVirtualDataObject(session); var iid = typeof(IShellItem).GUID;
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var folder));
        var handler = new Guid("3981E225-F559-11D3-8E3A-00C04F6837D5"); var dropIid = typeof(IDropTarget).GUID;
        Marshal.ThrowExceptionForHR(folder.BindToHandler(IntPtr.Zero, ref handler, ref dropIid, out var pointer));
        var drop = (IDropTarget)Marshal.GetObjectForIUnknown(pointer); Marshal.Release(pointer);
        try
        {
            uint effect = 1; Marshal.ThrowExceptionForHR(drop.DragEnter(data, 1, new(), ref effect)); Check(effect == 1, "Windows Shell folder accepts COPY virtual files");
            session.CommitDrop(); effect = 1; Marshal.ThrowExceptionForHR(drop.Drop(data, 0, new(), ref effect));
            session.DragEnded(effect == 1);
            await session.Completion.WaitAsync(TimeSpan.FromSeconds(20));
            Check(session.Provided == 4 && session.Failed == 0, "real Shell folder drop handler consumed all four IStreams");
            Check(items.Select((item, index) => File.Exists(Path.Combine(path, item.Name)) && File.ReadAllBytes(Path.Combine(path, item.Name)).SequenceEqual(source.Payload(index))).All(v => v), "Shell-created destination files independently match bytes");
        }
        finally { Marshal.ReleaseComObject(drop); Marshal.ReleaseComObject(folder); if (!session.IsFinished) { session.Cancel(); session.DragEnded(false); await session.Completion; } }
    }
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClipboardFormat(string format);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string path, IntPtr bind, ref Guid iid, out IShellItem item);
    [StructLayout(LayoutKind.Sequential)] public struct PointL { public int X, Y; }
    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTarget
    {
        [PreserveSig] int DragEnter(NativeDataObject data, uint keys, PointL point, ref uint effect);
        [PreserveSig] int DragOver(uint keys, PointL point, ref uint effect);
        [PreserveSig] int DragLeave();
        [PreserveSig] int Drop(NativeDataObject data, uint keys, PointL point, ref uint effect);
    }
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem { [PreserveSig] int BindToHandler(IntPtr bind, ref Guid handler, ref Guid iid, out IntPtr result); }

    internal sealed class Source : IPortableMediaSource, IPortableStreamSource
    {
        private readonly byte[][] _data = [new byte[] { 0xff, 0xd8, 0xff, 1, 2, 3, 4, 5 }, "\0\0\0\u0018ftypheicSYNTHETIC"u8.ToArray(), Enumerable.Range(0, 131089).Select(i => (byte)i).ToArray(), "\0\0\0\u0018ftypisomSYNTHETIC"u8.ToArray()];
        internal PortableMediaItem[] Items => new[] { "single.jpg", "second.heic", "movie.mov", "video.mp4" }.Select((name, i) => new PortableMediaItem("drag", i.ToString(), "DEVICE", name, false, _data[i].Length, null)).ToArray();
        internal int Opens, Bytes, OpenHandles, MaxRead, HeldConnections; internal bool Disconnected; internal int FailCopyId = -1;
        internal int TotalPayloadBytes => _data.Sum(b => b.Length);
        internal byte[] Payload(int index) => _data[index];
        public Task<IReadOnlyList<PortableDeviceInfo>> GetDevicesAsync(CancellationToken c = default) => Task.FromResult<IReadOnlyList<PortableDeviceInfo>>([new("drag", "Synthetic iPhone drag")]);
        public Task<PortableMediaPage> ReadPageAsync(string d, string p, int o, CancellationToken c) => Task.FromResult(new PortableMediaPage(Items, 4, false));
        public Task<byte[]?> ReadThumbnailAsync(PortableMediaItem item, CancellationToken c) => Task.FromResult<byte[]?>(null);
        public async Task<long> CopyToAsync(PortableMediaItem item, Stream destination, IProgress<long>? progress, CancellationToken c)
        { CheckDevice(c); if (int.Parse(item.Id) == FailCopyId) throw new IOException("Synthetic per-file failure"); var bytes = _data[int.Parse(item.Id)]; await destination.WriteAsync(bytes, c); progress?.Report(bytes.Length); return bytes.Length; }
        private void CheckDevice(CancellationToken c) { c.ThrowIfCancellationRequested(); if (Disconnected) throw new COMException("Synthetic disconnect", unchecked((int)0x8007048F)); }
        public Task<IPortableReadStream> OpenReadAsync(PortableMediaItem item, CancellationToken c)
        { CheckDevice(c); Interlocked.Increment(ref Opens); Interlocked.Increment(ref OpenHandles); return Task.FromResult<IPortableReadStream>(new Reader(this, _data[int.Parse(item.Id)])); }
        public Task<IAsyncDisposable?> HoldReadSessionAsync(string device, CancellationToken c)
        { CheckDevice(c); Interlocked.Increment(ref HeldConnections); return Task.FromResult<IAsyncDisposable?>(new Held(this)); }
        private sealed class Held(Source owner) : IAsyncDisposable
        { public ValueTask DisposeAsync() { Interlocked.Decrement(ref owner.HeldConnections); return ValueTask.CompletedTask; } }
        private sealed class Reader(Source owner, byte[] bytes) : IPortableReadStream
        {
            private int _position; private bool _closed;
            public async Task<int> ReadAsync(byte[] buffer, int count, CancellationToken c)
            { owner.CheckDevice(c); await Task.Delay(1, c); var n = Math.Min(count, bytes.Length - _position); Array.Copy(bytes, _position, buffer, 0, n); _position += n; owner.Bytes += n; owner.MaxRead = Math.Max(owner.MaxRead, count); return n; }
            public Task<long> SeekAsync(long offset, int origin, CancellationToken c) { owner.CheckDevice(c); _position = checked((int)offset); return Task.FromResult(offset); }
            public Task<long> LengthAsync(CancellationToken c) => Task.FromResult((long)bytes.Length);
            public ValueTask DisposeAsync() { if (!_closed) { _closed = true; Interlocked.Decrement(ref owner.OpenHandles); } return ValueTask.CompletedTask; }
        }
    }
}
