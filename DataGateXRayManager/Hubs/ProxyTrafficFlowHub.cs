using DataGateXRayManager.Services.TrafficFlow;
using Microsoft.AspNetCore.SignalR;

namespace DataGateXRayManager.Hubs;

public class ProxyTrafficFlowHub(TrafficFlowSubscribers subscribers) : Hub
{
    public override Task OnConnectedAsync()
    {
        subscribers.Add();
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        subscribers.Remove();
        return base.OnDisconnectedAsync(exception);
    }
}
