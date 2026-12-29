using System.Text.Json;
using System.Text.Json.Nodes;
using DataGateMonitor.SharedModels.DataGateXRayManager.Info;

namespace DataGateXRayManager.Services.XRayServices;

/// <summary>
/// Describes how Xray really runs on this node for the dashboard (<c>/api/info</c> → <c>Config.Node</c>).
/// The rendered <c>config.json</c> is the source of truth (an inbound can be skipped or rolled back by
/// <c>render-config.sh</c>), env fills in what the config does not hold. Only an allow-list of non-secret
/// fields is copied: never private keys, certificate paths, Reality short ids or client ids.
/// </summary>
public static class XrayNodeConfigReporter
{
    private const string XhttpDefaultTag = "vless-xhttp-in";
    private const string ApiInboundTag = "api";

    public static XrayNodeConfigResponse Build(IConfiguration config)
    {
        var node = new XrayNodeConfigResponse
        {
            CoreVersion = Clean(config["XRAY_CORE_VERSION"]),
            Domain = Clean(config["XRAY:DOMAIN"] ?? config["XRay:Domain"]),
            ClientFlow = Clean(config["XRay:DefaultClientFlow"]),
            DnsIdentityEnabled = XrayClientDnsInfo.IsDnsIdentityEnabled(config),
            OnlineSessionStaleAfterSeconds = ParseInt(config["XRAY_ONLINE_SESSION_STALE_AFTER_SECONDS"])
                                             ?? XrayStaleOnlineSessionFilter.DefaultStaleAfterSeconds,
            ClientLinkTransportConfigured = NormalizeLinkTransport(config["XRAY_CLIENT_LINK_TRANSPORT"]),
            AcceptProxyProtocol = XrayClientDnsInfo.IsTruthy(config["XRAY_ACCEPT_PROXY_PROTOCOL"])
        };
        if (node.DnsIdentityEnabled)
        {
            node.DnsIdentitySubnet = Clean(config["XRAY_DNS_IDENTITY_SUBNET"]) ?? "10.80.0.0/24";
            node.DnsIdentityInterface = Clean(config["XRAY_DNS_IDENTITY_IFACE"]) ?? "eth0";
        }

        var xhttpTag = Clean(config["XRAY_XHTTP_INBOUND_TAG"]) ?? XhttpDefaultTag;
        node.Xhttp.Requested = XrayClientDnsInfo.IsTruthy(config["XRAY_XHTTP_ENABLED"]);
        node.Xhttp.Tag = xhttpTag;
        node.ConfigSource = string.IsNullOrWhiteSpace(config["XRAY_EXTERNAL_CONFIG_PATH"]) ? "generated" : "external";

        var envMode = NormalizeTransportMode(config["XRAY_TRANSPORT_MODE"]);
        var configPath = Clean(config["CONFIG_PATH"]);
        JsonNode? root = null;
        if (configPath is null)
        {
            node.ConfigReadError = "CONFIG_PATH is not set";
        }
        else if (!File.Exists(configPath))
        {
            node.ConfigReadError = "Rendered config.json not found";
        }
        else
        {
            try
            {
                root = JsonNode.Parse(File.ReadAllText(configPath));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                node.ConfigReadError = "Rendered config.json is unreadable";
            }
        }

        if (root is not null)
            ApplyRenderedConfig(node, root, xhttpTag, Clean(config["XRay:InboundTag"]) ?? "vless-in");

        node.TransportMode ??= envMode;
        // render-config.sh's external-config path has no XRAY_TRANSPORT_MODE; the inbound security is what counts.
        if (node.ConfigSource == "external" && node.TransportMode is null)
            node.TransportMode = "unknown";

        // Mirror entrypoint.sh: xhttp links are downgraded when the inbound is not in the rendered config.
        node.ClientLinkTransportEffective =
            node.ClientLinkTransportConfigured == "xhttp" && node.Xhttp.Present ? "xhttp" : "primary";
        if (node.ClientLinkTransportConfigured is null)
            node.ClientLinkTransportConfigured = "primary";

        if (root is null)
        {
            // Without the rendered config the best available answer is env, which may differ from reality.
            node.Xhttp.Port = ParseInt(config["XRAY_XHTTP_PORT"]) ?? (node.Xhttp.Requested ? 2053 : null);
            node.Xhttp.Path = Clean(config["XRAY_XHTTP_PATH"]);
            node.Xhttp.Mode = Clean(config["XRAY_XHTTP_MODE"]);
            node.TcpKeepAliveIdleSeconds = NonZero(ParseInt(config["XRAY_TCP_KEEPALIVE_IDLE"]));
            node.TcpKeepAliveIntervalSeconds = NonZero(ParseInt(config["XRAY_TCP_KEEPALIVE_INTERVAL"]));
        }

        return node;
    }

