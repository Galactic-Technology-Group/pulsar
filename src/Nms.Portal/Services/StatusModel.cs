using System.Globalization;
using System.Text.Json;
using Nms.Data.Entities;
using Nms.Shared;
using Nms.Shared.Contracts;
using Nms.Shared.Snmp;

namespace Nms.Portal.Services;

/// <summary>A state with the words that go next to its mark. Status is never shown by color alone.</summary>
/// <param name="Setup">Still being set up: worth saying, but not a problem.</param>
public readonly record struct Status(TimelineState State, string Text, bool Setup = false)
{
    public bool IsProblem => State != TimelineState.Up && !Setup;
}

/// <summary>Turns API data into what the status pages say. No I/O, so every page words the same situation the same way.</summary>
public static class StatusModel
{
    public static string Css(TimelineState s) => s switch { TimelineState.Up => "up", TimelineState.OverLimit => "warn", TimelineState.Down => "down", _ => "nodata" };

    /// <summary>Order for lists: worst first.</summary>
    public static int Severity(TimelineState s) => s switch { TimelineState.Down => 0, TimelineState.NoData => 1, TimelineState.OverLimit => 2, _ => 3 };

    public static Status OfSite(SiteSummary s, IEnumerable<IncidentView> openAtSite)
    {
        if (s.Gateway == CheckState.Down) return new(TimelineState.Down, "Gateway unreachable");
        if (s.AgentsTotal == 0) return new(TimelineState.NoData, "No agent yet", true);
        if (s.AgentsOnline == 0) return new(TimelineState.NoData, "Agent offline");
        if (s.Down > 0) return new(TimelineState.Down, Count(s.Down, "check") + " down");
        if (s.Stale > 0) return new(TimelineState.NoData, "No recent results" + (s.Stale == s.Up + s.Degraded + s.Unknown ? "" : $" from {Count(s.Stale, "check")}"));
        var over = openAtSite.Count(i => i.Kind == IncidentKind.Threshold);
        if (over > 0) return new(TimelineState.OverLimit, Count(over, "reading") + " over limit");
        if (s.Degraded > 0) return new(TimelineState.OverLimit, Count(s.Degraded, "check") + " missing answers");
        if (s.Up == 0) return new(TimelineState.NoData, s.Devices == 0 ? "No devices yet" : "Waiting for results", s.Devices == 0);
        return new(TimelineState.Up, "Up");
    }

    /// <param name="agentsOnline">Whether any agent at the site can reach devices now. Ignored for the gateway, which Azure probes.</param>
    public static Status OfDevice(Device d, bool agentsOnline, IEnumerable<IncidentView> openAtSite, DateTimeOffset now)
    {
        if (d.Kind == DeviceKind.Host && !agentsOnline) return new(TimelineState.NoData, "No data");
        var checks = d.Checks.Where(c => c.Enabled).ToList();
        if (checks.Count == 0) return new(TimelineState.NoData, "Not checked");
        var down = checks.Where(c => Current(c, now) == CheckState.Down).ToList();
        if (down.Count > 0) return new(TimelineState.Down, down.Count == checks.Count ? "Down" : CheckName(down[0]) + " down");
        if (checks.Any(c => IsStale(c, now))) return new(TimelineState.NoData, "No recent results");
        var limit = openAtSite.Where(i => i.Kind == IncidentKind.Threshold && i.DeviceId == d.Id).OrderByDescending(i => i.OpenedUtc).FirstOrDefault();
        if (limit is not null) return new(TimelineState.OverLimit, limit.Limit ?? "Over limit");
        if (checks.Any(c => c.State == CheckState.Degraded)) return new(TimelineState.OverLimit, "Missing answers");
        if (checks.All(c => c.State == CheckState.Unknown)) return new(TimelineState.NoData, "Waiting for results");
        return new(TimelineState.Up, "Up");
    }

    public static bool IsStale(Check c, DateTimeOffset now) => ResultTime.IsStale(c.LastResultUtc, c.IntervalSec, now);

    /// <summary>The check's state, or Unknown once its results stopped arriving: an old answer must not read as a current one.</summary>
    public static CheckState Current(Check c, DateTimeOffset now) => IsStale(c, now) ? CheckState.Unknown : c.State;

    /// <summary>"Down for 17 min": how long the current state has lasted, when that is known.</summary>
    public static string Headline(Device d, Status status, IEnumerable<IncidentView> openAtSite, DateTimeOffset now)
    {
        var mine = openAtSite.Where(i => i.DeviceId == d.Id).ToList();
        DateTimeOffset? since = status.State switch
        {
            TimelineState.Down => mine.Where(i => i.Kind == IncidentKind.CheckDown).Select(i => (DateTimeOffset?)i.OpenedUtc).Min()
                ?? d.Checks.Where(c => c.Enabled && c.State == CheckState.Down).Min(c => c.StateChangedUtc),
            TimelineState.OverLimit => mine.Where(i => i.Kind == IncidentKind.Threshold).OrderByDescending(i => i.OpenedUtc).Select(i => (DateTimeOffset?)i.OpenedUtc).FirstOrDefault(),
            _ => null,
        };
        return since is { } t ? $"{status.Text} for {Span(now - t)}" : status.Text;
    }

    public static string CheckName(Check c) => CheckName(c.Type, c.Port, c.SnmpTemplate);
    public static string CheckName(CheckType type, int? port, string? template = null) => type switch
    {
        CheckType.Icmp => "Ping",
        CheckType.TcpPort => $"TCP port {port}",
        CheckType.Http => port is null ? "Web" : $"Web, port {port}",
        CheckType.GatewayPing => port is null ? "Ping from Azure" : $"TCP port {port} from Azure",
        CheckType.Snmp => SnmpTemplates.Find(template) is { } t ? $"SNMP, {t.Name}" : "SNMP",
        _ => type.ToString(),
    };

