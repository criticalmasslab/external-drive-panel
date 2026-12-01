using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;

namespace ExternalDrivePanel;

public static class PortableDeviceIdentity
{
    // USB PnP serial, never a storage/object ID or a port-generated instance path.
    public static string? FromUsbPath(string path)
    {
        var parts = path.Split('#');
        if (parts.Length < 4 || !parts[1].Contains("VID_05AC", StringComparison.OrdinalIgnoreCase)) return null;
        return HashSerial(parts[2]);
    }
    public static string? Resolve(string path)
    {
        var direct = FromUsbPath(path); if (direct is not null) return direct;
        var parts = path.Split('#');
        if (parts.Length < 4 || !parts[1].Contains("VID_05AC", StringComparison.OrdinalIgnoreCase)) return null;
        // Composite WPD interfaces may expose a port-generated ID. Read the USB
        // ancestry only; do not open storage or perform any PnP state change.
        if (CM_Locate_DevNodeW(out var node, "USB\\" + parts[1] + "\\" + parts[2], 0) != 0) return null;
        for (var depth = 0; depth < 8; depth++)
        {
            var id = new StringBuilder(4096);
            if (CM_Get_Device_IDW(node, id, id.Capacity, 0) != 0) return null;
            var stable = FromInstanceId(id.ToString()); if (stable is not null) return stable;
            if (CM_Get_Parent(out node, node, 0) != 0) break;
        }
        return null;
    }
    public static string? FromInstanceId(string id)
    {
        var parts = id.Split('\\');
        return parts.Length == 3 && parts[0].Equals("USB", StringComparison.OrdinalIgnoreCase)
            && parts[1].Contains("VID_05AC", StringComparison.OrdinalIgnoreCase) ? HashSerial(parts[2]) : null;
    }
    private static string? HashSerial(string value)
    {
        var serial = value.ToUpperInvariant();
        if (!Regex.IsMatch(serial, @"\A[0-9A-F]{8,64}(?:-[0-9A-F]{4,64})?\z", RegexOptions.CultureInvariant)) return null;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serial)));
    }
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Get_Device_IDW(uint node, StringBuilder id, int length, uint flags);
    [DllImport("cfgmgr32.dll")] private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
}
