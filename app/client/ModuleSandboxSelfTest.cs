// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace NekoDrop;

/// <summary>
/// --module-sandbox-selftest: a real AppContainer from ModuleSandbox. A process in
/// it talks over the pipes, may write the folder it was given and nothing else
/// (not the user's temp folder), and is ended with its job. Python is tried too
/// when nekodrop's bundled Python sits in a folder AppContainers may read.
/// </summary>
static class ModuleSandboxSelfTest
{
    const string Id = "org.example.sandbox-selftest";

    /// <summary><paramref name="pythonOverride"/>: test this python.exe (for example an installed nekodrop's).</summary>
    public static int Run(string? pythonOverride = null)
    {
        int fails = 0;
        void Check(bool ok, string what) { if (!ok) { fails++; Console.Error.WriteLine("FAIL " + what); } }

        Check(ModuleSandbox.ContainerName(Id) == "nekodrop.module." + Id, "container name");
        Check(ModuleSandbox.ContainerName(new string('a', 64)).Length <= 64, "long ids fit in a container name");
        Check(ModuleSandbox.ContainerSid(Id) == ModuleSandbox.ContainerSid(Id) && ModuleSandbox.ContainerSid(Id).StartsWith("S-1-15-2-"), "container SID is stable");
        Check(ModuleSandbox.Quote("a b") == "\"a b\"" && ModuleSandbox.Quote(@"C:\x\") == @"C:\x\" && ModuleSandbox.Quote("say \"hi\"") == "\"say \\\"hi\\\"\"", "command-line quoting");
        var lan = PluginManifest.Parse("""{"api":2,"id":"org.example.x","name":"x","version":"1.0","kind":"transport","entry":{"type":"python","script":"b.py"},"permissions":["send-files"]}""");
        var web = PluginManifest.Parse("""{"api":2,"id":"org.example.y","name":"y","version":"1.0","kind":"transport","entry":{"type":"python","script":"b.py"},"permissions":["internet"]}""");
        Check(ModuleSandbox.Capabilities(lan).SequenceEqual(["S-1-15-3-3"]), "a share protocol gets the local network only");
        Check(ModuleSandbox.Capabilities(web).SequenceEqual(["S-1-15-3-1"]), "internet only with the internet permission");

        var root = Path.Combine(Path.GetTempPath(), "nekodrop-sandbox-selftest-" + Environment.ProcessId);
        var data = Path.Combine(root, "data");
        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(outside);
        try
        {
            var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            var start = new ProcessStartInfo(cmd) { WorkingDirectory = Environment.SystemDirectory };
            // cmd.exe does not read backslash-escaped quotes, so no quotes (the temp paths have no spaces);
            // /v:on so !L! is read after set /p, not when the line is parsed.
            foreach (var a in new[] { "/d", "/q", "/v:on", "/c", $"set /p L=& echo got !L!& echo ok>{data}\\ok.txt& echo bad>{outside}\\bad.txt" })
                start.ArgumentList.Add(a);
            var lines = new List<string>();
            using (var worker = ModuleSandbox.Start(Id, [], start, [data]))
            {
                var exited = new ManualResetEventSlim();
                worker.Output += l => { lock (lines) lines.Add(l.Trim()); };
                worker.Exited += () => exited.Set();
                worker.BeginReading();
                worker.WriteLine("hello");
                Check(exited.Wait(15000), "the sandboxed process ends");
                Thread.Sleep(200);
            }
            lock (lines) Check(lines.Contains("got hello"), "stdin and stdout go through the pipes: " + string.Join(" | ", lines));
            Check(File.Exists(Path.Combine(data, "ok.txt")), "the module may write its own folder");
            Check(!File.Exists(Path.Combine(outside, "bad.txt")), "the module may not write anywhere else");
            var sid = new SecurityIdentifier(ModuleSandbox.ContainerSid(Id));
            Check(new DirectoryInfo(data).GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>().Any(r => r.IdentityReference.Equals(sid)), "the grant names the container");

            // A process that does not stop is ended with its job.
            var hang = new ProcessStartInfo(cmd);
            foreach (var a in new[] { "/d", "/q", "/c", "set /p L=" }) hang.ArgumentList.Add(a);
            using (var stuck = ModuleSandbox.Start(Id, [], hang, [data]))
            {
                stuck.BeginReading();
                Check(!stuck.WaitForExit(300), "a waiting process is still running");
                stuck.Kill();
                Check(stuck.WaitForExit(5000), "kill ends it");
            }

            // nekodrop's own Python, where AppContainers can read it (an installed nekodrop).
            var python = pythonOverride ?? Path.Combine(AppContext.BaseDirectory, "python", "python.exe");
            if (File.Exists(python) && Readable(Path.GetDirectoryName(python)!))
            {
                var py = new ProcessStartInfo(python) { WorkingDirectory = data };
                foreach (var a in new[] { "-I", "-X", "utf8", "-u", "-c", "import sys;print(sys.stdin.readline().strip()[::-1])" }) py.ArgumentList.Add(a);
                var got = new List<string>();
                using var worker = ModuleSandbox.Start(Id, [], py, [data]);
                var done = new ManualResetEventSlim();
                worker.Output += l => { lock (got) got.Add(l.Trim()); };
                worker.Exited += () => done.Set();
                worker.BeginReading();
                worker.WriteLine("abc");
                Check(done.Wait(30000), "sandboxed Python ends");
                Thread.Sleep(200);
                lock (got) Check(got.Contains("cba"), "sandboxed Python reads and writes: " + string.Join(" | ", got));

                // The sample module end to end, when the repository is here (CI and development).
                var sample = Path.Combine("docs", "plugins", "folder-drop");
                if (File.Exists(Path.Combine(sample, "bridge.py")))
                {
                    var module = Path.Combine(root, "module");
                    Directory.CreateDirectory(module);
                    foreach (var f in Directory.GetFiles(sample)) File.Copy(f, Path.Combine(module, Path.GetFileName(f)));
                    var save = Path.Combine(root, "save");
                    var payload = Path.Combine(module, "payload.txt");
                    File.WriteAllText(payload, "hello from nekodrop");
                    var run = new ProcessStartInfo(python) { WorkingDirectory = module };
                    foreach (var a in new[] { "-I", "-X", "utf8", "-u", Path.Combine(module, "bridge.py"), "--address", "192.168.1.2", "--name", "PC",
                                              "--folder", save, "--prefix", "24", "--data", data })
                        run.ArgumentList.Add(a);
                    var events = new List<string>();
                    var seen = new ManualResetEventSlim();
                    // The module folder stands in for {app}\plugins\<id>, which Setup makes readable.
                    using var bridge = ModuleSandbox.Start(Id, [], run, [data, save, module]);
                    bridge.Output += l =>
                    {
                        lock (events) { events.Add(l); if (l.Contains("\"call\": \"notify\"") || l.Contains("\"call\":\"notify\"")) seen.Set(); }
                    };
                    bridge.BeginReading();
                    bridge.WriteLine("""{"do":"config","values":{"notifySent":true,"outbox":""}}""");
                    bridge.WriteLine("""{"do":"look","on":true}""");
                    bridge.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { @do = "send", id = "t1", peer = "outbox", files = new[] { payload } }));
                    Check(seen.Wait(30000), "the sample module answers in its sandbox");
                    bridge.WriteLine("""{"do":"quit"}""");
                    bridge.WaitForExit(5000);
                    lock (events)
                    {
                        Check(events.Any(e => e.Contains("\"peer\"") && e.Contains("outbox")), "sample: a device appears");
                        Check(events.Any(e => e.Contains("\"sent\"")), "sample: the send completes");
                    }
                    Check(File.Exists(Path.Combine(data, "outbox", "payload.txt")), "sample: the file lands in its data folder");
                    Console.WriteLine("module sandbox self-test: the sample module ran in its sandbox");
                }
            }
            else Console.WriteLine("module sandbox self-test: Python not in a folder AppContainers may read here, Python part skipped");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        { Check(false, "sandbox: " + e.Message); }
        finally
        {
            try { Directory.Delete(root, true); } catch (Exception) { }
            ModuleSandbox.Delete(Id);
        }
        Console.WriteLine(fails == 0 ? "module sandbox self-test: ok" : $"module sandbox self-test: {fails} failed");
        return fails == 0 ? 0 : 1;
    }

    /// <summary>True when ALL APPLICATION PACKAGES may read <paramref name="folder"/> (Setup grants it on the install folder).</summary>
    static bool Readable(string folder)
    {
        var all = new SecurityIdentifier("S-1-15-2-1");
        try
        {
            return new DirectoryInfo(folder).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>().Any(r => r.IdentityReference.Equals(all) && r.AccessControlType == AccessControlType.Allow &&
                                                         r.FileSystemRights.HasFlag(FileSystemRights.ReadAndExecute));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
