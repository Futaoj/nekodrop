// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json.Nodes;

namespace NekoDrop;

/// <summary>
/// --protocol-host-selftest: engines are created only when switched on and
/// ready, unloaded when switched off, and calls reach the engine that owns the ID.
/// </summary>
static class ProtocolHostSelfTest
{
    sealed class Fake(string name) : IShareProtocol
    {
        public readonly List<string> Calls = [];
        public bool Disposed;
        public event Action<JsonObject>? Event;
        public event Action<string>? Log;
        public void Apply(Settings settings) => Calls.Add("apply");
        public void Look(bool on) => Calls.Add("look " + on);
        public void Answer(string id, bool accept) => Calls.Add($"answer {id} {accept}");
        public void Cancel(string id) => Calls.Add("cancel " + id);
        public void SendFiles(string id, string peer, IReadOnlyList<string> files) => Calls.Add($"files {peer}");
        public void SendUrls(string id, string peer, IReadOnlyList<string> urls) => Calls.Add($"urls {peer}");
        public void SetRadioYield(bool yield) => Calls.Add("yield " + yield);
        public void Dispose() { Disposed = true; Log?.Invoke(name + " disposed"); }
        public void Raise(JsonObject o) => Event?.Invoke(o);
    }

    public static int Run()
    {
        int failures = 0;
        void Check(bool ok, string what) { if (!ok) { Console.Error.WriteLine("FAIL " + what); failures++; } }

        var created = new Dictionary<string, Fake>();
        int aCreates = 0;
        bool bReady = false;
        ProtocolSpec Spec(string name, Func<Settings, bool> on, Func<Readiness> detect, bool urls = false, bool untrusted = false) =>
            new(name, on, id => id.StartsWith(name + ":"), id => id.StartsWith(name + "r:"), detect,
                () => { if (name == "a") aCreates++; return created[name] = new Fake(name); }, urls, untrusted);
        var host = new ProtocolHost([
            Spec("a", s => s.MtaOn, () => Readiness.Yes, urls: true),
            Spec("b", s => s.LocalSendOn, () => bReady ? Readiness.Yes : Readiness.No("missing"), untrusted: true),
        ]);
        var events = new List<(string, string)>();
        host.Event += (n, o) => events.Add((n, (string?)o["event"] ?? ""));

        var s = new Settings { MtaOn = false, LocalSendOn = false };
        host.Look(true);
        host.SetRadioYield("a", true);
        host.Apply(s);
        Check(created.Count == 0, "nothing created while every protocol is off");

        s.MtaOn = true;
        host.Apply(s);
        Check(created.ContainsKey("a") && aCreates == 1, "switching on creates the engine");
        var a = created["a"];
        Check(a.Calls.SequenceEqual(["apply", "yield True", "look True"]), "a new engine gets settings, radio yield and looking: " + string.Join(",", a.Calls));
        host.Apply(s);
        Check(aCreates == 1, "applying again keeps the same engine");

        Check(host.Answer("ar:1", true) && a.Calls[^1] == "answer ar:1 True", "answer routed by request ID");
        Check(!host.Answer("airdrop-req", true), "an unowned request is AirDrop's");
        Check(host.CancelSend("a:peer", "s1") && a.Calls[^1] == "cancel s1", "cancel routed by peer ID");
        Check(host.Send("x", "a:peer", ["https://e"], urls: true) && a.Calls[^1] == "urls a:peer", "URL send on a protocol that sends URLs");
        Check(host.IsAirDropPeer("iphone") && !host.IsAirDropPeer("a:peer"), "AirDrop owns IDs no protocol claims");

        // b is on but not ready: not created; a send to its peer fails instead of hanging.
        s.LocalSendOn = true;
        host.Apply(s);
        Check(!created.ContainsKey("b"), "a protocol that cannot run here is not created");
        Check(host.Send("y", "b:peer", ["f"], urls: false) && events.Contains(("b", "send")), "send to an unloaded protocol reports failure");
        Check(host.IsUntrustedRequest("br:1") && !host.IsUntrustedRequest("ar:1"), "untrusted names follow the spec");
        bReady = true;
        host.Apply(s);
        Check(created.ContainsKey("b"), "a requirement that appears later is noticed on the next apply");

        created["a"].Raise(new JsonObject { ["event"] = "peer" });
        Check(events.Contains(("a", "peer")), "engine events reach the host with the protocol name");

        s.MtaOn = false;
        host.Apply(s);
        Check(a.Disposed && a.Calls[^1] == "apply" && host.Get("a") is null, "switching off applies, then unloads");
        Check(host.CancelSend("a:peer", "s2"), "an unloaded protocol still owns its IDs");

        host.Dispose();
        Check(created["b"].Disposed, "dispose unloads every engine");

        if (failures == 0) Console.WriteLine("protocol host self-test: ok");
        return failures == 0 ? 0 : 1;
    }
}
