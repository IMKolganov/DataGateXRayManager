using DataGateMonitor.SharedModels.DataGateXRayManager.XrayClients;
using DataGateXRayManager.Services.TrafficFlow;

namespace DataGateXRayManager.Tests.Services;

public class TrafficFlowCalculatorTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly XrayClientSessionDto[] Sessions =
    [
        new() { Email = "a@x", RemoteAddress = "127.0.0.1", ProxyRealIp = "203.0.113.5:40000", Username = "a@x" }
    ];

    private static Dictionary<string, UserTrafficCounters> Counters(long up, long down) =>
        new() { ["a@x"] = new UserTrafficCounters(up, down) };

    [Fact]
    public void ParseCounters_ReadsBothDirections_AndMissingValueAsZero()
    {
        var counters = TrafficFlowCalculator.ParseCounters(
            """{"stat":[{"name":"user>>>a@x>>>traffic>>>uplink","value":"42"},{"name":"user>>>a@x>>>traffic>>>downlink"},{"name":"inbound>>>in>>>traffic>>>uplink","value":7}]}""");

        Assert.Equal(new UserTrafficCounters(42, 0), Assert.Single(counters).Value);
    }

    [Fact]
    public void Build_ReportsBytesPerSecond_AndRealClientIp()
    {
        var sut = new TrafficFlowCalculator();
        sut.Build(Sessions, Counters(1000, 5000), Start);

        var flow = Assert.Single(sut.Build(Sessions, Counters(3000, 25_000), Start.AddSeconds(2)));

        Assert.Equal(1000, flow.ClientToServerBytesDelta);
        Assert.Equal(10_000, flow.ServerToClientBytesDelta);
        Assert.Equal("203.0.113.5:40000", flow.RealClientIp);
        Assert.False(flow.IsIdle);
    }

    [Fact]
    public void Build_MarksUnchangedCountersIdle()
    {
        var sut = new TrafficFlowCalculator();
        sut.Build(Sessions, Counters(1000, 5000), Start);

        var flow = Assert.Single(sut.Build(Sessions, Counters(1000, 5000), Start.AddSeconds(12)));

        Assert.True(flow.IsIdle);
        Assert.Equal(0, flow.ClientToServerBytesDelta);
    }
}

public class TrafficFlowCalculatorEdgeTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static XrayClientSessionDto Session(string email) => new() { Email = email, RemoteAddress = "203.0.113.5" };

    private static Dictionary<string, UserTrafficCounters> Counters(long up) =>
        new() { ["a@x"] = new UserTrafficCounters(up, up) };

    [Fact]
    public void Build_CounterReset_DoesNotReportNegativeRate()
    {
        var sut = new TrafficFlowCalculator();
        sut.Build([Session("a@x")], Counters(5000), Start);

        var flow = Assert.Single(sut.Build([Session("a@x")], Counters(10), Start.AddSeconds(2)));

        Assert.Equal(0, flow.ClientToServerBytesDelta);
    }

    [Fact]
    public void Build_SkipsDuplicatesAndUsersWithoutCounters()
    {
        var sut = new TrafficFlowCalculator();

        var flows = sut.Build([Session("a@x"), Session("a@x"), Session("b@x"), Session("")], Counters(1), Start);

        Assert.Equal("a@x", Assert.Single(flows).ConnectionId);
        Assert.Equal("203.0.113.5", flows[0].RealClientIp);
    }

    [Fact]
    public void Build_ReconnectedUser_StartsWithoutRate()
    {
        var sut = new TrafficFlowCalculator();
        sut.Build([Session("a@x")], Counters(100), Start);
        sut.Build([], Counters(100), Start.AddSeconds(2));

        var flow = Assert.Single(sut.Build([Session("a@x")], Counters(9000), Start.AddSeconds(4)));

        Assert.Equal(0, flow.ClientToServerBytesDelta);
    }

    /// <summary>Verbatim output of <c>xray api statsquery</c> from core 26.10.21.</summary>
    [Fact]
    public void ParseCounters_ReadsRealCoreOutput()
    {
        const string output = """
            {
                "stat": [
                    { "name": "user>>>probe@test>>>traffic>>>uplink", "value": 82 },
                    { "name": "user>>>probe@test>>>traffic>>>downlink", "value": 9531668 }
                ]
            }
            """;

        Assert.Equal(new UserTrafficCounters(82, 9531668), TrafficFlowCalculator.ParseCounters(output)["probe@test"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    public void ParseCounters_EmptyOutput_IsEmpty(string output) =>
        Assert.Empty(TrafficFlowCalculator.ParseCounters(output));
}
