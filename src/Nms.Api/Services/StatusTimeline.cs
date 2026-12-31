using Nms.Data.Entities;
using Nms.Shared;
using Nms.Shared.Contracts;

namespace Nms.Api.Services;

/// <summary>
/// Turns incidents into the "last 24 hours" strips. Incidents already mark when each outage began and ended, so this
/// reads a handful of rows instead of aggregating every raw result of every check.
/// </summary>
public static class StatusTimeline
{
    public const int MaxHours = 168;

    /// <summary>A period in which something was wrong. <paramref name="To"/> null means it is still going on.</summary>
    public readonly record struct Period(DateTimeOffset From, DateTimeOffset? To, TimelineState State);

    /// <summary>A site whose line is down is down, although nothing at it can be measured.</summary>
    public static int SiteRank(TimelineState s) => s switch { TimelineState.Down => 3, TimelineState.NoData => 2, TimelineState.OverLimit => 1, _ => 0 };

    /// <summary>A device behind an offline agent is unknown, whatever its last known state was.</summary>
    public static int DeviceRank(TimelineState s) => s switch { TimelineState.NoData => 3, TimelineState.Down => 2, TimelineState.OverLimit => 1, _ => 0 };

    public static TimelineState StateOf(IncidentKind kind) => kind switch
    {
        IncidentKind.AgentOffline => TimelineState.NoData,
        IncidentKind.Threshold => TimelineState.OverLimit,
        _ => TimelineState.Down,
    };

    public static Period ToPeriod(Incident i) => new(i.OpenedUtc, i.ClosedUtc, StateOf(i.Kind));

    /// <summary>
    /// The time since results stopped arriving, when every check that ever reported has gone quiet. No incident marks
    /// this, because incidents are opened by results.
    /// </summary>
    public static IEnumerable<Period> Silence(IEnumerable<(DateTimeOffset? LastResultUtc, int IntervalSec)> checks, DateTimeOffset now)
    {
        var reported = checks.Where(c => c.LastResultUtc is not null).ToList();
        return reported.Count > 0 && reported.All(c => ResultTime.IsStale(c.LastResultUtc, c.IntervalSec, now))
            ? [new Period(reported.Max(c => c.LastResultUtc!.Value), null, TimelineState.NoData)] : [];
    }

    /// <summary>
    /// Contiguous spans covering <paramref name="from"/>..<paramref name="to"/>. Where periods overlap the highest
    /// <paramref name="rank"/> wins; where there are none the state is Up. Before <paramref name="monitoredSince"/>
    /// (null: never monitored) it is NoData.
    /// </summary>
    public static IReadOnlyList<TimelineSpan> Build(DateTimeOffset from, DateTimeOffset to, DateTimeOffset? monitoredSince,
        IEnumerable<Period> periods, Func<TimelineState, int> rank)
    {
        if (to <= from) return [];
        if (monitoredSince is not { } since || since >= to) return [new TimelineSpan(from, to, TimelineState.NoData)];

        var start = since > from ? since : from;
        var clipped = periods.Select(p => (From: p.From < start ? start : p.From, To: p.To is { } end && end < to ? end : to, p.State))
            .Where(p => p.To > p.From).ToList();
        var edges = clipped.SelectMany(p => new[] { p.From, p.To }).Append(start).Append(to).Distinct().Order().ToList();

        var spans = new List<TimelineSpan>();
        if (start > from) spans.Add(new TimelineSpan(from, start, TimelineState.NoData));
        for (var i = 0; i < edges.Count - 1; i++)
        {
            var (a, b) = (edges[i], edges[i + 1]);
            var state = clipped.Where(p => p.From <= a && p.To >= b).Select(p => p.State).DefaultIfEmpty(TimelineState.Up).MaxBy(rank);
            if (spans.Count > 0 && spans[^1].State == state) spans[^1] = spans[^1] with { To = b };
            else spans.Add(new TimelineSpan(a, b, state));
        }
        return spans;
    }
}
