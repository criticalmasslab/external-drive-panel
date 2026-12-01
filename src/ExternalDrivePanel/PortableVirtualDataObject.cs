using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using static ExternalDrivePanel.PortableDragNative;
using IDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace ExternalDrivePanel;

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class PortableVirtualDataObject(PortableDragSession session) : IDataObject, IAsyncCapability
{
    public static readonly short DescriptorFormat = unchecked((short)RegisterClipboardFormat("FileGroupDescriptorW"));
    public static readonly short ContentsFormat = unchecked((short)RegisterClipboardFormat("FileContents"));
    public static readonly short TokenFormat = unchecked((short)RegisterClipboardFormat(InternalFormat));
    private static readonly short Preferred = unchecked((short)RegisterClipboardFormat("Preferred DropEffect"));
    private static readonly short Performed = unchecked((short)RegisterClipboardFormat("Performed DropEffect"));
    private static readonly short Logical = unchecked((short)RegisterClipboardFormat("Logical Performed DropEffect"));
    private static readonly short TargetClsid = unchecked((short)RegisterClipboardFormat("TargetCLSID"));
    private volatile bool _asyncMode = true;
    public static FORMATETC Format(short id, TYMED medium, int index = -1) => new() { cfFormat = id, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = index, tymed = medium };
    public int QueryGetData(ref FORMATETC format)
    {
        if (session.Cancelled || session.IsFinished) return Abort;
        if (format.dwAspect != DVASPECT.DVASPECT_CONTENT || format.ptd != IntPtr.Zero) return FormatError;
        if (format.cfFormat == ContentsFormat)
        {
            if (session.Source is not IPortableStreamSource) return FormatError;
            if (format.lindex < 0 || format.lindex >= session.Items.Count) return IndexError;
            return (format.tymed & TYMED.TYMED_ISTREAM) != 0 ? 0 : MediumError;
        }
        if (format.cfFormat != DescriptorFormat && format.cfFormat != Preferred && format.cfFormat != TokenFormat) return FormatError;
        return format.lindex == -1 && (format.tymed & TYMED.TYMED_HGLOBAL) != 0 ? 0 : FormatError;
    }
    public void GetData(ref FORMATETC format, out STGMEDIUM medium)
    {
        medium = default; Marshal.ThrowExceptionForHR(QueryGetData(ref format));
        if (format.cfFormat == ContentsFormat)
        {
            var stream = session.NewStream(format.lindex);
            medium = new() { tymed = TYMED.TYMED_ISTREAM, unionmember = Marshal.GetComInterfaceForObject(stream, typeof(IReadStream)) }; return;
        }
        var bytes = format.cfFormat == DescriptorFormat ? Descriptors() : format.cfFormat == Preferred ? BitConverter.GetBytes(1) : Encoding.Unicode.GetBytes(session.Id + '\0');
        var memory = GlobalAlloc(0x42, (UIntPtr)bytes.Length);
        if (memory == IntPtr.Zero) throw new OutOfMemoryException();
        var pointer = GlobalLock(memory);
        if (pointer == IntPtr.Zero) { var failed = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = memory }; ReleaseStgMedium(ref failed); throw new OutOfMemoryException(); }
        try { Marshal.Copy(bytes, 0, pointer, bytes.Length); } finally { GlobalUnlock(memory); }
        medium = new() { tymed = TYMED.TYMED_HGLOBAL, unionmember = memory };
    }
    private byte[] Descriptors()
    {
        var bytes = new byte[checked(4 + 592 * session.Items.Count)]; BitConverter.GetBytes(session.Items.Count).CopyTo(bytes, 0);
        for (var i = 0; i < session.Items.Count; i++)
        {
            var offset = 4 + i * 592; var item = session.Items[i]; uint flags = 0x80004004;
            if (item.Size is { } size && size >= 0)
            { flags |= 0x40; BitConverter.GetBytes((uint)((ulong)size >> 32)).CopyTo(bytes, offset + 64); BitConverter.GetBytes((uint)size).CopyTo(bytes, offset + 68); }
            BitConverter.GetBytes(flags).CopyTo(bytes, offset); BitConverter.GetBytes(0x80u).CopyTo(bytes, offset + 36);
            Encoding.Unicode.GetBytes(session.Names[i] + '\0').CopyTo(bytes, offset + 72);
        }
        return bytes;
    }
    public void SetData(ref FORMATETC format, ref STGMEDIUM medium, bool release)
    {
        if (format.tymed != TYMED.TYMED_HGLOBAL || medium.tymed != TYMED.TYMED_HGLOBAL) throw new COMException("Unsupported result medium", MediumError);
        var required = format.cfFormat == TargetClsid ? 16ul : 4ul;
        if (GlobalSize(medium.unionmember).ToUInt64() < required) throw new COMException("Incomplete result medium", MediumError);
        var pointer = GlobalLock(medium.unionmember);
        if (pointer == IntPtr.Zero) throw new COMException("Invalid result medium", MediumError);
        try
        {
            if (format.cfFormat == TargetClsid)
            {
                var target = Marshal.PtrToStructure<Guid>(pointer);
                if (target == new Guid("645FF040-5081-101B-9F08-00AA002F954E"))
                { session.Cancel(); throw new COMException("Recycle Bin is not a copy destination.", AccessDenied); }
            }
            else if (format.cfFormat == Performed || format.cfFormat == Logical)
            {
                // A target's MOVE/delete notification can never cause a device mutation.
                if (Marshal.ReadInt32(pointer) is not (0 or 1)) session.Cancel();
            }
            else throw new COMException("Unsupported data", FormatError);
        }
        finally { GlobalUnlock(medium.unionmember); }
        if (release) { ReleaseStgMedium(ref medium); medium = default; }
    }
    public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
    {
        if (direction != DATADIR.DATADIR_GET) throw new COMException("Get only", unchecked((int)0x80004001));
        return new Formats([Format(DescriptorFormat, TYMED.TYMED_HGLOBAL), Format(ContentsFormat, TYMED.TYMED_ISTREAM, 0), Format(Preferred, TYMED.TYMED_HGLOBAL), Format(TokenFormat, TYMED.TYMED_HGLOBAL)]);
    }
    public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new COMException("Unsupported", unchecked((int)0x80004001));
    public int GetCanonicalFormatEtc(ref FORMATETC input, out FORMATETC output) { output = input; output.ptd = IntPtr.Zero; return 0x40130; }
    public int DAdvise(ref FORMATETC format, ADVF flags, IAdviseSink sink, out int connection) { connection = 0; return unchecked((int)0x80040003); }
    public void DUnadvise(int connection) => throw new COMException("No advisory connections", unchecked((int)0x80040003));
    public int EnumDAdvise(out IEnumSTATDATA enumerator) { enumerator = null!; return unchecked((int)0x80040003); }
    public void SetAsyncMode(bool async) => _asyncMode = async;
    public void GetAsyncMode(out bool async) => async = _asyncMode;
    public void StartOperation(IntPtr reserved) { if (!_asyncMode) throw new COMException("Async disabled", InvalidFunction); session.StartAsync(); }
    public void InOperation(out bool active) => active = session.AsyncActive;
    public void EndOperation(int result, IntPtr reserved, uint effects) => session.EndAsync(result, effects);

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class Formats(FORMATETC[] formats) : IEnumFORMATETC
    {
        private int _position;
        public int Next(int count, FORMATETC[] output, int[]? fetched)
        { var n = Math.Min(Math.Min(count, output.Length), formats.Length - _position); Array.Copy(formats, _position, output, 0, n); _position += n; if (fetched is { Length: > 0 }) fetched[0] = n; return n == count ? 0 : 1; }
        public int Skip(int count) { var n = Math.Min(count, formats.Length - _position); _position += n; return n == count ? 0 : 1; }
        public int Reset() { _position = 0; return 0; }
        public void Clone(out IEnumFORMATETC clone) => clone = new Formats(formats) { _position = _position };
    }
}
