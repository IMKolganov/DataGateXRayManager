using System.Reflection;
using DataGateMonitor.SharedModels.DataGateXRayManager.Info;
using DataGateMonitor.SharedModels.Responses;
using DataGateXRayManager.Helpers;
using DataGateXRayManager.Services.Interfaces;
using DataGateXRayManager.Services.XRayServices;
using Microsoft.AspNetCore.Mvc;

namespace DataGateXRayManager.Controllers;

[ApiController]
[Route("api/info")]
public class IndexController(
    IConfiguration config,
    IWebHostEnvironment env,
    ILogger<IndexController> logger,
    IExternalIpAddressService externalIpAddressService)
    : ControllerBase
{
    /// <summary>A broken config.json must never break /api/info (the dashboard polls it for the manager version).</summary>
    private XrayNodeConfigResponse? BuildNodeConfig()
    {
        try
        {
            return XrayNodeConfigReporter.Build(config);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to build the Xray node config report for /api/info");
            return null;
        }
    }

    [HttpGet]
    public async Task<ActionResult<ApiResponse<RootXrayInfoResponse>>> Get(CancellationToken cancellationToken)
    {
        try
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "Unknown version";
            string? publicIp = null;
            try
            {
                // Same chain as self-announce: PUBLIC_IP / XRAY__IP → domain DNS → external lookup.
                publicIp = await VpnServerAnnounceApiUrlResolver.ResolvePublicIpForAnnounceAsync(
                    config, externalIpAddressService, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to resolve PublicIp for /api/info");
            }

            var dns1 = config["DNS1"];
            var dns2 = config["DNS2"];
            var response = new RootXrayInfoResponse
            {
                Version = version,
                Environment = env.EnvironmentName,
                Application = "DataGateXRayManager",
                Description =
                    "Manages XRay (VLESS) clients: certificates, client links, WebSocket proxy. Events: POST /api/vpn-events/* (hooks), SignalR /hubs/xray-event (ClientConnected/Disconnected, AccessLogRecord from access.log JSON, AccessLogRaw fallback).",
                PublicIp = publicIp,
                Config = new ConfigInfoResponse
                {
                    Dns1 = dns1,
                    Dns2 = dns2,
                    ClientDnsServers = XrayClientDnsInfo.BuildClientDnsServers(dns1, dns2),
                    DnsIdentityEnabled = XrayClientDnsInfo.IsDnsIdentityEnabled(config),
                    VpnSubnet = config["VPN_SUBNET"],
                    VpnNetmask = config["VPN_NETMASK"],
                    DataDir = config["DATA_DIR"],
                    Port = config["PORT"],
                    ApiPort = config["API_PORT"],
                    Proto = config["PROTO"],
                    XRayManagement = new XRayManagementInfoResponse
                    {
                        Host = config["XRayManagement:Host"],
                        Port = config["XRayManagement:Port"],
                        InboundTag = config["XRay:InboundTag"]
                    },
                    BackendBaseUrl = config["Backend:BaseUrl"],
                    Node = BuildNodeConfig()
                }
            };
            return Ok(ApiResponse<RootXrayInfoResponse>.SuccessResponse(response));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error getting info");
            return BadRequest(ApiResponse<RootXrayInfoResponse>.ErrorResponse(ex.Message));
        }
    }
}
