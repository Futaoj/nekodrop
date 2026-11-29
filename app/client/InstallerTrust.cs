// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Runtime.InteropServices;

namespace NekoDrop;

internal static class InstallerTrust
{
    [StructLayout(LayoutKind.Sequential)]
    struct FileInfo
    {
        public uint Size;
        public IntPtr Path, Handle, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TrustData
    {
        public uint Size;
        public IntPtr Policy, Sip;
        public uint UserInterface, Revocation, Choice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr State, Url;
        public uint Flags, Context;
        public IntPtr Settings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    static extern int WinVerifyTrust(IntPtr window, in Guid policy, ref TrustData data);

    internal static bool Verify(FileStream stream)
    {
        var policy = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var name = Marshal.StringToCoTaskMemUni(stream.Name);
        var file = new FileInfo { Size = (uint)Marshal.SizeOf<FileInfo>(), Path = name,
            Handle = stream.SafeFileHandle.DangerousGetHandle() };
        var data = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(), UserInterface = 2,
            Revocation = 1, Choice = 1, StateAction = 1, Flags = 0x80, Context = 1 };
        try
        {
            data.File = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
            Marshal.StructureToPtr(file, data.File, false);
            try { return WinVerifyTrust(new IntPtr(-1), in policy, ref data) == 0; }
            finally
            {
                data.StateAction = 2; // WTD_STATEACTION_CLOSE
                WinVerifyTrust(new IntPtr(-1), in policy, ref data);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(data.File);
            Marshal.FreeCoTaskMem(name);
            GC.KeepAlive(stream);
        }
    }
}
