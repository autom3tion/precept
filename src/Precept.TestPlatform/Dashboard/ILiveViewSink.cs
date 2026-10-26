using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>What the registry needs from a connected dashboard. The feed provides it; tests fake it.</summary>
internal interface ILiveViewSink
{
    void Post(DashboardMessage message);

    Task OfferFrame(uint streamId, byte[] frame);

    void DropFrames(uint streamId);

    /// <summary>One line for the run's output. Never throws.</summary>
    void Warn(string message);
}
