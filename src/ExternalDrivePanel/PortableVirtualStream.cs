using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using static ExternalDrivePanel.PortableDragNative;

namespace ExternalDrivePanel;

/// <summary>No spooling or full-file buffer. Native synchronous calls must originate outside the UI thread.</summary>
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class PortableVirtualStream : IReadStream
{
    private readonly PortableDragSession _session;
    private readonly int _index;
    private readonly SemaphoreSlim _gate = new(1);
    private IPortableReadStream? _handle;
    private long _position;
    private bool _closed, _eof;
    internal PortableVirtualStream(PortableDragSession session, int index) { _session = session; _index = index; }
    private PortableMediaItem Item => _session.Items[_index];
    private void Check()
    {
        _session.Token.ThrowIfCancellationRequested();
        if (_closed || !_session.DropCommitted) throw new COMException("Stream is not available", Abort);
        if (Environment.CurrentManagedThreadId == _session.UiThread)
            throw new COMException("This target must extract files asynchronously off the UI thread.", InvalidFunction);
    }
    private IPortableReadStream Handle()
    {
        if (_handle is not null) return _handle;
        if (_session.Source is not IPortableStreamSource source) throw new NotSupportedException("No streaming backend.");
        _session.TakeHandle();
        try
        {
            _session.HoldStreamingConnection(source);
            _handle = source.OpenReadAsync(Item, _session.Token).GetAwaiter().GetResult();
            if (_position != 0) _handle.SeekAsync(_position, 0, _session.Token).GetAwaiter().GetResult();
            return _handle;
        }
        catch { if (_handle is not null) { _handle.DisposeAsync().AsTask().GetAwaiter().GetResult(); _handle = null; } _session.ReleaseHandle(); throw; }
    }
    private void ReleaseHandle()
    { if (_handle is { } handle) { _handle = null; try { handle.DisposeAsync().AsTask().GetAwaiter().GetResult(); } finally { _session.ReleaseHandle(); } } }
    private int Error(Exception error)
    { _session.FailedItem(_index); return error is OperationCanceledException ? Abort : error.HResult < 0 ? error.HResult : unchecked((int)0x80004005); }
    public int Read(IntPtr destination, uint count, IntPtr read)
    {
        if (read != IntPtr.Zero) Marshal.WriteInt32(read, 0);
        if (count == 0) return 0;
        if (destination == IntPtr.Zero) return unchecked((int)0x80030009);
        _gate.Wait();
        try
        {
            Check(); if (_eof) return 1;
            var buffer = new byte[(int)Math.Min(count, 65536u)]; uint total = 0;
            while (total < count && !_eof)
            {
                var requested = (int)Math.Min((uint)buffer.Length, count - total);
                var fetched = Handle().ReadAsync(buffer, requested, _session.Token).GetAwaiter().GetResult();
                if (fetched < 0 || fetched > requested) throw new InvalidDataException("Invalid stream count.");
                _position = checked(_position + fetched);
                if (Item.Size is { } size && (_position > size || fetched == 0 && _position != size)) throw new InvalidDataException("Device stream size mismatch.");
                if (fetched == 0 || Item.Size == _position)
                {
                    if (fetched > 0 && Handle().ReadAsync(new byte[1], 1, _session.Token).GetAwaiter().GetResult() != 0) throw new InvalidDataException("Device stream exceeds descriptor size.");
                    _eof = true; ReleaseHandle(); _session.ProvidedItem(_index);
                }
                if (fetched > 0) Marshal.Copy(buffer, 0, new IntPtr(checked(destination.ToInt64() + total)), fetched);
                total += (uint)fetched;
            }
            if (read != IntPtr.Zero) Marshal.WriteInt32(read, unchecked((int)total));
            return total < count ? 1 : 0;
        }
        catch (Exception error) { try { ReleaseHandle(); } catch { } return Error(error); }
        finally { _gate.Release(); }
    }
    public int Seek(long offset, uint origin, IntPtr position)
    {
        _gate.Wait();
        try
        {
            if (_closed || _session.Cancelled) return Abort;
            long next = origin switch { 0 => offset, 1 => checked(_position + offset), 2 when Item.Size is { } size => checked(size + offset), _ => -1 };
            if (next < 0) return InvalidFunction;
            // Common metadata-only Seek(0,CUR)/Seek(0,SET) must not open or download a file.
            if (next != _position) { if (_handle is not null) { Check(); next = _handle.SeekAsync(next, 0, _session.Token).GetAwaiter().GetResult(); } _position = next; _eof = false; }
            if (position != IntPtr.Zero) Marshal.WriteInt64(position, _position); return 0;
        }
        catch (Exception error) { return Error(error); }
        finally { _gate.Release(); }
    }
    public int Stat(out STATSTG stat, uint flags)
    {
        stat = new() { type = 2, grfMode = 0, cbSize = Item.Size ?? 0, pwcsName = (flags & 1) == 0 ? _session.Names[_index] : null! };
        if (Item.Size is not null) return 0;
        _gate.Wait();
        try { Check(); stat.cbSize = Handle().LengthAsync(_session.Token).GetAwaiter().GetResult(); return 0; }
        catch (Exception error) { return Error(error); }
        finally { _gate.Release(); }
    }
    public int CopyTo(IStream target, ulong count, IntPtr read, IntPtr written)
    {
        ulong total = 0; var memory = Marshal.AllocCoTaskMem(65536); var fetched = Marshal.AllocCoTaskMem(4); var put = Marshal.AllocCoTaskMem(4);
        try
        {
            while (total < count)
            {
                var hr = Read(memory, (uint)Math.Min(65536ul, count - total), fetched); if (hr < 0) return hr;
                var bytes = Marshal.ReadInt32(fetched); if (bytes == 0) break;
                var buffer = new byte[bytes]; Marshal.Copy(memory, buffer, 0, bytes); target.Write(buffer, bytes, put);
                if (Marshal.ReadInt32(put) != bytes) return unchecked((int)0x8003001D);
                total += (uint)bytes; if (hr == 1) break;
            }
            return total == count ? 0 : 1;
        }
        catch (Exception error) { return Error(error); }
        finally { if (read != IntPtr.Zero) Marshal.WriteInt64(read, (long)total); if (written != IntPtr.Zero) Marshal.WriteInt64(written, (long)total); Marshal.FreeCoTaskMem(memory); Marshal.FreeCoTaskMem(fetched); Marshal.FreeCoTaskMem(put); }
    }
    public int Clone(out IReadStream stream) { stream = null!; try { var clone = _session.NewStream(_index); clone._position = _position; stream = clone; return 0; } catch (Exception error) { return Error(error); } }
    public int Write(IntPtr buffer, uint count, IntPtr written) => AccessDenied;
    public int SetSize(ulong size) => AccessDenied;
    public int Commit(uint flags) => 0;
    public int Revert() => InvalidFunction;
    public int LockRegion(ulong offset, ulong count, uint type) => InvalidFunction;
    public int UnlockRegion(ulong offset, ulong count, uint type) => InvalidFunction;
    internal async Task CloseAsync()
    {
        await _gate.WaitAsync();
        try { if (_closed) return; _closed = true; if (_handle is { } handle) { _handle = null; try { await handle.DisposeAsync(); } finally { _session.ReleaseHandle(); } } }
        finally { _gate.Release(); }
    }
}
