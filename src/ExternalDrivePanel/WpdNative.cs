using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace ExternalDrivePanel;

// Read-only subset; vtable order and PROPERTYKEYs from Microsoft's PortableDeviceApi.h,
// PortableDeviceTypes.h and PortableDevice.h. Unused methods deliberately have no callers.
public static class WpdNative
{
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct Key(string format, uint id)
    { public readonly Guid Format = new(format); public readonly uint Id = id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct Variant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public long Number;
        [FieldOffset(8)] public double Date;
        [FieldOffset(8)] public IntPtr Pointer;
    }
    private const string ObjectFormat = "EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C";
    private const string ClientFormat = "204D9F0C-2292-4080-9F42-40664E70F859";
    internal static readonly Key ObjectId = new(ObjectFormat, 2), Name = new(ObjectFormat, 4), ContentType = new(ObjectFormat, 7),
        Size = new(ObjectFormat, 11), OriginalName = new(ObjectFormat, 12), Created = new(ObjectFormat, 18), CanDelete = new(ObjectFormat, 26),
        ClientName = new(ClientFormat, 2), ClientMajor = new(ClientFormat, 3), DesiredAccess = new(ClientFormat, 9), ShareMode = new(ClientFormat, 10),
        DefaultResource = new("E81E79BE-34F0-41BF-B53F-F1A06AE87842", 0),
        ThumbnailResource = new("C7C407BA-98FA-46B5-9960-23FEC124CFDE", 0);
    internal static readonly Guid Folder = new("27E2E392-A111-48E0-AB0C-E17705A05F85"),
        Functional = new("99ED0160-17FF-4C44-9D98-1D7A6F941921");
    internal static T Create<T>(string clsid) => (T)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(clsid), true)!)!;
    internal static void Release(object? obj) { if (obj is not null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj); }
    internal static void ConfigureReadOnlyClient(Values client)
    {
        client.SetStringValue(ClientName, "External Drive Panel"); client.SetUnsignedIntegerValue(ClientMajor, 1);
        client.SetUnsignedIntegerValue(DesiredAccess, 0x80000000);
        client.SetUnsignedIntegerValue(ShareMode, 3);
    }
    [DllImport("ole32.dll")] internal static extern int PropVariantClear(ref Variant value);
    [DllImport("ole32.dll")] internal static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] internal static extern void OleUninitialize();

    [ComImport, Guid("a1567595-4c2f-4574-a6fa-ecef917b9a40"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface Manager
    {
        void GetDevices(IntPtr ids, ref uint count);
        void RefreshDeviceList();
        void GetDeviceFriendlyName([MarshalAs(UnmanagedType.LPWStr)] string id, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder? name, ref uint count);
        void GetDeviceDescription([MarshalAs(UnmanagedType.LPWStr)] string id, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder? name, ref uint count);
        void GetDeviceManufacturer([MarshalAs(UnmanagedType.LPWStr)] string id, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder? name, ref uint count);
    }
    [ComImport, Guid("625e2df8-6392-4cf0-9ad1-3cfa5f17775c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface Device
    {
        void Open([MarshalAs(UnmanagedType.LPWStr)] string id, Values client);
        void SendCommand(uint flags, Values parameters, out Values results);
        void Content(out Content content);
        void Capabilities(out IntPtr capabilities);
        void Cancel();
        void Close();
    }
    [ComImport, Guid("6a96ed84-7c73-4480-9938-bf5af477d426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface Content
    {
        void EnumObjects(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string parent, IntPtr filter, out ObjectIds ids);
        void Properties(out Properties properties);
        void Transfer(out Resources resources);
    }
    [ComImport, Guid("10ece955-cf41-4728-bfa0-41eedf1bbf19"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ObjectIds
    {
        [PreserveSig] int Next(uint count, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 0)] string[] ids, ref uint fetched);
        void Skip(uint count);
        void Reset();
        void Clone(out ObjectIds clone);
        void Cancel();
    }
    [ComImport, Guid("7f6d695c-03df-4439-a809-59266beee3a6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface Properties
    {
        void GetSupportedProperties([MarshalAs(UnmanagedType.LPWStr)] string id, out Keys keys);
        void GetPropertyAttributes([MarshalAs(UnmanagedType.LPWStr)] string id, in Key key, out Values attributes);
        void GetValues([MarshalAs(UnmanagedType.LPWStr)] string id, Keys keys, out Values values);
    }
    [ComImport, Guid("fd8878ac-d841-4d17-891c-e6829cdb6934"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface Resources
    {
        void GetSupportedResources([MarshalAs(UnmanagedType.LPWStr)] string id, out Keys keys);
        void GetResourceAttributes([MarshalAs(UnmanagedType.LPWStr)] string id, in Key key, out Values values);
        void GetStream([MarshalAs(UnmanagedType.LPWStr)] string id, in Key key, uint mode, ref uint optimalSize, out IStream stream);
    }
    [ComImport, Guid("dada2357-e0ad-492e-98db-dd61c53ba353"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface Keys
    {
        void GetCount(out uint count);
        void GetAt(uint index, out Key key);
        void Add(in Key key);
        void Clear();
        void RemoveAt(uint index);
    }
    [ComImport, Guid("6848f6f2-3155-4f86-b6f5-263eeeab3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface Values
    {
        void GetCount(out uint count);
        void GetAt(uint index, IntPtr key, IntPtr value);
        void SetValue(in Key key, in Variant value);
        [PreserveSig] int GetValue(in Key key, out Variant value);
        void SetStringValue(in Key key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [PreserveSig] int GetStringValue(in Key key, [MarshalAs(UnmanagedType.LPWStr)] out string? value);
        void SetUnsignedIntegerValue(in Key key, uint value);
        [PreserveSig] int GetUnsignedIntegerValue(in Key key, out uint value);
        void SetSignedIntegerValue(in Key key, int value);
        void GetSignedIntegerValue(in Key key, out int value);
        void SetUnsignedLargeIntegerValue(in Key key, ulong value);
        [PreserveSig] int GetUnsignedLargeIntegerValue(in Key key, out ulong value);
        void SetSignedLargeIntegerValue(in Key key, long value);
        void GetSignedLargeIntegerValue(in Key key, out long value);
        void SetFloatValue(in Key key, float value);
        void GetFloatValue(in Key key, out float value);
        void SetErrorValue(in Key key, int value);
        void GetErrorValue(in Key key, out int value);
        void SetKeyValue(in Key key, in Key value);
        void GetKeyValue(in Key key, out Key value);
        void SetBoolValue(in Key key, [MarshalAs(UnmanagedType.Bool)] bool value);
        [PreserveSig] int GetBoolValue(in Key key, [MarshalAs(UnmanagedType.Bool)] out bool value);
        void SetIUnknownValue(in Key key, IntPtr value);
        void GetIUnknownValue(in Key key, out IntPtr value);
        void SetGuidValue(in Key key, in Guid value);
        [PreserveSig] int GetGuidValue(in Key key, out Guid value);
    }
    [ComImport, Guid("482b05c0-4056-44ed-9e0f-5e23b009da93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface BulkProperties
    {
        void QueueGetValuesByObjectList(Variants ids, Keys keys, BulkCallback callback, out Guid context);
        void QueueGetValuesByObjectFormat(in Guid format, [MarshalAs(UnmanagedType.LPWStr)] string parent, uint depth, Keys keys, BulkCallback callback, out Guid context);
        void QueueSetValuesByObjectList(ValuesCollection values, BulkCallback callback, out Guid context);
        void Start(in Guid context);
        void Cancel(in Guid context);
    }
    [ComVisible(true), Guid("9deacb80-11e8-40e3-a9f3-f557986a7845"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface BulkCallback
    {
        [PreserveSig] int OnStart(in Guid context);
        [PreserveSig] int OnProgress(in Guid context, ValuesCollection results);
        [PreserveSig] int OnEnd(in Guid context, int status);
    }
    [ComImport, Guid("89b2e422-4f1b-4316-bcef-a44afea83eb3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface Variants
    {
        void GetCount(out uint count);
        void GetAt(uint index, out Variant value);
        void Add(in Variant value);
        void GetType(out ushort type);
        void ChangeType(ushort type);
        void Clear();
    }
    [ComImport, Guid("6e3f2d79-4e07-48c4-8208-d8c2e5af4a99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ValuesCollection
    {
        void GetCount(out uint count);
        void GetAt(uint index, out Values values);
    }
}
