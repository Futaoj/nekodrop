// SPDX-License-Identifier: GPL-2.0-only
using System.Runtime.InteropServices;

namespace NekoDrop.Service;

internal static class WlanInterop
{
    internal static List<(Guid Id, int State)> EnumerateInterfaces(IntPtr handle)
    {
        var result = new List<(Guid, int)>();
        if (WlanEnumInterfaces(handle, IntPtr.Zero, out var list) != 0) return result;
        try
        {
            // WLAN_INTERFACE_INFO_LIST starts with count/index, then GUID, WCHAR[256] and state.
            for (int i = 0, n = Marshal.ReadInt32(list); i < n; i++)
            {
                var entry = list + 8 + i * 532;
                result.Add((Marshal.PtrToStructure<Guid>(entry), Marshal.ReadInt32(entry + 528)));
            }
        }
        finally { WlanFreeMemory(list); }
        return result;
    }

    [DllImport("wlanapi.dll")] internal static extern int WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] internal static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] internal static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] internal static extern int WlanGetProfileList(IntPtr handle, ref Guid iface, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)] internal static extern int WlanGetProfile(IntPtr handle, ref Guid iface,
        string profile, IntPtr reserved, out IntPtr xml, ref uint flags, out uint access);
    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)] internal static extern int WlanSetProfile(IntPtr handle, ref Guid iface,
        uint flags, string xml, string? security, bool overwrite, IntPtr reserved, out uint reason);
    [DllImport("wlanapi.dll")] internal static extern void WlanFreeMemory(IntPtr memory);
    [DllImport("wlanapi.dll")] internal static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opcode, IntPtr reserved,
        out int size, out IntPtr data, out int type);

    internal static string ProfileNameAt(IntPtr ptr)
    {
        int length = 0;
        while (length < 256 && Marshal.ReadInt16(ptr, length * 2) != 0) length++;
        return Marshal.PtrToStringUni(ptr, length)!;
    }

}
