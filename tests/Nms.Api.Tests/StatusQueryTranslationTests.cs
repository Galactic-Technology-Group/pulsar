using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Nms.Api.Endpoints;
using Nms.Data;

namespace Nms.Api.Tests;

/// <summary>The in-memory provider runs any LINQ; PostgreSQL does not. Runs the status queries through Npgsql's translator with the database stubbed out.</summary>
public class StatusQueryTranslationTests
{
    private sealed class NoConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection c, ConnectionEventData e, InterceptionResult r, CancellationToken ct = default) => new(InterceptionResult.Suppress());
        public override ValueTask<InterceptionResult> ConnectionClosingAsync(DbConnection c, ConnectionEventData e, InterceptionResult r) => new(InterceptionResult.Suppress());
    }

    private sealed class EmptyResults(List<string> sql) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default)
        {
            sql.Add(c.CommandText);
            return new(InterceptionResult<DbDataReader>.SuppressWithResult(new DataTable().CreateDataReader()));
        }
    }

    [Fact]
    public async Task Status_queries_translate_to_PostgreSQL()
    {
        var sql = new List<string>();
        await using var db = new NmsDbContext(new DbContextOptionsBuilder<NmsDbContext>().UseNpgsql("Host=unused")
            .AddInterceptors(new NoConnection(), new EmptyResults(sql)).Options);
        await StatusEndpoints.SiteTimelinesAsync(db, DateTimeOffset.UtcNow, 24, default);
        await StatusEndpoints.DeviceTimelinesAsync(db, Guid.NewGuid(), DateTimeOffset.UtcNow, 24, default);
        await StatusEndpoints.DetailsAsync(db, true, null, 200, default);
        await StatusEndpoints.DetailsAsync(db, false, Guid.NewGuid(), 200, default);
        Assert.Equal(7, sql.Count);
        Assert.Contains("LEFT JOIN", sql[^1]);
    }
}
