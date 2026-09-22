using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// Notices a dashboard appearing. Each check reads one timestamp, and the file itself is parsed only
/// when that timestamp moves, so a run with no dashboard pays almost nothing for looking.
/// </summary>
internal sealed class DashboardLocator(string path, Func<int, bool>? isAlive = null)
{
    private DateTime _lastSeen = DateTime.MinValue;

    public DashboardAddress? Poll()
    {
        DateTime stamp;
        try
        {
            // A missing file reports 1601-01-01 rather than throwing, which is a timestamp like any other.
            stamp = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (stamp == _lastSeen)
        {
            return null;
        }

        _lastSeen = stamp;
        return DashboardAddressFile.TryRead(path, isAlive);
    }

    /// <summary>Makes the next poll read the file even if it has not changed: a connection to it was lost.</summary>
    public void Forget() => _lastSeen = DateTime.MinValue;
}
