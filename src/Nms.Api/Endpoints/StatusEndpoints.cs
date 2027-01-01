using Microsoft.EntityFrameworkCore;
using Nms.Api.Auth;
using Nms.Api.Services;
using Nms.Data;
using Nms.Data.Entities;
using Nms.Shared;
using Nms.Shared.Contracts;

namespace Nms.Api.Endpoints;

/// <summary>Read models for status pages: what is wrong now, and how the last hours went. Any signed-in user.</summary>
public static class StatusEndpoints
{
    public static IEndpointRouteBuilder MapStatusEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").RequireAuthorization(Policies.User).WithTags("Status");

        api.MapGet("/dashboard/timeline", (NmsDbContext db, CancellationToken ct, int hours = 24) =>
            SiteTimelinesAsync(db, DateTimeOffset.UtcNow, hours, ct));
        api.MapGet("/sites/{siteId:guid}/timeline", (Guid siteId, NmsDbContext db, CancellationToken ct, int hours = 24) =>
            DeviceTimelinesAsync(db, siteId, DateTimeOffset.UtcNow, hours, ct));
        api.MapGet("/incidents/details", (NmsDbContext db, CancellationToken ct, bool open = true, Guid? siteId = null, int limit = 200) =>
            DetailsAsync(db, open, siteId, limit, ct));
        return app;
    }

    internal static async Task<List<StatusTimelineView>> SiteTimelinesAsync(NmsDbContext db, DateTimeOffset now, int hours, CancellationToken ct)
    {
        var from = now.AddHours(-Math.Clamp(hours, 1, StatusTimeline.MaxHours));
        var sites = await db.Sites.AsNoTracking().OrderBy(s => s.Name).Select(s => new { s.Id, s.CreatedUtc }).ToListAsync(ct);
        // Gateway probes count: they run from Azure and say something about the site before its agent exists.
        var reported = (await db.Checks.AsNoTracking().Where(c => c.LastResultUtc != null).Select(c => c.Device.SiteId).Distinct().ToListAsync(ct)).ToHashSet();
        var fresh = (await db.Checks.AsNoTracking().Where(c => c.Enabled && c.Device.Kind == DeviceKind.Host)
            .Select(c => new { c.Device.SiteId, c.LastResultUtc, c.IntervalSec }).ToListAsync(ct)).ToLookup(c => c.SiteId, c => (c.LastResultUtc, c.IntervalSec));
        var incidents = (await Overlapping(db, from).ToListAsync(ct)).ToLookup(i => i.SiteId);
        return sites.Select(s => new StatusTimelineView(s.Id, StatusTimeline.Build(from, now, reported.Contains(s.Id) ? s.CreatedUtc : null,
            incidents[s.Id].Select(StatusTimeline.ToPeriod).Concat(StatusTimeline.Silence(fresh[s.Id], now)), StatusTimeline.SiteRank))).ToList();
    }

    internal static async Task<List<StatusTimelineView>> DeviceTimelinesAsync(NmsDbContext db, Guid siteId, DateTimeOffset now, int hours, CancellationToken ct)
    {
        var from = now.AddHours(-Math.Clamp(hours, 1, StatusTimeline.MaxHours));
        var devices = await db.Devices.AsNoTracking().Where(d => d.SiteId == siteId).OrderBy(d => d.Name)
            .Select(d => new { d.Id, d.Kind, d.CreatedUtc, Checks = d.Checks.Select(c => new { c.Id, c.Enabled, c.LastResultUtc, c.IntervalSec }).ToList() }).ToListAsync(ct);
        var incidents = await Overlapping(db, from).Where(i => i.SiteId == siteId).ToListAsync(ct);
        return devices.Select(d =>
        {
            var checks = d.Checks.Select(c => c.Id).ToHashSet();
            // The gateway is probed from Azure, so an offline agent does not blind it.
            var mine = incidents.Where(i => i.CheckId is { } c && checks.Contains(c) || i.Kind == IncidentKind.AgentOffline && d.Kind == DeviceKind.Host);
            return new StatusTimelineView(d.Id, StatusTimeline.Build(from, now, d.Checks.Any(c => c.LastResultUtc != null) ? d.CreatedUtc : null,
                mine.Select(StatusTimeline.ToPeriod).Concat(StatusTimeline.Silence(d.Checks.Where(c => c.Enabled).Select(c => (c.LastResultUtc, c.IntervalSec)), now)), StatusTimeline.DeviceRank));
        }).ToList();
    }

    internal static async Task<List<IncidentView>> DetailsAsync(NmsDbContext db, bool open, Guid? siteId, int limit, CancellationToken ct)
    {
        var rows = await (
            from i in db.Incidents.AsNoTracking()
            where (!open || i.ClosedUtc == null) && (siteId == null || i.SiteId == siteId)
            join s in db.Sites.AsNoTracking() on i.SiteId equals s.Id          // a deleted site's incidents are not worth listing
            join c in db.Checks.AsNoTracking() on i.CheckId equals (Guid?)c.Id into cs
            from c in cs.DefaultIfEmpty()
            // Nothing can close an incident whose check is gone, so it is history and never an open problem.
            where !open || i.CheckId == null || c != null
            join t in db.MetricThresholds.AsNoTracking() on i.ThresholdId equals (Guid?)t.Id into ts
            from t in ts.DefaultIfEmpty()
            orderby i.OpenedUtc descending
            select new
            {
                i, SiteName = s.Name,
                DeviceId = c == null ? (Guid?)null : c.DeviceId,
                DeviceName = c == null ? null : c.Device.Name,
                DeviceKind = c == null ? (DeviceKind?)null : c.Device.Kind,
                CheckType = c == null ? (CheckType?)null : c.Type,
                Port = c == null ? null : c.Port,
                Limit = t == null ? null : t.Label,
            }).Take(Math.Clamp(limit, 1, 1000)).ToListAsync(ct);
        return rows.Select(r => new IncidentView(r.i.Id, r.i.Kind, r.i.SiteId, r.SiteName, r.DeviceKind == DeviceKind.Host ? r.DeviceId : null,
            r.DeviceKind == DeviceKind.Host ? r.DeviceName : null, r.i.CheckId, r.CheckType, r.Port, r.Limit, r.i.Summary,
            r.i.OpenedUtc, r.i.ClosedUtc, r.i.AckBy, r.i.AckUtc)).ToList();
    }

    private static IQueryable<Incident> Overlapping(NmsDbContext db, DateTimeOffset from) =>
        db.Incidents.AsNoTracking().Where(i => i.ClosedUtc == null || i.ClosedUtc > from);
}
