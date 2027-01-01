using Microsoft.EntityFrameworkCore;
using Nms.Api.Endpoints;
using Nms.Api.Services;
using Nms.Data;
using Nms.Data.Entities;
using Nms.Shared;
using static Nms.Api.Services.StatusTimeline;

namespace Nms.Api.Tests;

public class StatusTimelineTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset From = Now.AddHours(-24);
    private static readonly DateTimeOffset LongAgo = Now.AddDays(-30);

    private static string Text(IEnumerable<Nms.Shared.Contracts.TimelineSpan> spans) =>
        string.Join(" ", spans.Select(s => $"{s.State}:{(s.To - s.From).TotalHours:0.##}"));

    [Fact]
    public void No_incidents_is_up_all_day() => Assert.Equal("Up:24", Text(Build(From, Now, LongAgo, [], SiteRank)));

    [Fact]
    public void Never_monitored_is_no_data() => Assert.Equal("NoData:24", Text(Build(From, Now, null, [], SiteRank)));

    [Fact]
    public void Time_before_monitoring_began_is_no_data() => Assert.Equal("NoData:20 Up:4", Text(Build(From, Now, Now.AddHours(-4), [], SiteRank)));

    [Fact]
    public void Periods_are_clipped_and_an_open_one_runs_to_now()
    {
        Period[] p = [new(From.AddHours(-5), From.AddHours(2), TimelineState.Down), new(Now.AddHours(-1), null, TimelineState.OverLimit)];
        Assert.Equal("Down:2 Up:21 OverLimit:1", Text(Build(From, Now, LongAgo, p, SiteRank)));
    }

    [Fact]
    public void Overlaps_follow_the_rank()
    {
        Period[] p = [new(From.AddHours(1), From.AddHours(5), TimelineState.Down), new(From.AddHours(3), From.AddHours(8), TimelineState.NoData)];
        Assert.Equal("Up:1 Down:4 NoData:3 Up:16", Text(Build(From, Now, LongAgo, p, SiteRank)));
        Assert.Equal("Up:1 Down:2 NoData:5 Up:16", Text(Build(From, Now, LongAgo, p, DeviceRank)));
    }

    [Fact]
    public void Touching_periods_of_the_same_state_merge()
    {
        Period[] p = [new(From, From.AddHours(1), TimelineState.Down), new(From.AddHours(1), From.AddHours(2), TimelineState.Down)];
        Assert.Equal("Down:2 Up:22", Text(Build(From, Now, LongAgo, p, SiteRank)));
    }

    private static async Task<(NmsDbContext Db, Site Site, Device Host, Device Gateway)> SeedAsync()
    {
        var db = new NmsDbContext(new DbContextOptionsBuilder<NmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var site = new Site { Id = Guid.NewGuid(), Name = "Test site", CreatedUtc = LongAgo };
        Device D(DeviceKind kind, string name, CheckType type) => new()
        {
            Id = Guid.NewGuid(), SiteId = site.Id, Name = name, Kind = kind, CreatedUtc = LongAgo,
            Checks = [new Check { Id = Guid.NewGuid(), Type = type, LastResultUtc = Now }],
        };
        var (host, gateway) = (D(DeviceKind.Host, "switch", CheckType.Icmp), D(DeviceKind.Gateway, "Gateway", CheckType.GatewayPing));
        db.AddRange(site, host, gateway);
        await db.SaveChangesAsync();
        return (db, site, host, gateway);
    }

    private static Incident Inc(IncidentKind kind, Guid site, Guid? check, double hoursAgo, double? closedHoursAgo) => new()
    {
        Id = Guid.NewGuid(), Kind = kind, SiteId = site, CheckId = check, OpenedUtc = Now.AddHours(-hoursAgo),
        ClosedUtc = closedHoursAgo is { } c ? Now.AddHours(-c) : null, Summary = kind.ToString(),
    };

    [Fact]
    public async Task An_offline_agent_blinds_devices_but_not_the_gateway()
    {
        var (db, site, host, gateway) = await SeedAsync();
        db.Incidents.Add(Inc(IncidentKind.AgentOffline, site.Id, null, 6, 4));
        db.Incidents.Add(Inc(IncidentKind.CheckDown, site.Id, host.Checks.First().Id, 60, 48));   // before the window
        await db.SaveChangesAsync();
        var t = await StatusEndpoints.DeviceTimelinesAsync(db, site.Id, Now, 24, default);
        Assert.Equal("Up:18 NoData:2 Up:4", Text(t.Single(x => x.Id == host.Id).Spans));
        Assert.Equal("Up:24", Text(t.Single(x => x.Id == gateway.Id).Spans));
        Assert.Equal("Up:18 NoData:2 Up:4", Text((await StatusEndpoints.SiteTimelinesAsync(db, Now, 24, default)).Single().Spans));
    }

    [Fact]
    public async Task Results_that_stopped_arriving_turn_the_strip_to_no_data()
    {
        var (db, site, host, gateway) = await SeedAsync();
        host.Checks.First().LastResultUtc = Now.AddHours(-3);
        await db.SaveChangesAsync();
        var t = await StatusEndpoints.DeviceTimelinesAsync(db, site.Id, Now, 24, default);
        Assert.Equal("Up:21 NoData:3", Text(t.Single(x => x.Id == host.Id).Spans));
        Assert.Equal("Up:24", Text(t.Single(x => x.Id == gateway.Id).Spans));
        Assert.Equal("Up:21 NoData:3", Text((await StatusEndpoints.SiteTimelinesAsync(db, Now, 24, default)).Single().Spans));
    }

    [Fact]
    public async Task Details_name_the_device_and_leave_out_incidents_nothing_can_close()
    {
        var (db, site, host, _) = await SeedAsync();
        db.Incidents.Add(Inc(IncidentKind.CheckDown, site.Id, host.Checks.First().Id, 1, null));
        db.Incidents.Add(Inc(IncidentKind.CheckDown, site.Id, Guid.NewGuid(), 2, null));          // its check was deleted
        await db.SaveChangesAsync();
        var open = Assert.Single(await StatusEndpoints.DetailsAsync(db, true, null, 200, default));
        Assert.Equal(("Test site", "switch", (Guid?)host.Id), (open.SiteName, open.DeviceName, open.DeviceId));
        Assert.Equal(2, (await StatusEndpoints.DetailsAsync(db, false, site.Id, 200, default)).Count);
        Assert.Empty(await StatusEndpoints.DetailsAsync(db, true, Guid.NewGuid(), 200, default));
    }
}
