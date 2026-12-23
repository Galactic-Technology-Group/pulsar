using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Identity.Client;
using Microsoft.Identity.Web;
using Nms.Data.Entities;
using Nms.Shared.Contracts;

namespace Nms.Portal.Services;

/// <summary>
/// Typed client for the management API. Entities are deserialised with cycles ignored. When the API token cannot be
/// acquired silently (portal restarted, consent needed) the challenge is handed to Microsoft.Identity.Web's consent
/// handler, which redirects the browser through Entra and back to the same page.
/// </summary>
public sealed class NmsApiClient(HttpClient http, IServiceProvider services)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        Converters = { new JsonStringEnumConverter() },
    };

    // Dashboard / sites
    public Task<List<SiteSummary>> GetDashboardAsync() => Get<List<SiteSummary>>("api/dashboard/sites");
    public Task<List<StatusTimelineView>> GetSiteTimelinesAsync() => Get<List<StatusTimelineView>>("api/dashboard/timeline");
    public Task<List<StatusTimelineView>> GetDeviceTimelinesAsync(Guid siteId) => Get<List<StatusTimelineView>>($"api/sites/{siteId}/timeline");
    public Task<List<Site>> GetSitesAsync() => Get<List<Site>>("api/sites");
    public Task<Site?> GetSiteAsync(Guid id) => GetOrNull<Site>($"api/sites/{id}");
    public Task<Site> CreateSiteAsync(SiteInput input) => Post<Site>("api/sites", input);
    public Task<Site> UpdateSiteAsync(Guid id, SiteInput input) => Put<Site>($"api/sites/{id}", input);
    public Task DeleteSiteAsync(Guid id) => Delete($"api/sites/{id}");

    // Agents
    public Task<List<Agent>> GetAgentsAsync(Guid siteId) => Get<List<Agent>>($"api/sites/{siteId}/agents");
    public Task<AgentCreated> CreateAgentAsync(Guid siteId, AgentInput input) => Post<AgentCreated>($"api/sites/{siteId}/agents", input);
    public Task<AgentCreated> ReissueTokenAsync(Guid agentId) => Post<AgentCreated>($"api/agents/{agentId}/reissue-token", new { });
    public Task RevokeAgentAsync(Guid agentId) => PostNoContent($"api/agents/{agentId}/revoke");
    public Task DeleteAgentAsync(Guid agentId) => Delete($"api/agents/{agentId}");
    public Task<List<PendingClaimDto>> GetPendingClaimsAsync() => Get<List<PendingClaimDto>>("api/claims");
    public Task<Agent> ApproveClaimAsync(Guid claimId, ClaimApproveInput input) => Post<Agent>($"api/claims/{claimId}/approve", input);
    public Task RejectClaimAsync(Guid claimId) => PostNoContent($"api/claims/{claimId}/reject");
    public Task<Guid> StartDiscoveryAsync(Guid agentId, string cidr, int? vlanId) => Challengeable(async () =>
    {
        var resp = await http.PostAsJsonAsync($"api/agents/{agentId}/discover", new DiscoveryRequest(Guid.Empty, cidr, vlanId), Json);
        await Ensure(resp);
        var body = await resp.Content.ReadFromJsonAsync<JsonElement>(Json);
        return body.GetProperty("requestId").GetGuid();
    });
    public Task<DiscoveryResult?> GetDiscoveryAsync(Guid requestId) => Challengeable(async () =>
    {
        var resp = await http.GetAsync($"api/discoveries/{requestId}");
        if (resp.StatusCode == System.Net.HttpStatusCode.Accepted) return null;
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<DiscoveryResult>(Json);
    });

    // Devices & checks
    public Task<List<Device>> GetDevicesAsync(Guid siteId) => Get<List<Device>>($"api/sites/{siteId}/devices");
    public Task<Device?> GetDeviceAsync(Guid id) => GetOrNull<Device>($"api/devices/{id}");
    public Task<Device> CreateDeviceAsync(Guid siteId, DeviceInput input) => Post<Device>($"api/sites/{siteId}/devices", input);
    public Task<Device> UpdateDeviceAsync(Guid id, DeviceInput input) => Put<Device>($"api/devices/{id}", input);
    public Task DeleteDeviceAsync(Guid id) => Delete($"api/devices/{id}");
    public Task<Check> CreateCheckAsync(Guid deviceId, CheckInput input) => Post<Check>($"api/devices/{deviceId}/checks", input);
    public Task<Check> UpdateCheckAsync(Guid id, CheckInput input) => Put<Check>($"api/checks/{id}", input);
    public Task DeleteCheckAsync(Guid id) => Delete($"api/checks/{id}");
    public Task RunCheckAsync(Guid id) => PostNoContent($"api/checks/{id}/run");
    public Task<List<LatencyPoint>> GetHistoryAsync(Guid checkId, DateTimeOffset from, DateTimeOffset to) =>
        Get<List<LatencyPoint>>($"api/checks/{checkId}/history?from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}");
    public Task<List<CheckResult>> GetRecentResultsAsync(Guid checkId, int limit = 50) => Get<List<CheckResult>>($"api/checks/{checkId}/results?limit={limit}");

    // SNMP
    public Task<List<SnmpCredentialView>> GetSnmpCredentialsAsync(Guid? siteId = null) =>
        Get<List<SnmpCredentialView>>($"api/snmp/credentials{(siteId is null ? "" : $"?siteId={siteId}")}");
    public Task<SnmpCredentialView> CreateSnmpCredentialAsync(SnmpCredentialInput input) => Post<SnmpCredentialView>("api/snmp/credentials", input);
    public Task<SnmpCredentialView> UpdateSnmpCredentialAsync(Guid id, SnmpCredentialInput input) => Put<SnmpCredentialView>($"api/snmp/credentials/{id}", input);
    public Task DeleteSnmpCredentialAsync(Guid id) => Delete($"api/snmp/credentials/{id}");
    public Task<List<MetricThreshold>> GetThresholdsAsync(Guid checkId) => Get<List<MetricThreshold>>($"api/checks/{checkId}/thresholds");
    public Task<MetricThreshold> CreateThresholdAsync(Guid checkId, ThresholdInput input) => Post<MetricThreshold>($"api/checks/{checkId}/thresholds", input);
    public Task<MetricThreshold> UpdateThresholdAsync(Guid id, ThresholdInput input) => Put<MetricThreshold>($"api/thresholds/{id}", input);
    public Task DeleteThresholdAsync(Guid id) => Delete($"api/thresholds/{id}");
    public Task<List<MetricPoint>> GetMetricHistoryAsync(Guid checkId, string metric, string? instance, DateTimeOffset from, DateTimeOffset to) =>
        Get<List<MetricPoint>>($"api/checks/{checkId}/metrics?metric={Uri.EscapeDataString(metric)}{(string.IsNullOrEmpty(instance) ? "" : $"&instance={Uri.EscapeDataString(instance)}")}" +
            $"&from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}");

    // Incidents
    public Task<List<Incident>> GetIncidentsAsync(bool open = true, Guid? siteId = null, int limit = 200) =>
        Get<List<Incident>>($"api/incidents?open={open}&limit={limit}{(siteId is null ? "" : $"&siteId={siteId}")}");
    public Task<List<IncidentView>> GetIncidentDetailsAsync(bool open = true, Guid? siteId = null, int limit = 200) =>
        Get<List<IncidentView>>($"api/incidents/details?open={open}&limit={limit}{(siteId is null ? "" : $"&siteId={siteId}")}");
    public Task<Incident> AckIncidentAsync(Guid id) => Post<Incident>($"api/incidents/{id}/ack", new { });

    // Settings
    public Task<List<NotificationChannel>> GetChannelsAsync() => Get<List<NotificationChannel>>("api/channels");
    public Task<NotificationChannel> CreateChannelAsync(ChannelInput input) => Post<NotificationChannel>("api/channels", input);
    public Task<NotificationChannel> UpdateChannelAsync(Guid id, ChannelInput input) => Put<NotificationChannel>($"api/channels/{id}", input);
    public Task DeleteChannelAsync(Guid id) => Delete($"api/channels/{id}");
    public Task<List<AlertRule>> GetRulesAsync() => Get<List<AlertRule>>("api/rules");
    public Task<AlertRule> CreateRuleAsync(RuleInput input) => Post<AlertRule>("api/rules", input);
    public Task<AlertRule> UpdateRuleAsync(Guid id, RuleInput input) => Put<AlertRule>($"api/rules/{id}", input);
    public Task DeleteRuleAsync(Guid id) => Delete($"api/rules/{id}");
    public Task<List<MaintenanceWindow>> GetMaintenanceAsync() => Get<List<MaintenanceWindow>>("api/maintenance");
    public Task<MaintenanceWindow> CreateMaintenanceAsync(MaintenanceInput input) => Post<MaintenanceWindow>("api/maintenance", input);
    public Task DeleteMaintenanceAsync(Guid id) => Delete($"api/maintenance/{id}");
    public Task<List<AgentRelease>> GetReleasesAsync() => Get<List<AgentRelease>>("api/releases");
    public Task<List<PushDeviceView>> GetPushDevicesAsync() => Get<List<PushDeviceView>>("api/push/devices");
    public Task DeletePushDeviceAsync(Guid id) => Delete($"api/push/devices/{id}");
    public Task<List<AuditEvent>> GetAuditAsync(Guid? siteId = null, int take = 100) =>
        Get<List<AuditEvent>>($"api/audit?take={take}{(siteId is null ? "" : $"&siteId={siteId}")}");
    public Task<AgentRelease> CreateReleaseAsync(ReleaseInput input) => Post<AgentRelease>("api/releases", input);
    public Task<AgentRelease> ImportReleaseAsync(string? tag) => Post<AgentRelease>("api/releases/import", new ReleaseImportRequest(tag));

    // ---- helpers ----
    private Task<T> Get<T>(string url) => Challengeable(async () => (await http.GetFromJsonAsync<T>(url, Json))!);
    private Task<T?> GetOrNull<T>(string url) where T : class => Challengeable(async () =>
    {
        using var resp = await http.GetAsync(url);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return (T?)null;
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<T>(Json);
    });
    private Task<T> Post<T>(string url, object body) => Challengeable(async () =>
    {
        using var resp = await http.PostAsJsonAsync(url, body, Json);
        await Ensure(resp);
        return (await resp.Content.ReadFromJsonAsync<T>(Json))!;
    });
    private Task<T> Put<T>(string url, object body) => Challengeable(async () =>
    {
        using var resp = await http.PutAsJsonAsync(url, body, Json);
        await Ensure(resp);
        return (await resp.Content.ReadFromJsonAsync<T>(Json))!;
    });
    private Task PostNoContent(string url) => Challengeable(async () => { using var resp = await http.PostAsync(url, null); await Ensure(resp); return 0; });
    private Task Delete(string url) => Challengeable(async () => { using var resp = await http.DeleteAsync(url); await Ensure(resp); return 0; });

    /// <summary>Runs an API call; a token-acquisition challenge is routed to the consent handler (a redirect) and rethrown.</summary>
    private async Task<T> Challengeable<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (Exception ex) when (ex is MicrosoftIdentityWebChallengeUserException or MsalUiRequiredException)
        {
            services.GetService<MicrosoftIdentityConsentAndConditionalAccessHandler>()?.HandleException(ex);
            throw;
        }
    }
    private static async Task Ensure(HttpResponseMessage resp)
    {
        if (resp.IsSuccessStatusCode) return;
        throw new ApiException((int)resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }
}

public sealed class ApiException(int status, string body) : Exception(Describe(status, body))
{
    public int Status { get; } = status;

    /// <summary>The API explains a refusal as {"error": "..."}; that sentence is written for people, the JSON around it is not.</summary>
    private static string Describe(int status, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e) && e.GetString() is { Length: > 0 } text) return text;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return $"API returned {status}: {body}";
    }
}
