using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Identity.Web;
using Nms.Shared;
using Nms.Shared.Hubs;

namespace Nms.Portal.Services;

/// <summary>Per-circuit SignalR connection to the API's portal hub. Pages subscribe to <see cref="Changed"/> and re-query.</summary>
public sealed class LiveUpdates(IConfiguration config, IServiceProvider services, ILogger<LiveUpdates> log) : IAsyncDisposable
{
    private HubConnection? _hub;
    private Task? _starting;
    public event Func<Task>? Changed;

    /// <summary>The menu and the page both call this while a circuit starts; they share one connection attempt.</summary>
    public Task EnsureConnectedAsync() => _starting ??= ConnectAsync();

    private async Task ConnectAsync()
    {
        var url = (config["Api:BaseUrl"] ?? "").TrimEnd('/') + HubRoutes.Portal;
        _hub = new HubConnectionBuilder()
            .WithUrl(url, o =>
            {
                if (config["Auth:Mode"] != "Development" && config["Api:Scope"] is { Length: > 0 } scope)
                    o.AccessTokenProvider = async () => await services.GetRequiredService<ITokenAcquisition>().GetAccessTokenForUserAsync([scope]);
            })
            .WithAutomaticReconnect()
            .AddJsonProtocol(o => o.PayloadSerializerOptions = NmsJson.Options)
            .Build();
        _hub.On<Guid, Guid, Guid, CheckState, DateTimeOffset>(nameof(IPortalClient.CheckStateChanged), (_, _, _, _, _) => Raise());
        _hub.On<Guid, Guid, AgentStatus, DateTimeOffset>(nameof(IPortalClient.AgentStatusChanged), (_, _, _, _) => Raise());
        _hub.On<Guid, Guid, bool>(nameof(IPortalClient.IncidentChanged), (_, _, _) => Raise());
        _hub.On(nameof(IPortalClient.PendingClaimsChanged), () => Raise());
        // Groups belong to a connection, so a reconnected hub has none; whatever changed meanwhile was missed too.
        _hub.Reconnected += async _ => { await _hub.SendAsync("SubscribeAll"); await Raise(); };
        try { await _hub.StartAsync(); await _hub.SendAsync("SubscribeAll"); }
        catch (Exception ex) { log.LogWarning(ex, "Live updates unavailable; pages refresh on their timer"); }
    }

    private Task Raise() => Changed is { } c ? Task.WhenAll(c.GetInvocationList().Cast<Func<Task>>().Select(f => f())) : Task.CompletedTask;

    public async ValueTask DisposeAsync() { if (_hub is not null) await _hub.DisposeAsync(); }
}
