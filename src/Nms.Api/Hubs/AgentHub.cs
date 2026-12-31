using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Nms.Api.Auth;
using Nms.Api.Services;
using Nms.Data;
using Nms.Data.Entities;
using Nms.Shared;
using Nms.Shared.Contracts;
using Nms.Shared.Hubs;

namespace Nms.Api.Hubs;

[Authorize(Policy = AgentAuth.Policy)]
public sealed class AgentHub(NmsDbContext db, AgentRegistry registry, AgentConfigBuilder configBuilder, IHubContext<PortalHub, IPortalClient> portal, DiscoveryStore discoveries, ILogger<AgentHub> log)
    : Hub<IAgentClient>, IAgentHubServer
{
    public override async Task OnConnectedAsync()
    {
        var agentId = Context.User!.AgentId();
        registry.Add(agentId, Context.ConnectionId);
        await Groups.AddToGroupAsync(Context.ConnectionId, AgentRegistry.Group(agentId));

        var agent = await db.Agents.FirstAsync(a => a.Id == agentId);
        var was = agent.Status;
        agent.Status = AgentStatus.Online;
        agent.LastSeenUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        if (was != AgentStatus.Online)
            await portal.Clients.Groups(PortalHub.SiteGroup(agent.SiteId), PortalHub.AllGroup).AgentStatusChanged(agent.SiteId, agentId, AgentStatus.Online, agent.LastSeenUtc.Value);
        log.LogInformation("Agent {AgentId} connected", agentId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var agentId = Context.User!.AgentId();
        registry.Remove(agentId, Context.ConnectionId);
        // Status flips to Offline by the worker's heartbeat watchdog, not here: a reconnect to another
        // API replica must not race a disconnect from this one.
        log.LogInformation("Agent {AgentId} disconnected ({Reason})", agentId, exception?.Message ?? "closed");
        await base.OnDisconnectedAsync(exception);
    }

    public async Task Heartbeat(HeartbeatDto hb)
    {
        var agentId = Context.User!.AgentId();
        var agent = await db.Agents.Include(a => a.Interfaces).FirstAsync(a => a.Id == agentId);
        agent.LastSeenUtc = DateTimeOffset.UtcNow;
        var versionChanged = agent.Version != hb.AgentVersion;
        agent.Version = hb.AgentVersion;
        if (agent.Status != AgentStatus.Online)
        {
            agent.Status = AgentStatus.Online;
            await portal.Clients.Groups(PortalHub.SiteGroup(agent.SiteId), PortalHub.AllGroup).AgentStatusChanged(agent.SiteId, agentId, AgentStatus.Online, agent.LastSeenUtc.Value);
        }
        UpsertInterfaces(db, agent, hb.Interfaces);
        ApplyRollback(agent, hb.LastRollback, log);
        await db.SaveChangesAsync();

        // The config an agent fetched on connect was built from the version it reported last time. After a
        // self-update the first heartbeat carries the new version, so rebuild now: that is how an agent that just
        // became 0.2.0 receives the Internet-line check without waiting for the next site change.
        if (versionChanged)
            await Clients.Caller.ConfigUpdated(await configBuilder.BuildAsync(agentId, Context.ConnectionAborted));

        // Agents that were offline when a release was published catch up here; the agent backs off on its own
        // if the download or hash check fails, so repeating this every heartbeat is safe.
        var current = await db.AgentReleases.AsNoTracking().FirstOrDefaultAsync(r => r.IsCurrent);
        if (ReleasePublisher.PendingUpdate(current, hb.AgentVersion) is { } update)
            await Clients.Caller.UpdateAvailable(update);
    }

    /// <summary>Records a rollback the agent reports (logged once per rollback) and clears it once the agent stops reporting it.</summary>
    internal static void ApplyRollback(Agent agent, UpdateRollbackDto? rb, ILogger log)
    {
        if (rb is null)
        {
            agent.RollbackFromVersion = null; agent.RollbackReason = null; agent.RollbackUtc = null;
            return;
        }
        var at = ResultTime.Stored(rb.AtUtc);
        if (agent.RollbackUtc == at && agent.RollbackFromVersion == rb.FailedVersion) return;
        agent.RollbackFromVersion = rb.FailedVersion; agent.RollbackReason = rb.Reason; agent.RollbackUtc = at;
        log.LogWarning("Agent {Agent} ({Name}) rolled back from {Failed} to {Restored}: {Reason}", agent.Id, agent.Name, rb.FailedVersion, rb.RestoredVersion, rb.Reason);
    }

    public Task DiscoveryCompleted(DiscoveryResult result)
    {
        discoveries.Complete(result);
        return Task.CompletedTask;
    }

    public Task<AgentConfigDto> GetConfig() => configBuilder.BuildAsync(Context.User!.AgentId(), Context.ConnectionAborted);

    /// <summary>
    /// New interfaces are added through the context, not the navigation collection: with a pre-set Guid key,
    /// DetectChanges would track them as Modified and the UPDATE would hit zero rows (DbUpdateConcurrencyException).
    /// </summary>
    /// <summary>Makes the stored interfaces match the report: one row per address, since an interface can have several.</summary>
    internal static void UpsertInterfaces(NmsDbContext db, Agent agent, IReadOnlyList<InterfaceInfo> reported)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var i in reported)
        {
            var existing = agent.Interfaces.FirstOrDefault(x => x.Name == i.Name && x.Address == i.Address);
            if (existing is null)
                db.AgentInterfaces.Add(new AgentInterface { Id = Guid.NewGuid(), AgentId = agent.Id, Name = i.Name, VlanId = i.VlanId, Address = i.Address, PrefixLength = i.PrefixLength, LastReportedUtc = now });
            else { existing.VlanId = i.VlanId; existing.PrefixLength = i.PrefixLength; existing.LastReportedUtc = now; }
        }
        if (reported.Count == 0) return;    // nothing up at this moment; keep what is known
        var gone = agent.Interfaces.Where(x => !reported.Any(i => i.Name == x.Name && i.Address == x.Address)).ToList();
        db.AgentInterfaces.RemoveRange(gone);
    }
}
