using System.Text.Json;
using DataGateXRayManager.Services.XRayServices;
using Microsoft.Extensions.Configuration;

namespace DataGateXRayManager.Tests.Services.XRayServices;

public sealed class XrayNodeConfigReporterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("xray-node-report").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string WriteConfig(object config)
    {
        var path = Path.Combine(_dir, "config.json");
        File.WriteAllText(path, JsonSerializer.Serialize(config));
        return path;
    }

    private static IConfiguration Env(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static object ApiInbound() => new { tag = "api", protocol = "dokodemo-door", port = 10085 };

    [Fact]
    public void Build_TlsPrimaryWithXhttp_ReportsBothInboundsAndEffectiveLinkTransport()
    {
        var path = WriteConfig(new
        {
            inbounds = new object[]
            {
                ApiInbound(),
                new
                {
                    tag = "vless-in", protocol = "vless", port = 443,
                    streamSettings = new
                    {
                        network = "tcp", security = "tls",
                        tlsSettings = new { certificates = new[] { new { certificateFile = "/secret/cert.pem", keyFile = "/secret/key.pem" } } },
                        sockopt = new { acceptProxyProtocol = true, tcpKeepAliveIdle = 60, tcpKeepAliveInterval = 15 }
                    }
                },
                new
                {
                    tag = "vless-xhttp-in", protocol = "vless", port = 2053,
                    streamSettings = new
                    {
                        network = "xhttp", security = "tls",
                        tlsSettings = new { alpn = new[] { "h2", "http/1.1" } },
                        xhttpSettings = new { path = "/api/v1/update", mode = "auto" }
                    }
                }
            }
        });

        var node = XrayNodeConfigReporter.Build(Env(new()
        {
            ["CONFIG_PATH"] = path,
            ["XRAY_TRANSPORT_MODE"] = "tls",
            ["XRAY_CORE_VERSION"] = "26.10.21",
            ["XRAY_XHTTP_ENABLED"] = "true",
            ["XRAY_CLIENT_LINK_TRANSPORT"] = "xhttp",
            ["XRAY:DOMAIN"] = "vpn.example.com"
        }));

        Assert.Equal("tls", node.TransportMode);
        Assert.Equal("generated", node.ConfigSource);
        Assert.Equal("26.10.21", node.CoreVersion);
        Assert.True(node.AcceptProxyProtocol);
        Assert.Equal(60, node.TcpKeepAliveIdleSeconds);
        Assert.Equal(15, node.TcpKeepAliveIntervalSeconds);
        Assert.True(node.Xhttp.Requested);
        Assert.True(node.Xhttp.Present);
        Assert.Equal(2053, node.Xhttp.Port);
        Assert.Equal("/api/v1/update", node.Xhttp.Path);
        Assert.Equal("auto", node.Xhttp.Mode);
        Assert.Equal("xhttp", node.ClientLinkTransportConfigured);
        Assert.Equal("xhttp", node.ClientLinkTransportEffective);
        Assert.Equal("vpn.example.com", node.Domain);
        Assert.Equal(["vless-in", "vless-xhttp-in"], node.Inbounds.Select(i => i.Tag));
        Assert.Equal(["h2", "http/1.1"], node.Inbounds[1].Alpn);
        Assert.Null(node.ConfigReadError);
    }

    [Fact]
    public void Build_XhttpRequestedButInboundSkipped_DowngradesEffectiveLinkTransport()
    {
        var path = WriteConfig(new
        {
            inbounds = new object[]
            {
                ApiInbound(),
                new { tag = "vless-in", protocol = "vless", port = 443, streamSettings = new { network = "tcp", security = "none" } }
            }
        });

        var node = XrayNodeConfigReporter.Build(Env(new()
        {
            ["CONFIG_PATH"] = path,
            ["XRAY_XHTTP_ENABLED"] = "true",
            ["XRAY_CLIENT_LINK_TRANSPORT"] = "xhttp"
        }));

        Assert.Equal("plain", node.TransportMode);
        Assert.True(node.Xhttp.Requested);
        Assert.False(node.Xhttp.Present);
        Assert.Equal("xhttp", node.ClientLinkTransportConfigured);
        Assert.Equal("primary", node.ClientLinkTransportEffective);
    }

    [Fact]
    public void Build_Reality_ReportsServerNamesAndDestButNeverKeysOrShortIds()
    {
        var path = WriteConfig(new
        {
            inbounds = new object[]
            {
                ApiInbound(),
                new
                {
                    tag = "vless-in", protocol = "vless", port = 443,
                    streamSettings = new
                    {
                        network = "tcp", security = "reality",
                        realitySettings = new
                        {
                            dest = "www.microsoft.com:443",
                            serverNames = new[] { "www.microsoft.com" },
                            privateKey = "PRIVATE-KEY-VALUE",
                            shortIds = new[] { "SHORT-ID-VALUE" }
                        }
                    }
                }
            }
        });

        var node = XrayNodeConfigReporter.Build(Env(new() { ["CONFIG_PATH"] = path }));

        Assert.Equal("reality", node.TransportMode);
        Assert.Equal("www.microsoft.com:443", node.Inbounds[0].RealityDest);
        Assert.Equal(["www.microsoft.com"], node.Inbounds[0].ServerNames);
        var json = JsonSerializer.Serialize(node);
        Assert.DoesNotContain("PRIVATE-KEY-VALUE", json);
        Assert.DoesNotContain("SHORT-ID-VALUE", json);
        Assert.DoesNotContain("/secret", json);
    }

    [Fact]
    public void Build_ExternalConfig_IsMarkedExternalAndTransportComesFromInbound()
    {
        var path = WriteConfig(new
        {
            inbounds = new object[]
            {
                new { tag = "vless-in", protocol = "vless", port = 8443, streamSettings = new { network = "ws", security = "tls", wsSettings = new { path = "/ws" } } }
            }
        });

        var node = XrayNodeConfigReporter.Build(Env(new()
        {
            ["CONFIG_PATH"] = path,
            ["XRAY_EXTERNAL_CONFIG_PATH"] = "/data/xray/config.static.json"
        }));

        Assert.Equal("external", node.ConfigSource);
        Assert.Equal("tls", node.TransportMode);
        Assert.Equal("ws", node.Inbounds[0].Network);
        Assert.Equal("/ws", node.Inbounds[0].Path);
    }

    [Fact]
    public void Build_MissingConfigFile_FallsBackToEnvAndReportsReadError()
    {
        var node = XrayNodeConfigReporter.Build(Env(new()
        {
            ["CONFIG_PATH"] = Path.Combine(_dir, "nope.json"),
            ["XRAY_TRANSPORT_MODE"] = "TCP",
            ["XRAY_XHTTP_ENABLED"] = "true",
            ["XRAY_XHTTP_PORT"] = "2999",
            ["XRAY_XHTTP_PATH"] = "/x"
        }));

        Assert.Equal("plain", node.TransportMode);
        Assert.NotNull(node.ConfigReadError);
        Assert.Empty(node.Inbounds);
        Assert.False(node.Xhttp.Present);
        Assert.Equal(2999, node.Xhttp.Port);
        Assert.Equal("primary", node.ClientLinkTransportEffective);
    }

    [Fact]
    public void Build_CorruptConfig_DoesNotThrow()
    {
        var path = Path.Combine(_dir, "config.json");
        File.WriteAllText(path, "{ not json");

        var node = XrayNodeConfigReporter.Build(Env(new() { ["CONFIG_PATH"] = path }));

        Assert.NotNull(node.ConfigReadError);
    }

    [Fact]
    public void Build_CountsBlocklistRules()
    {
        var path = WriteConfig(new
        {
            inbounds = new object[] { new { tag = "vless-in", protocol = "vless", port = 443 } },
            routing = new
            {
                rules = new object[]
                {
                    new { type = "field", inboundTag = new[] { "api" }, outboundTag = "api" },
                    new { type = "field", domain = new[] { "domain:a.ru", "domain:b.ru" }, outboundTag = "blocked" },
                    new { type = "field", ip = new[] { "10.0.0.0/8" }, outboundTag = "blocked" }
                }
            }
        });

        var node = XrayNodeConfigReporter.Build(Env(new() { ["CONFIG_PATH"] = path }));

        Assert.Equal(3, node.BlocklistRuleCount);
    }
}