    private static void ApplyRenderedConfig(XrayNodeConfigResponse node, JsonNode root, string xhttpTag,
        string primaryTag)
    {
        if (root["inbounds"] is not JsonArray inbounds)
        {
            node.ConfigReadError = "Rendered config.json has no inbounds";
            return;
        }

        foreach (var item in inbounds.OfType<JsonObject>())
        {
            var tag = Str(item["tag"]);
            if (string.Equals(tag, ApiInboundTag, StringComparison.Ordinal))
                continue;

            var stream = item["streamSettings"] as JsonObject;
            var sockopt = stream?["sockopt"] as JsonObject;
            var info = new XrayInboundInfo
            {
                Tag = tag,
                Protocol = Str(item["protocol"]),
                Port = Int(item["port"]),
                Network = Str(stream?["network"]) ?? "tcp",
                Security = Str(stream?["security"]) ?? "none",
                AcceptProxyProtocol = Bool(sockopt?["acceptProxyProtocol"])
            };

            if (stream?["xhttpSettings"] is JsonObject xhttp)
            {
                info.Path = Str(xhttp["path"]);
                info.Mode = Str(xhttp["mode"]);
            }
            else if (stream?["wsSettings"] is JsonObject ws)
            {
                info.Path = Str(ws["path"]);
            }

            if (stream?["tlsSettings"]?["alpn"] is JsonArray alpn)
                info.Alpn = alpn.Select(Str).OfType<string>().ToList();

            if (stream?["realitySettings"] is JsonObject reality)
            {
                info.RealityDest = Str(reality["dest"]) ?? Str(reality["target"]);
                if (reality["serverNames"] is JsonArray names)
                    info.ServerNames = names.Select(Str).OfType<string>().ToList();
            }

            node.Inbounds.Add(info);
        }

        var xhttpInbound = node.Inbounds.FirstOrDefault(i =>
            string.Equals(i.Tag, xhttpTag, StringComparison.Ordinal));
        var primary = node.Inbounds.FirstOrDefault(i => string.Equals(i.Tag, primaryTag, StringComparison.Ordinal))
                      ?? node.Inbounds.FirstOrDefault(i => !ReferenceEquals(i, xhttpInbound));

        if (xhttpInbound is not null)
        {
            node.Xhttp.Present = true;
            node.Xhttp.Port = xhttpInbound.Port;
            node.Xhttp.Path = xhttpInbound.Path;
            node.Xhttp.Mode = xhttpInbound.Mode;
            node.Xhttp.Security = xhttpInbound.Security;
        }

        if (primary is not null)
        {
            node.TransportMode = primary.Security switch
            {
                "tls" => "tls",
                "reality" => "reality",
                "none" => "plain",
                var other => other
            };
            node.AcceptProxyProtocol = primary.AcceptProxyProtocol;
            var sock = FindInbound(inbounds, primary.Tag)?["streamSettings"]?["sockopt"] as JsonObject;
            node.TcpKeepAliveIdleSeconds = NonZero(Int(sock?["tcpKeepAliveIdle"]));
            node.TcpKeepAliveIntervalSeconds = NonZero(Int(sock?["tcpKeepAliveInterval"]));
        }

        if (root["routing"]?["rules"] is JsonArray rules)
        {
            node.BlocklistRuleCount = rules.OfType<JsonObject>()
                .Where(r => Str(r["outboundTag"]) == "blocked")
                .Sum(r => ((r["domain"] as JsonArray)?.Count ?? 0) + ((r["ip"] as JsonArray)?.Count ?? 0));
        }
    }

    private static JsonObject? FindInbound(JsonArray inbounds, string? tag) =>
        inbounds.OfType<JsonObject>().FirstOrDefault(i => Str(i["tag"]) == tag);

    private static string? NormalizeTransportMode(string? raw)
    {
        var v = Clean(raw)?.ToLowerInvariant();
        return v switch
        {
            null => null,
            "tcp" or "none" => "plain",
            _ => v
        };
    }

    private static string? NormalizeLinkTransport(string? raw) =>
        Clean(raw)?.ToLowerInvariant() is "xhttp" ? "xhttp" : Clean(raw) is null ? null : "primary";

    private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    private static int? ParseInt(string? v) => int.TryParse(v?.Trim(), out var n) ? n : null;

    private static int? NonZero(int? v) => v is > 0 ? v : null;

    private static string? Str(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) ? Clean(s) : null;

    private static int? Int(JsonNode? n)
    {
        if (n is not JsonValue v)
            return null;
        if (v.TryGetValue<int>(out var i))
            return i;
        return v.TryGetValue<string>(out var s) ? ParseInt(s) : null;
    }

    private static bool Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}
