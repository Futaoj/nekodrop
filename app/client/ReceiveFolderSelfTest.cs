// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text.Json;

namespace NekoDrop;

/// <summary>The receive folder follows Windows Downloads until the user picks one (#356). In memory only.</summary>
static class ReceiveFolderSelfTest
{
    public static int Run()
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        static Settings Load(string json) => JsonSerializer.Deserialize<Settings>(json)!;
        static string Old(string folder) => JsonSerializer.Serialize(new Dictionary<string, string> { ["SaveFolder"] = folder });

        Check(Path.IsPathFullyQualified(ReceiveFolders.Default) && Path.GetFileName(ReceiveFolders.Default) == "nekodrop", "default folder");
        Check(new Settings().SaveFolder == ReceiveFolders.Default, "new settings use the default");
        var legacy = Load(Old(ReceiveFolders.LegacyDefault));
        Check(legacy.CustomSaveFolder is null && legacy.SaveFolder == ReceiveFolders.Default, "the old default follows Windows");
        const string chosen = "D:/Backup/downloads";
        var kept = Load(Old(chosen));
        Check(kept.SaveFolder == chosen, "a chosen folder survives the upgrade");
        Check(Load(JsonSerializer.Serialize(kept)).SaveFolder == chosen, "a chosen folder survives a save");
        Check(Load(JsonSerializer.Serialize(new Settings())).CustomSaveFolder is null, "saving does not pin the default");
        Check(Load(JsonSerializer.Serialize(new Settings { SaveFolder = chosen })).SaveFolder == chosen, "a newly chosen folder is stored");

        foreach (var f in failures) Console.WriteLine("receive-folder-selftest: FAILED " + f);
        if (failures.Count == 0) Console.WriteLine("receive-folder-selftest: ok");
        return failures.Count == 0 ? 0 : 1;
    }
}
