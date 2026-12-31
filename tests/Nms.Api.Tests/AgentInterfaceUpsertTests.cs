using Microsoft.EntityFrameworkCore;
using Nms.Api.Hubs;
using Nms.Data;
using Nms.Data.Entities;
using Nms.Shared.Contracts;

namespace Nms.Api.Tests;

public class AgentInterfaceUpsertTests
{
    private static NmsDbContext Db(string name) => new(new DbContextOptionsBuilder<NmsDbContext>().UseInMemoryDatabase(name).Options);

    [Fact]
    public async Task New_interfaces_are_inserted_and_existing_ones_updated()
    {
        var dbName = Guid.NewGuid().ToString();
        var site = new Site { Id = Guid.NewGuid(), Name = "HQ" };
        var agent = new Agent { Id = Guid.NewGuid(), SiteId = site.Id, Name = "a1" };
        await using (var seed = Db(dbName)) { seed.AddRange(site, agent); await seed.SaveChangesAsync(); }

        await using var db = Db(dbName);
        var tracked = await db.Agents.Include(a => a.Interfaces).SingleAsync(a => a.Id == agent.Id);
        AgentHub.UpsertInterfaces(db, tracked, [new InterfaceInfo("eth0", null, "10.0.0.5", 24)]);
        Assert.All(db.ChangeTracker.Entries<AgentInterface>(), e => Assert.Equal(EntityState.Added, e.State));
        await db.SaveChangesAsync();   // would throw DbUpdateConcurrencyException if tracked as Modified

        AgentHub.UpsertInterfaces(db, tracked, [new InterfaceInfo("eth0", 10, "10.0.0.5", 24), new InterfaceInfo("eth0.20", 20, "10.20.0.5", 24)]);
        await db.SaveChangesAsync();

        var all = await db.AgentInterfaces.Where(i => i.AgentId == agent.Id).OrderBy(i => i.Name).ToListAsync();
        Assert.Equal(["eth0", "eth0.20"], all.Select(i => i.Name));
        Assert.Equal(10, all[0].VlanId);
    }

    [Fact]
    public async Task An_interface_can_have_two_addresses_and_change_one()
    {
        await using var db = Db(Guid.NewGuid().ToString());
        var site = new Site { Id = Guid.NewGuid(), Name = "HQ" };
        var agent = new Agent { Id = Guid.NewGuid(), SiteId = site.Id, Name = "a1" };
        db.AddRange(site, agent);
        await db.SaveChangesAsync();
        async Task<List<string>> Report(params string[] addresses)
        {
            AgentHub.UpsertInterfaces(db, agent, addresses.Select(a => new InterfaceInfo("eth0", null, a, 24)).ToList());
            await db.SaveChangesAsync();
            return await db.AgentInterfaces.Select(i => i.Address).OrderBy(a => a).ToListAsync();
        }

        Assert.Equal(["10.0.0.5", "10.0.0.6"], await Report("10.0.0.5", "10.0.0.6"));
        Assert.Equal(["10.0.0.5", "10.0.0.9"], await Report("10.0.0.5", "10.0.0.9"));
        Assert.Equal(["10.0.0.5", "10.0.0.9"], await Report());

        // The in-memory database ignores unique indexes, so check the one that rejected every heartbeat.
        var unique = db.Model.FindEntityType(typeof(AgentInterface))!.GetIndexes().Single(i => i.IsUnique);
        Assert.Equal(["AgentId", "Name", "Address"], unique.Properties.Select(p => p.Name));
    }
}
