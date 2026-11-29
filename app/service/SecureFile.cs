// SPDX-License-Identifier: GPL-2.0-only
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace NekoDrop.Service;

internal static class SecureFile
{
    public static void WriteText(string path, string content) => Write(path, Encoding.UTF8.GetBytes(content));

    public static void Write(string path, byte[] bytes)
    {
        ServiceConfig.RejectReparsePoint(path);
        var tmp = new FileInfo(Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp"));
        using (var stream = tmp.Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096,
                                      FileOptions.None, CreateAcl()))
        {
            try { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            catch { stream.Dispose(); tmp.Delete(); throw; }
        }
        try { File.Move(tmp.FullName, path, true); }
        finally { tmp.Delete(); }
    }

    static FileSecurity CreateAcl()
    {
        var acl = new FileSecurity();
        acl.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            acl.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(sid, null),
                FileSystemRights.FullControl,
                AccessControlType.Allow));
        return acl;
    }

}
