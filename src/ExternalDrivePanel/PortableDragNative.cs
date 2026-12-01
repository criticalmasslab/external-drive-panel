using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using DataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace ExternalDrivePanel;

public static class PortableDragNative
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern ushort RegisterClipboardFormat(string format);
    [DllImport("kernel32.dll")] internal static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
    [DllImport("kernel32.dll")] internal static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] internal static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] internal static extern UIntPtr GlobalSize(IntPtr memory);
    [DllImport("ole32.dll")] public static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("ole32.dll", PreserveSig = true)] internal static extern int DoDragDrop(DataObject data, IDropSource source, uint allowed, out uint effect);
    public const int FormatError = unchecked((int)0x80040064), MediumError = unchecked((int)0x80040069), IndexError = unchecked((int)0x80040068);
    public const int Abort = unchecked((int)0x80004004), AccessDenied = unchecked((int)0x80030005), InvalidFunction = unchecked((int)0x80030001);
    public const string InternalFormat = "ExternalDeskPanel.PortableDrag.v1";
    [ComVisible(true), Guid("00000121-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IDropSource
    {
        [PreserveSig] int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escape, uint keys);
        [PreserveSig] int GiveFeedback(uint effect);
    }
    [ComVisible(true), Guid("3D8B0590-F691-11D2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAsyncCapability
    {
        void SetAsyncMode([MarshalAs(UnmanagedType.Bool)] bool async);
        void GetAsyncMode([MarshalAs(UnmanagedType.Bool)] out bool async);
        void StartOperation(IntPtr reserved);
        void InOperation([MarshalAs(UnmanagedType.Bool)] out bool active);
        void EndOperation(int result, IntPtr reserved, uint effects);
    }
    // Preserve S_FALSE on partial reads. Native pointers bound each Read to the caller's actual buffer.
    [ComVisible(true), Guid("0000000C-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IReadStream
    {
        [PreserveSig] int Read(IntPtr buffer, uint count, IntPtr read);
        [PreserveSig] int Write(IntPtr buffer, uint count, IntPtr written);
        [PreserveSig] int Seek(long offset, uint origin, IntPtr position);
        [PreserveSig] int SetSize(ulong size);
        [PreserveSig] int CopyTo(IStream target, ulong count, IntPtr read, IntPtr written);
        [PreserveSig] int Commit(uint flags);
        [PreserveSig] int Revert();
        [PreserveSig] int LockRegion(ulong offset, ulong count, uint type);
        [PreserveSig] int UnlockRegion(ulong offset, ulong count, uint type);
        [PreserveSig] int Stat(out STATSTG stat, uint flags);
        [PreserveSig] int Clone(out IReadStream stream);
    }
}
