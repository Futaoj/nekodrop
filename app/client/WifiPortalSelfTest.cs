// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json.Nodes;
using Windows.Networking.Connectivity;

namespace NekoDrop;

internal static class WifiPortalSelfTest
{
    internal static int Run()
    {
        var failures = new List<string>();
        void Check(bool ok, string name) { if (!ok) failures.Add(name); }

        var adapter = Guid.NewGuid();
        (Guid?, Func<NetworkConnectivityLevel>) Profile(NetworkConnectivityLevel level) => (adapter, () => level);
        var limited = Profile(NetworkConnectivityLevel.ConstrainedInternetAccess);
        var internet = Profile(NetworkConnectivityLevel.InternetAccess);
        bool otherRead = false;
        NetworkConnectivityLevel OtherLevel() { otherRead = true; return NetworkConnectivityLevel.InternetAccess; }
        Check(WifiPortal.HasLimitedAccess(adapter, [(Guid.Empty, OtherLevel), limited]) && !otherRead,
              "unrelated adapters must not participate in the portal check");
        Check(!WifiPortal.HasLimitedAccess(adapter, [limited, internet]), "internet after a constrained profile");
        Check(!WifiPortal.HasLimitedAccess(adapter, [internet, limited]), "internet before a constrained profile");
        Check(!WifiPortal.HasLimitedAccess(adapter, [Profile(NetworkConnectivityLevel.LocalAccess),
              Profile(NetworkConnectivityLevel.None)]), "local or offline access alone");
        Check(!WifiPortal.HasLimitedAccess(adapter, []), "no connection profiles");

        var state = new JsonObject { ["mode"] = "concurrent", ["radio"] = "on", ["wifi"] = "connected", ["ssid"] = "campus" };
        Check(WifiPortal.ConnectedSsid(state) == "campus", "legacy state without effectiveMode");
        Check(WifiWindow.CardCannotKeepWifi(new() { ["mode"] = "concurrent", ["effectiveMode"] = "ondemand", ["concurrentFallback"] = "" }),
              "a card without Concurrent says so instead of offering to switch (#376)");
        Check(!WifiWindow.CardCannotKeepWifi(new() { ["mode"] = "concurrent", ["effectiveMode"] = "ondemand", ["concurrentFallback"] = "wep" }) &&
              !WifiWindow.CardCannotKeepWifi(new() { ["mode"] = "concurrent", ["effectiveMode"] = "concurrent" }) &&
              !WifiWindow.CardCannotKeepWifi(new() { ["mode"] = "concurrent" }) &&
              !WifiWindow.CardCannotKeepWifi(new() { ["mode"] = "ondemand", ["effectiveMode"] = "ondemand" }),
              "an unsupported network, an older service or another mode is not the card's limit");
        foreach (var (field, value) in new[] { ("effectiveMode", "ondemand"), ("effectiveMode", "off"),
                 ("radio", "off"), ("wifi", "joining"), ("ssid", "") })
        {
            var changed = (JsonObject)state.DeepClone();
            changed[field] = value;
            Check(WifiPortal.ConnectedSsid(changed) == "", $"manual portal action with {field}={value}");
        }
        state["effectiveMode"] = "concurrent";
        Check(WifiPortal.ConnectedSsid(state) == "campus", "connected concurrent network");
        state["mode"] = "off";
        state["effectiveMode"] = "off";
        state["radio"] = "off";
        state["stationRetained"] = true;
        Check(WifiPortal.ConnectedSsid(state) == "campus", "paused AirDrop with retained station");
        state["wifi"] = "failed";
        Check(WifiPortal.ConnectedSsid(state) == "", "retained station without a connection");

        foreach (var failure in failures) Console.Error.WriteLine("FAIL " + failure);
        return failures.Count == 0 ? 0 : 1;
    }
}
