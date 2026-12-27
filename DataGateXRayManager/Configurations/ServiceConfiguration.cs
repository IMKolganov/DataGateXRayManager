using System.Threading.RateLimiting;
using DataGateXRayManager.Helpers;
using DataGateMonitor.SharedModels.DataGateXRayManager.Models;
using DataGateXRayManager.Services;
using DataGateXRayManager.Services.Interfaces;
using DataGateXRayManager.Services.Proxy;
using DataGateXRayManager.Services.XRayServices;
using DataGateXRayManager.Services.XRayTelnet;
using DataGateXRayManager.Services.TrafficFlow;

namespace DataGateXRayManager.Configurations;

public static class ServiceConfiguration
{
    public static void ConfigureServices(this IServiceCollection services, IConfiguration config)
    {
        services.AddScoped<IClientLinkService, ClientLinkService>();

        services.AddSingleton<IXrayClientStoreLock, XrayClientStoreLock>();
        services.AddSingleton<IXrayClientStore, XrayClientStore>();
        services.AddSingleton<IXrayDnsIdentityScriptRunner, ProcessXrayDnsIdentityScriptRunner>();
        services.AddSingleton<IXrayDnsIdentitySyncService, XrayDnsIdentitySyncService>();
        services.AddScoped<IXRayUserService, XRayUserService>();
        // Singleton: compares traffic counters with the previous poll to spot online-map leftovers.
        services.AddSingleton<IXrayStaleOnlineSessionFilter, XrayStaleOnlineSessionFilter>();
        services.AddScoped<IXRayActiveSessionsService, XRayActiveSessionsService>();

        services.AddRateLimiter(options =>
        {
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: context.User?.Identity?.Name ?? context.Request.Headers.Host.ToString(),
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        AutoReplenishment = true,
                        PermitLimit = 100,
                        Window = TimeSpan.FromMinutes(1)
                    }));
        });

        services.AddSingleton<IDataPathResolver, DataPathResolver>();

        services.AddMemoryCache();
        services.AddHttpClient<IExternalIpAddressService, ExternalIpAddressService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
        });

        services.AddHttpClient<MicroserviceJwtValidator>(client =>
        {
            client.BaseAddress = BackendBaseAddress.TryResolve(config);
            BackendClientIdentity.Apply(client);
        });

        services.AddSingleton<IMicroserviceJwtValidator>(sp =>
        {
            var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(MicroserviceJwtValidator));
            var logger = sp.GetRequiredService<ILogger<MicroserviceJwtValidator>>();
            return new MicroserviceJwtValidator(client, logger);
        });

        services.AddHostedService<MicroserviceJwtValidatorInitializer>();

        services.AddHttpClient(VpnServerAnnounceHostedService.HttpClientName, client =>
        {
            client.BaseAddress = BackendBaseAddress.TryResolve(config);
            BackendClientIdentity.Apply(client);
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        services.AddHostedService<VpnServerAnnounceHostedService>();

        services.AddHostedService<XrayStoreRehydrateHostedService>();

        services.Configure<XRayManagementOptions>(config.GetSection("XRayManagement"));
        services.AddSingleton<XRayProcessApi>();
        services.AddSingleton<IXRayProcessApiRunner>(sp => sp.GetRequiredService<XRayProcessApi>());
        services.AddSingleton<XRayCoreApiCapabilities>();
        services.AddSingleton<XRayManagementSignalService>();
        services.AddHostedService<XRayAccessLogTailHostedService>();
        services.AddSingleton<TrafficFlowSubscribers>();
        services.AddHostedService<TrafficFlowBroadcastService>();

        services.ConfigureProxy(config);

        services.ConfigurePiHole(config);

        services.AddControllers().AddNewtonsoftJson();
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen();
    }
}
