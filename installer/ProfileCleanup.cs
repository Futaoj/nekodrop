// SPDX-License-Identifier: GPL-2.0-only
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NekoDrop.Installation
{
    // The uninstaller runs elevated, while each profile is writable by its
    // user. Pin every directory with a handle which denies rename and write,
    // open junctions themselves, and unlink only the object we inspected.
    public static class ProfileCleanup
    {
        const uint ReadAttributes = 0x80, Delete = 0x10000, ShareRead = 1;
        const uint OpenExisting = 3, OpenReparsePoint = 0x200000, BackupSemantics = 0x02000000;

        [StructLayout(LayoutKind.Sequential)]
        struct AttributeTag { public FileAttributes Attributes; public uint Tag; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
                                                uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass,
                                                       out AttributeTag info, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass,
                                                     ref byte info, int size);

        static SafeFileHandle Open(string path, bool deleting)
        {
            var file = CreateFile(path, ReadAttributes | (deleting ? Delete : 0), ShareRead,
                                  IntPtr.Zero, OpenExisting, OpenReparsePoint | BackupSemantics, IntPtr.Zero);
            if (!file.IsInvalid) return file;
            int error = Marshal.GetLastWin32Error();
            file.Dispose();
            if (error == 2 || error == 3) return null;
            throw new Win32Exception(error, "Opening " + path + " for cleanup");
        }

        static FileAttributes Attributes(SafeFileHandle file)
        {
            AttributeTag tag;
            if (!GetFileInformationByHandleEx(file, 9 /* FileAttributeTagInfo */, out tag, Marshal.SizeOf(typeof(AttributeTag))))
                throw new Win32Exception();
            return tag.Attributes;
        }

        static void DeleteTree(string path)
        {
            using (var file = Open(path, true))
            {
                if (file == null) return;
                var attrs = Attributes(file);
                if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory)
                    foreach (var child in Directory.GetFileSystemEntries(path)) DeleteTree(child);
                byte remove = 1;
                if (!SetFileInformationByHandle(file, 4 /* FileDispositionInfo */, ref remove, 1))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Removing " + path);
            }
        }

        static void PinParent(string path, string[] components, int index)
        {
            using (var dir = Open(path, false))
            {
                if (dir == null) return;
                var attrs = Attributes(dir);
                if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new IOException("Refusing redirected profile path " + path);
                if (index == components.Length) DeleteTree(Path.Combine(path, "nekodrop"));
                else PinParent(Path.Combine(path, components[index]), components, index + 1);
            }
        }

        public static void Remove(string profile)
        {
            string full = Path.GetFullPath(profile), root = Path.GetPathRoot(full);
            if (root.Length != 3 || full.Length <= root.Length) throw new IOException("Invalid profile path " + full);
            // Start with the first directory under the fixed local drive. A
            // nonstandard profile path may have user-owned intermediate parents.
            string[] segments = Path.Combine(full.Substring(root.Length), "AppData", "Local")
                                    .Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            PinParent(Path.Combine(root, segments[0]), segments, 1);
        }
    }
}
