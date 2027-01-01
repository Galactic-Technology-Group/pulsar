using Nms.Data.Entities;
using Nms.Portal.Services;
using Nms.Shared;
using Nms.Shared.Contracts;

namespace Nms.Portal.Tests;

public class StatusModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);

    private static SiteSummary Site(int up = 5, int down = 0, int degraded = 0, int online = 1, int agents = 1, int devices = 5, CheckState? gateway = CheckState.Up) =>
        new(Guid.NewGuid(), "Test site", devices, up, down, degraded, 0, online, agents, 0, gateway);
    private static Device Device(params CheckState[] states) => new()
    {
        Id = Guid.NewGuid(), Name = "switch", Checks = states.Select(s => new Check { Id = Guid.NewGuid(), Type = CheckType.Icmp, State = s, LastLatencyMs = 4, LastResultUtc = Now, StateChangedUtc = Now.AddMinutes(-17) }).ToList(),
    };
    private static IncidentView Limit(Guid device) => new(Guid.NewGuid(), IncidentKind.Threshold, Guid.NewGuid(), "Test site", device, "ups", null, CheckType.Snmp, null, "On battery", "", Now.AddMinutes(-125), null, null, null);

    [Fact]
    public void A_site_reports_its_worst_cause_first()
    {
        Assert.Equal(new Status(TimelineState.Down, "Gateway unreachable"), StatusModel.OfSite(Site(gateway: CheckState.Down, online: 0), []));
        Assert.Equal(new Status(TimelineState.NoData, "Agent offline"), StatusModel.OfSite(Site(online: 0, down: 2), []));
        Assert.Equal(new Status(TimelineState.Down, "2 checks down"), StatusModel.OfSite(Site(down: 2), [Limit(Guid.NewGuid())]));
        Assert.Equal(new Status(TimelineState.OverLimit, "1 reading over limit"), StatusModel.OfSite(Site(), [Limit(Guid.NewGuid())]));
        Assert.Equal(new Status(TimelineState.Up, "Up"), StatusModel.OfSite(Site(), []));
    }

    [Fact]
    public void A_site_being_set_up_is_not_a_problem()
    {
        Assert.False(StatusModel.OfSite(Site(agents: 0, online: 0, up: 0, devices: 0, gateway: CheckState.Unknown), []).IsProblem);
        Assert.False(StatusModel.OfSite(Site(up: 0, devices: 0), []).IsProblem);
        Assert.True(StatusModel.OfSite(Site(online: 0), []).IsProblem);
    }

    [Fact]
    public void A_device_behind_an_offline_agent_never_shows_its_last_state_as_current()
    {
        var d = Device(CheckState.Up);
        var status = StatusModel.OfDevice(d, agentsOnline: false, [], Now);
        Assert.Equal(TimelineState.NoData, status.State);
        Assert.Equal("–", StatusModel.Reading(d, status));
        Assert.Equal("4 ms", StatusModel.Reading(d, StatusModel.OfDevice(d, true, [], Now)));
    }

    [Fact]
    public void Results_that_stopped_arriving_are_not_shown_as_current()
    {
        foreach (var last in new[] { CheckState.Up, CheckState.Down })
        {
            var d = Device(last);
            d.Checks.First().LastResultUtc = Now.AddDays(-19);
            var status = StatusModel.OfDevice(d, true, [], Now);
            Assert.Equal(new Status(TimelineState.NoData, "No recent results"), status);
            Assert.True(status.IsProblem);
            Assert.Equal("–", StatusModel.Reading(d, status));
        }
        Assert.Equal("No recent results", StatusModel.OfSite(Site(up: 0) with { Unknown = 5, Stale = 5 }, []).Text);
        Assert.Equal("No recent results from 2 checks", StatusModel.OfSite(Site(up: 3) with { Unknown = 2, Stale = 2 }, []).Text);
        Assert.Equal("1 check down", StatusModel.OfSite(Site(down: 1) with { Unknown = 2, Stale = 2 }, []).Text);
    }

    [Fact]
    public void The_headline_says_how_long()
    {
        var down = Device(CheckState.Down);
        Assert.Equal("Down for 17 min", StatusModel.Headline(down, StatusModel.OfDevice(down, true, [], Now), [], Now));
        var ups = Device(CheckState.Up);
        IncidentView[] open = [Limit(ups.Id)];
        Assert.Equal("On battery for 2 h 5 min", StatusModel.Headline(ups, StatusModel.OfDevice(ups, true, open, Now), open, Now));
    }

    [Fact]
    public void Disabled_checks_do_not_count()
    {
        var d = Device(CheckState.Down);
        d.Checks.First().Enabled = false;
        Assert.Equal("Not checked", StatusModel.OfDevice(d, true, [], Now).Text);
    }

    [Fact]
    public void A_strip_is_described_in_words()
    {
        TimelineSpan[] spans = [new(Now.AddHours(-24), Now.AddHours(-2), TimelineState.Up), new(Now.AddHours(-2), Now.AddMinutes(-100), TimelineState.Down), new(Now.AddMinutes(-100), Now, TimelineState.NoData)];
        Assert.Equal("Last 24 hours: down 20 min, no data 1 h 40 min", StatusModel.Describe(spans));
        Assert.Equal("Up for the last 24 hours", StatusModel.Describe([new(Now.AddHours(-24), Now, TimelineState.Up)]));
    }

    [Fact]
    public void An_api_refusal_shows_its_sentence_not_its_json()
    {
        Assert.Equal("Name is required", new ApiException(400, """{"error":"Name is required"}""").Message);
        Assert.Contains("500", new ApiException(500, "boom").Message);
    }
}
