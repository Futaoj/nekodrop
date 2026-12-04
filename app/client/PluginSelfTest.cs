// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using System.Text.Json.Nodes;

namespace NekoDrop;

/// <summary>--plugin-selftest: plugin manifests, id isolation, package unpacking.</summary>
internal static class PluginSelfTest
{
    const string Good = """
    {
      "id": "org.example.echo",
      "name": { "en": "Echo Share", "zh": "回声互传" },
      "description": "A sample",
      "version": "1.0.0",
      "kind": "transport",
      "category": "protocol",
      "minNekodrop": "2.0.0",
      "entry": { "type": "python", "script": "bridge.py" },
      "firewall": ["tcp:49152-49160", "udp:5683"],
      "publisher": "Example"
    }
    """;

    public static int Run()
    {
        int fails = 0;
        void Check(bool ok, string what) { if (!ok) { fails++; Console.Error.WriteLine("FAIL " + what); } }
        bool Rejects(string json) { try { PluginManifest.Parse(json); return false; } catch (FormatException) { return true; } }
        string With(string key, string value) => Good.Replace(key, value);

        var m = PluginManifest.Parse(Good);
        Check(m.Id == "org.example.echo" && m.Version == "1.0.0" && m.Entry == "bridge.py" && m.EntryType == "python", "good manifest");
        Check(m.Firewall.Count == 2 && m.Firewall[1] == ("udp", "5683"), "firewall rules");
        Check(m.Name["zh"] == "回声互传", "localized name");
        Check(m.FitsVersion(new Version(2, 7, 2)) && !m.FitsVersion(new Version(1, 9)), "minNekodrop");
        Check(Rejects("[]") && Rejects("{"), "not an object");
        Check(Rejects(With("org.example.echo", "../evil")), "id with a path");
        Check(Rejects(With("org.example.echo", "Org.Example")), "id in capitals");
        Check(Rejects(With("\"transport\"", "\"view\"")), "only transports");
        Check(Rejects(With("bridge.py", "../bridge.py")), "entry outside the folder");
        Check(Rejects(With("bridge.py", "C:\\\\x.py")), "rooted entry");
        Check(Rejects(With("bridge.py", "bridge.exe")), "python entry not .py");
        Check(Rejects(With("tcp:49152-49160", "tcp:80")), "privileged port");
        Check(Rejects(With("tcp:49152-49160", "icmp:1")), "unknown protocol");
        Check(Rejects(With("tcp:49152-49160", "tcp:49160-49152")), "reversed range");
        Check(Rejects(With("\"protocol\"", "\"games\"")), "unknown category");
        Check(Rejects(With("\"version\": \"1.0.0\"", "\"version\": \"x\"")), "bad version");

        // Ids from a worker are prefixed and stamped; other events are dropped.
        var e = new PluginBridgeEngine(m, Path.GetTempPath());
        var peer = e.TestIncoming(new JsonObject { ["event"] = "peer", ["id"] = "abc", ["name"] = "Phone", ["protocol"] = "airdrop", ["address"] = "fe80::1" });
        Check((string?)peer?["id"] == "plugin:org.example.echo:abc", "peer id prefixed");
        Check((string?)peer?["protocol"] == "plugin:org.example.echo", "protocol stamped");
        Check(peer?["address"] is null, "address dropped");
        var asked = e.TestIncoming(new JsonObject { ["event"] = "asked", ["id"] = "r1" });
        Check((string?)asked?["id"] == "pluginreq:org.example.echo:r1", "request id prefixed");
        var send = e.TestIncoming(new JsonObject { ["event"] = "send", ["id"] = "tx7", ["state"] = "sent" });
        Check((string?)send?["id"] == "tx7", "send ids are nekodrop's own");
        Check(e.TestIncoming(new JsonObject { ["event"] = "ready" }) is null, "AirDrop events dropped");
        Check(e.TestIncoming(new JsonObject { ["event"] = "unwilling", ["id"] = "x" }) is null, "unknown events dropped");
        Check(e.TestIncoming(new JsonObject { ["event"] = "peer" }) is null, "event without id dropped");
        var cmd = e.TestOutgoing(new JsonObject { ["do"] = "send", ["id"] = "tx7", ["peer"] = "plugin:org.example.echo:abc" });
        Check((string?)cmd["peer"] == "abc" && (string?)cmd["id"] == "tx7", "outgoing ids unwrapped");
        var answer = e.TestOutgoing(new JsonObject { ["do"] = "answer", ["id"] = "pluginreq:org.example.echo:r1" });
        Check((string?)answer["id"] == "r1", "answer id unwrapped");
        Check(e.IsPeer("plugin:org.example.echo:abc") && !e.IsPeer("plugin:org.example.echo2:abc".Replace("echo2", "other")), "peer ownership");
        Check(PluginHost.ProtocolOfRequest("pluginreq:org.example.echo:r1") == "plugin:org.example.echo", "protocol of a request");
        Check(PluginHost.ProtocolOfRequest("hr:1") is null, "not a plugin request");
        Check(e.TestLauncher() is null, "missing entry: not started");

        // Packages: a path out of the folder or a file a module may not have fails before anything is written.
        var dir = Path.Combine(Path.GetTempPath(), "nekodrop-plugin-selftest-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        try
        {
            string Zip(string name, params string[] entries)
            {
                var path = Path.Combine(dir, name);
                using var z = ZipFile.Open(path, ZipArchiveMode.Create);
                foreach (var entry in entries) using (var w = new StreamWriter(z.CreateEntry(entry).Open())) w.Write(entry == "plugin.json" ? Good : "x");
                return path;
            }
            bool ExtractFails(string zip, Func<string, bool> allow)
            {
                var target = Path.Combine(dir, "out-" + Guid.NewGuid().ToString("N"));
                try { PluginInstaller.Extract(zip, target, allow); return false; }
                catch (InvalidDataException) { return !Directory.Exists(target) || !Directory.EnumerateFileSystemEntries(target).Any(); }
            }
            Check(ExtractFails(Zip("slip.zip", "plugin.json", "../evil.txt"), _ => true), "zip slip");
            Check(ExtractFails(Zip("abs.zip", "C:/evil.txt"), _ => true), "absolute path");
            Check(ExtractFails(Zip("other.zip", "quickshare/a.py", "python/python.exe"), top => top == "quickshare"), "module file outside its names");
            var ok = Zip("ok.zip", "plugin.json", "bridge.py", "lib/x.py");
            var target = Path.Combine(dir, "ok");
            PluginInstaller.Extract(ok, target, _ => true);
            Check(File.Exists(Path.Combine(target, "lib", "x.py")), "extract");
            Check(PluginInstaller.ReadManifest(ok).Id == "org.example.echo", "manifest from a package");
            Check(PluginInstaller.Sha256(ok).Length == 64, "sha256");

            // A plugin folder is loaded only under its own id.
            var root = Path.Combine(dir, "plugins");
            Directory.CreateDirectory(Path.Combine(root, "org.example.echo"));
            File.WriteAllText(Path.Combine(root, "org.example.echo", "plugin.json"), Good);
            Directory.CreateDirectory(Path.Combine(root, "wrong-name"));
            File.WriteAllText(Path.Combine(root, "wrong-name", "plugin.json"), Good);
            var host = new PluginHost();
            host.Load(root);
            Check(host.Engines.Count == 1 && host.Engines[0].Manifest.Id == "org.example.echo", "plugin folder loaded");
            Check(host.Broken.Count == 1 && host.Broken[0].Folder == "wrong-name", "folder not named after its id refused");
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }

        Check(PluginInstaller.ModuleFiles.Keys.All(Modules.All.Contains), "module files name known modules");
        // The sample in docs/plugins (CI runs this from the repository root).
        var sample = Path.Combine("docs", "plugins", "folder-drop", "plugin.json");
        if (File.Exists(sample))
            try { Check(PluginManifest.Parse(File.ReadAllText(sample)).Id == "org.nekodrop.sample.folder-drop", "sample plugin id"); }
            catch (FormatException ex) { Check(false, "sample plugin: " + ex.Message); }
        Console.WriteLine(fails == 0 ? "plugin selftest: ok" : $"plugin selftest: {fails} failed");
        return fails == 0 ? 0 : 1;
    }
}
