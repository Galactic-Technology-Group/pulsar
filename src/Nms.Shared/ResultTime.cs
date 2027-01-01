namespace Nms.Shared;

/// <summary>Rules about the time of a check result that the API and the portal must agree on.</summary>
public static class ResultTime
{
    /// <summary>
    /// PostgreSQL keeps microseconds; .NET clocks tick ten times finer. A time compared with a stored one must be cut
    /// to what the database kept, or a row never equals its own stored copy.
    /// </summary>
    public static DateTimeOffset Stored(DateTimeOffset t) => t.AddTicks(-(t.Ticks % TimeSpan.TicksPerMicrosecond));

    /// <summary>True when results stopped arriving, so the check's last state says nothing about now. False before the first result.</summary>
    public static bool IsStale(DateTimeOffset? lastResultUtc, int intervalSec, DateTimeOffset now) =>
        lastResultUtc is { } last && now - last > TimeSpan.FromSeconds(Math.Max(300, 3L * intervalSec));
}
