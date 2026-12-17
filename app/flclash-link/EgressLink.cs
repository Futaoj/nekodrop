// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json;
using System.Net;

namespace NekoDrop.FlClashLink;

sealed class EgressLink(LinkStore store, ControllerSettings? settings = null, Func<ProxyEndpoint?>? discover = null) : IDisposable
{
    readonly string _preferences = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "com.follow", "clash", "shared_preferences.json");
    DateTime _stamp;
    Controller? _controller;
    ProxyEndpoint? _endpoint;
    string? _secret;
    int _port;
    bool _restored;

    Controller GetController()
    {
        if (settings is not null)
            return _controller ??= new Controller(settings.Port, settings.CorePath, settings.Secret());
        if (discover is not null)
        {
            var endpoint = discover() ?? throw new IOException("The proxy controller is unavailable.");
            if (endpoint != _endpoint || _controller is null)
            {
                var next = endpoint.Connect();
                _controller?.Dispose();
                _controller = next;
                _endpoint = endpoint;
            }
            return _controller;
        }

        var stamp = File.GetLastWriteTimeUtc(_preferences);
        if (stamp != _stamp || _controller is null)
        {
            using var prefs = JsonDocument.Parse(File.ReadAllBytes(_preferences));
            using var user = JsonDocument.Parse(prefs.RootElement.GetProperty("flutter.config").GetString()!);
            var patch = user.RootElement.GetProperty("patchClashConfig");
            if (!patch.TryGetProperty("external-controller", out var endpoint) ||
                endpoint.GetString() is not { } endpointText || !TryParseLocalPort(endpointText, out int port))
                throw new InvalidOperationException("The local loopback controller is disabled");
            string secret = patch.TryGetProperty("secret", out var key) && key.ValueKind == JsonValueKind.String
                ? key.GetString() ?? ""
                : "";
            if (_controller is null || secret != _secret || port != _port)
            {
                _controller?.Dispose();
                _controller = Controller.ForFlClash(secret, port);
                _secret = secret;
                _port = port;
            }
            _stamp = stamp;
        }
        return _controller;
    }

    static bool TryParseLocalPort(string endpointText, out int port)
    {
        port = 0;
        var text = endpointText.Trim();
        if (text.Length == 0) return false;
        if (IPEndPoint.TryParse(text, out var address))
        {
            if (address.Port is < 1 or > 65535) return false;
            if (address.Address.Equals(IPAddress.Loopback) || address.Address.Equals(IPAddress.Any))
            {
                port = address.Port;
                return true;
            }
            return false;
        }
        int colon = text.LastIndexOf(':');
        if (colon < 0 || !int.TryParse(text[(colon + 1)..], out int parsed) || parsed is < 1 or > 65535) return false;
        string host = text[..colon].Trim();
        if (host is "" or "localhost" or "127.0.0.1" or "0.0.0.0")
        {
            port = parsed;
            return true;
        }
        return false;
    }

    internal async Task Reconcile(Guid? id, string? target, CancellationToken token)
    {
        var lease = store.ReadLease();
        if (target is null && lease is null)
        {
            if (!_restored) store.Status("idle");
            return;
        }

        var controller = GetController();
        string actual = await controller.GetInterface(token);
        if (discover is not null && !string.Equals(lease?.CorePath, _endpoint?.CorePath, StringComparison.OrdinalIgnoreCase))
            lease = null;
        if (target is null)
        {
            // If the user already selected another exit, leave it in place.
            if (lease is not null && actual == lease.Applied)
                actual = await Apply(controller, lease.Previous, token);
            store.SaveLease(null);
            store.Status("restored", actual);
            _restored = true;
            return;
        }

        _restored = false;
        if (actual != target)
        {
            // Record the return path before making the change. A restart between
            // the PATCH and its reply must not lose the user's previous setting.
            string previous = lease is not null && actual == lease.Applied ? lease.Previous : actual;
            var next = new Lease(previous, target, _endpoint?.CorePath);
            if (next != lease) store.SaveLease(next);
            actual = await Apply(controller, target, token);
        }
        store.Status("station", actual, id);
    }

    static async Task<string> Apply(Controller controller, string value, CancellationToken token)
    {
        await controller.SetInterface(value, token);
        if (await controller.GetInterface(token) != value)
            throw new IOException("The proxy did not confirm the new interface");
        await controller.CloseConnections(token);
        return value;
    }

    public void Dispose() => _controller?.Dispose();
}
