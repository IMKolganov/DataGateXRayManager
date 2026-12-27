using System.Globalization;
using DataGateMonitor.SharedModels.DataGateXRayManager.XrayClients;
using Newtonsoft.Json.Linq;

namespace DataGateXRayManager.Services.TrafficFlow;

public readonly record struct UserTrafficCounters(long Uplink, long Downlink);

/// <summary>Turns successive samples of Xray per-user byte counters into flow updates.</summary>
public sealed class TrafficFlowCalculator
{
    private static readonly TimeSpan IdleThreshold = TimeSpan.FromSeconds(10);

    private readonly Dictionary<string, Sample> _previous = new(StringComparer.Ordinal);

    public void Reset() => _previous.Clear();

    public List<TrafficFlowUpdate> Build(
        IReadOnlyList<XrayClientSessionDto> sessions,
        IReadOnlyDictionary<string, UserTrafficCounters> counters,
        DateTime nowUtc)
    {
        var result = new List<TrafficFlowUpdate>(sessions.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var session in sessions)
        {
            var email = session.Email?.Trim();
            if (string.IsNullOrEmpty(email) || !seen.Add(email) || !counters.TryGetValue(email, out var now))
                continue;

            var known = _previous.TryGetValue(email, out var old);
            var seconds = known ? Math.Max(0.001, (nowUtc - old.AtUtc).TotalSeconds) : 0;
            var up = known ? PerSecond(now.Uplink - old.Counters.Uplink, seconds) : 0;
            var down = known ? PerSecond(now.Downlink - old.Counters.Downlink, seconds) : 0;
            var lastActivity = !known || up > 0 || down > 0 ? nowUtc : old.LastActivityUtc;
            _previous[email] = new Sample(now, nowUtc, lastActivity);

            result.Add(new TrafficFlowUpdate
            {
                ConnectionId = email,
                IsIdle = nowUtc - lastActivity >= IdleThreshold,
                RealClientIp = string.IsNullOrWhiteSpace(session.ProxyRealIp)
                    ? session.RemoteAddress
                    : session.ProxyRealIp,
                ClientRef = email,
                Username = session.Username,
                Email = email,
                ClientToServerBytesTotal = now.Uplink,
                ServerToClientBytesTotal = now.Downlink,
                ClientToServerBytesDelta = up,
                ServerToClientBytesDelta = down,
                ConnectedAtUtc = session.ConnectedSince.UtcDateTime,
                LastActivityAtUtc = lastActivity,
                EmittedAtUtc = nowUtc
            });
        }

        foreach (var gone in _previous.Keys.Where(k => !seen.Contains(k)).ToList())
            _previous.Remove(gone);

        return result;
    }

    /// <summary>Parses <c>xray api statsquery</c>: <c>{"stat":[{"name":"user>>>email>>>traffic>>>uplink","value":1}]}</c>.</summary>
    public static Dictionary<string, UserTrafficCounters> ParseCounters(string stdout)
    {
        var result = new Dictionary<string, UserTrafficCounters>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(stdout))
            return result;

        var root = JObject.Parse(stdout);
        if ((root["stat"] ?? root["Stat"]) is not JArray stats)
            return result;

        foreach (var stat in stats.OfType<JObject>())
        {
            var parts = ((string?)stat["name"] ?? (string?)stat["Name"])?.Split(">>>");
            if (parts is not ["user", var email, "traffic", var direction])
                continue;

            // A counter that is still zero comes without a value.
            var raw = (stat["value"] ?? stat["Value"])?.ToString();
            _ = long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value);

            result.TryGetValue(email, out var current);
            result[email] = direction == "uplink"
                ? current with { Uplink = value }
                : current with { Downlink = value };
        }

        return result;
    }

    private static long PerSecond(long bytes, double seconds) =>
        bytes > 0 ? (long)Math.Round(bytes / seconds) : 0;

    private readonly record struct Sample(UserTrafficCounters Counters, DateTime AtUtc, DateTime LastActivityUtc);
}