    public static string Title(IncidentView i) => i.Kind switch
    {
        IncidentKind.AgentOffline => "Agent offline",
        IncidentKind.GatewayDown => "Gateway unreachable",
        IncidentKind.Threshold when i.DeviceName is not null => $"{i.DeviceName}: {i.Limit ?? "over limit"}",
        IncidentKind.CheckDown when i.DeviceName is not null => $"{i.DeviceName} is down",
        _ => i.Summary,
    };

    /// <summary>The second line of a problem: what failed, or the diagnosis the worker wrote.</summary>
    public static string Detail(IncidentView i) => i.Kind == IncidentKind.CheckDown && i.CheckType is { } type
        ? $"No answer to {(type == CheckType.Icmp ? "ping" : CheckName(type, i.Port))}" : i.Summary;

    public static TimelineState StateOf(IncidentView i) => i.ClosedUtc is not null ? TimelineState.Up : i.Kind switch
    {
        IncidentKind.AgentOffline => TimelineState.NoData, IncidentKind.Threshold => TimelineState.OverLimit, _ => TimelineState.Down,
    };

    /// <summary>Where a click on the problem goes: the site with the device's panel open, one page away from its readings.</summary>
    public static string Link(IncidentView i) => i.DeviceId is { } d ? $"sites/{i.SiteId}?device={d}" : $"sites/{i.SiteId}";

    // ---- Readings ----------------------------------------------------------------------------------

    public static List<MetricSampleDto> Readings(Check c)
    {
        if (string.IsNullOrEmpty(c.LastMetricsJson)) return [];
        try { return JsonSerializer.Deserialize<List<MetricSampleDto>>(c.LastMetricsJson, NmsJson.Options) ?? []; }
        catch (JsonException) { return []; }
    }

    public sealed record KeyReading(Check Check, SnmpTemplateMetric Metric, string? Instance, double Value);

    // The one figure worth a table column, best first.
    private static readonly string[] KeyMetrics = ["upsChargeRemaining", "apcBatteryCapacity", "cpsBatteryCapacity", "apcProbeTemperature", "hrProcessorLoad"];

    /// <summary>The device's most telling SNMP reading; for a table metric (CPU cores, probes) the highest row. Null when it has none.</summary>
    public static KeyReading? Key(Device d)
    {
        foreach (var key in KeyMetrics)
            foreach (var c in d.Checks.Where(c => c.Enabled && c.Type == CheckType.Snmp))
                if (SnmpTemplates.Find(c.SnmpTemplate)?.Metric(key) is { } m && Readings(c).Where(r => r.Key == key).MaxBy(r => r.Value) is { } r)
                    return new KeyReading(c, m, r.Instance, r.Value);
        return null;
    }

    /// <summary>The check whose response time stands for the device: ping when there is one.</summary>
    public static Check? LatencyCheck(Device d) => d.Checks.Where(c => c.Enabled && c.Type != CheckType.Snmp).OrderBy(c => c.Type == CheckType.Icmp ? 0 : 1).FirstOrDefault()
        ?? d.Checks.FirstOrDefault(c => c.Enabled);

    public static string Reading(Device d, Status status)
    {
        // A reading from before the outage would look current.
        if (status.State == TimelineState.NoData) return "–";
        if (Key(d) is { } k && k.Check.State != CheckState.Down) return k.Metric.Format(k.Value);
        return LatencyCheck(d) switch
        {
            { State: CheckState.Down } => "No answer",
            { LastLatencyMs: { } ms } => $"{ms} ms",
            _ => "–",
        };
    }

    // ---- Words -------------------------------------------------------------------------------------

    public static string Count(int n, string noun) => $"{n.ToString(CultureInfo.InvariantCulture)} {noun}{(n == 1 ? "" : "s")}";

    /// <summary>"40 s", "17 min", "3 h 5 min", "2 d 4 h".</summary>
    public static string Span(TimeSpan t) => t switch
    {
        { TotalSeconds: < 1 } => "0 s",
        { TotalMinutes: < 1 } => $"{(int)t.TotalSeconds} s",
        { TotalHours: < 1 } => $"{(int)t.TotalMinutes} min",
        { TotalDays: < 1 } => t.Minutes == 0 ? $"{(int)t.TotalHours} h" : $"{(int)t.TotalHours} h {t.Minutes} min",
        _ => t.Hours == 0 ? $"{(int)t.TotalDays} d" : $"{(int)t.TotalDays} d {t.Hours} h",
    };

    public static string Ago(DateTimeOffset? t) => t is { } v ? Span(DateTimeOffset.UtcNow - v) + " ago" : "never";

    /// <summary>What a status strip shows, in words: its tooltip and its text for screen readers.</summary>
    public static string Describe(IReadOnlyList<TimelineSpan> spans)
    {
        if (spans.Count == 0) return "No history";
        if (spans.All(s => s.State == TimelineState.Up)) return "Up for the last 24 hours";
        if (spans.All(s => s.State == TimelineState.NoData)) return "No data for the last 24 hours";
        var parts = new[] { (TimelineState.Down, "down"), (TimelineState.OverLimit, "over limit"), (TimelineState.NoData, "no data") }
            .Select(x => (x.Item2, Total: spans.Where(s => s.State == x.Item1).Aggregate(TimeSpan.Zero, (a, s) => a + (s.To - s.From))))
            .Where(x => x.Total > TimeSpan.Zero).Select(x => $"{x.Item1} {Span(x.Total)}");
        return "Last 24 hours: " + string.Join(", ", parts);
    }
}
