namespace DataGateXRayManager.Services.TrafficFlow;

/// <summary>Same wire shape as the OpenVPN manager's proxy traffic flow, so the dashboard reads both alike.</summary>
public sealed class TrafficFlowUpdate
{
    public required string ConnectionId { get; init; }
    public string Protocol { get; init; } = "tcp";
    public string State { get; init; } = "connected";
    public bool IsConnected { get; init; } = true;
    public required bool IsIdle { get; init; }
    public string? RealClientIp { get; init; }
    public string? ClientRef { get; init; }
    public string? Username { get; init; }
    public string? Email { get; init; }
    public required long ClientToServerBytesTotal { get; init; }
    public required long ServerToClientBytesTotal { get; init; }
    /// <summary>Bytes per second since the previous sample.</summary>
    public required long ClientToServerBytesDelta { get; init; }
    /// <summary>Bytes per second since the previous sample.</summary>
    public required long ServerToClientBytesDelta { get; init; }
    public required DateTime ConnectedAtUtc { get; init; }
    public required DateTime LastActivityAtUtc { get; init; }
    public required DateTime EmittedAtUtc { get; init; }
}
