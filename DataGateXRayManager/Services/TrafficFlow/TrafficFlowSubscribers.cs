namespace DataGateXRayManager.Services.TrafficFlow;

public sealed class TrafficFlowSubscribers
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public void Add() => Interlocked.Increment(ref _count);

    public void Remove() => Interlocked.Decrement(ref _count);
}
