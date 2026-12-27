using DataGateMonitor.SharedModels.DataGateXRayManager.XrayClients;
using DataGateXRayManager.Hubs;
using DataGateXRayManager.Services.XRayServices;
using Microsoft.AspNetCore.SignalR;

namespace DataGateXRayManager.Services.TrafficFlow;

/// <summary>Samples per-user counters while someone listens on the traffic flow hub.</summary>
public sealed class TrafficFlowBroadcastService(
    IXRayProcessApiRunner xrayApi,
    IServiceScopeFactory scopeFactory,
    TrafficFlowSubscribers subscribers,
    IHubContext<ProxyTrafficFlowHub> hubContext,
    ILogger<TrafficFlowBroadcastService> logger) : BackgroundService
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(2);

    private readonly TrafficFlowCalculator _calculator = new();
    private IReadOnlyList<XrayClientSessionDto> _sessions = [];
    private DateTime _sessionsAt = DateTime.MinValue;

    /// <summary>Listing online clients costs several CLI calls, so it runs less often than the counters.</summary>
    private static readonly TimeSpan SessionsRefreshInterval = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(SampleInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await SampleAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to broadcast traffic flow batch.");
            }
        }
    }

    internal async Task SampleAsync(DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (subscribers.Count == 0)
        {
            _calculator.Reset();
            _sessionsAt = DateTime.MinValue;
            return;
        }

        if (nowUtc - _sessionsAt >= SessionsRefreshInterval)
        {
            using var scope = scopeFactory.CreateScope();
            var envelope = await scope.ServiceProvider.GetRequiredService<IXRayActiveSessionsService>()
                .GetActiveClientsAsync(cancellationToken);
            _sessions = envelope.Clients;
            _sessionsAt = nowUtc;
        }

        if (_sessions.Count == 0)
            return;

        var stdout = await xrayApi.RunApiVerbAsync(["statsquery", "-pattern", "user>>>"], null,
            cancellationToken, XRayApiCallOptions.Default);
        var batch = _calculator.Build(_sessions, TrafficFlowCalculator.ParseCounters(stdout), nowUtc);
        if (batch.Count > 0)
            await hubContext.Clients.All.SendAsync("TrafficFlowUpdated", batch, cancellationToken);
    }
}
