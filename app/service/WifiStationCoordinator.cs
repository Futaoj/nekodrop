// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json.Nodes;

namespace NekoDrop.Service;

internal sealed class WifiStationCoordinator(KnownNetworks known)
{
    internal static readonly string[] Joinable = ["open", "owe", "wpa2-psk", "wpa2/3-psk", "wpa3-sae"];

    public string Prepare(JsonObject target, string ssid, string? password, bool? autoConnect, bool hidden,
                          out Wlan.Network? network)
    {
        network = null;
        if (!Wlan.ValidStationField(ssid) || !Wlan.ValidStationField(password))
            return "Wi-Fi credentials contain a control character";
        var security = (string?)target["security"] ?? "";
        if (!Joinable.Contains(security))
            return security switch
            {
                "802.1x" => "enterprise (802.1X) networks are not supported yet",
                "wep" => "WEP networks are not supported",
                _ => "this network's security is not supported",
            };
        // Enhanced Open (OWE) has no password: the radio sees it in the beacon and encrypts.
        var open = security is "open" or "owe";
        string? pass = null, psk = null;
        if (!open)
        {
            if (!string.IsNullOrEmpty(password))
            {
                if (password.Length == 64 && password.All(Uri.IsHexDigit)) psk = password;
                else if (password.Length is >= 8 and <= 63) pass = password;
                else return "the password must be 8 to 63 characters";
            }
            else if (known.ReadCredentials(ssid) is { } k)
            {
                pass = k.Passphrase;
                psk = k.PskHex;
            }
            else return "password needed";
            // SAE works from the password itself; a stored 64-digit key cannot do WPA3.
            if (security == "wpa3-sae" && pass is null) return "WPA3 needs the Wi-Fi password itself, not a 64-digit key";
        }
        if (!Wlan.ValidStationField((string?)target["bssid"]) || !Wlan.ValidStationField(pass) || !Wlan.ValidStationField(psk))
            return "Wi-Fi credentials contain a control character";
        known.Remember(ssid, pass, psk, open, autoConnect, hidden: hidden ? true : null);
        network = new Wlan.Network(ssid, (string?)target["bssid"] ?? "", (int?)target["channel"] ?? 0, security, pass, psk, open);
        return "";
    }
}
