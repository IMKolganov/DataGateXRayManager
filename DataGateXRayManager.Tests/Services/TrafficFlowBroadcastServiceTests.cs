using DataGateMonitor.SharedModels.DataGateXRayManager.XrayClients;
using DataGateXRayManager.Hubs;
using DataGateXRayManager.Services.TrafficFlow;
using DataGateXRayManager.Services.XRayServices;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DataGateXRayManager.Tests.Services;

public class TrafficFlowBroadcastServiceTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly Mock<IXRayProcessApiRunner> _xray = new();
    private readonly Mock<IXRayActiveSessionsService> _sessions = new();
    private readonly Mock<IClientProxy> _clients = new();
    private readonly TrafficFlowSubscribers _subscribers = new();
    private readonly List<List<TrafficFlowUpdate>> _sent = [];

    private TrafficFlowBroadcastService CreateSut(params XrayClientSessionDto[] online)
    {
        _sessions.Setup(x => x.GetActiveClientsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XrayClientsEnvelope { Clients = [.. online], PolledAt = Start });
        _xray.Setup(x => x.RunApiVerbAsync(It.IsAny<IReadOnlyList<string>>(), null, It.IsAny<CancellationToken>(),
                It.IsAny<XRayApiCallOptions>()))
            .ReturnsAsync("""{"stat":[{"name":"user>>>a@x>>>traffic>>>uplink","value":10}]}""");
        _clients.Setup(x => x.SendCoreAsync("TrafficFlowUpdated", It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, object?[], CancellationToken>((_, args, _) => _sent.Add((List<TrafficFlowUpdate>)args[0]!))
            .Returns(Task.CompletedTask);

        var hub = new Mock<IHubContext<ProxyTrafficFlowHub>>();
        hub.Setup(x => x.Clients.All).Returns(_clients.Object);
        var provider = new ServiceCollection().AddSingleton(_sessions.Object).BuildServiceProvider();

        return new TrafficFlowBroadcastService(_xray.Object, provider.GetRequiredService<IServiceScopeFactory>(),
            _subscribers, hub.Object, NullLogger<TrafficFlowBroadcastService>.Instance);
    }

    private static XrayClientSessionDto Online => new() { Email = "a@x", RemoteAddress = "203.0.113.5", Username = "a@x" };

    [Fact]
    public async Task NoSubscribers_DoesNotTouchXray()
    {
        await CreateSut(Online).SampleAsync(Start, CancellationToken.None);

        _sessions.VerifyNoOtherCalls();
        _xray.VerifyNoOtherCalls();
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task NobodyOnline_SkipsCounterQuery()
    {
        _subscribers.Add();

        await CreateSut().SampleAsync(Start, CancellationToken.None);

        _xray.VerifyNoOtherCalls();
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task SendsEverySample_ButListsSessionsLessOften()
    {
        _subscribers.Add();
        var sut = CreateSut(Online);

        for (var second = 0; second <= 10; second += 2)
            await sut.SampleAsync(Start.AddSeconds(second), CancellationToken.None);

        Assert.Equal(6, _sent.Count);
        Assert.Equal("a@x", Assert.Single(_sent[^1]).ConnectionId);
        _sessions.Verify(x => x.GetActiveClientsAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Hub_CountsSubscribers()
    {
        var hub = new ProxyTrafficFlowHub(_subscribers);
        var context = new Mock<HubCallerContext>();
        hub.Context = context.Object;

        await hub.OnConnectedAsync();
        Assert.Equal(1, _subscribers.Count);
        await hub.OnDisconnectedAsync(null);
        Assert.Equal(0, _subscribers.Count);
    }
}
