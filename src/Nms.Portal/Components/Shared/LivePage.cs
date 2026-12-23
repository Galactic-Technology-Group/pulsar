using Microsoft.AspNetCore.Components;
using Nms.Portal.Services;

namespace Nms.Portal.Components.Shared;

/// <summary>
/// Base for pages that stay current: reloads on hub events, and on a slow timer for ages, countdowns and missed events.
/// Reloads only replace data, so the operator's selection, filter and half-typed forms survive them.
/// </summary>
public abstract class LivePage : ComponentBase, IDisposable
{
    [Inject] protected NmsApiClient Api { get; set; } = null!;
    [Inject] protected LiveUpdates Live { get; set; } = null!;
    [Inject] private ILoggerFactory Logs { get; set; } = null!;

    private Timer? _timer;
    private bool _loading, _again, _disposed;

    /// <summary>Set while reloads fail: the time of the data on screen. Null when it is current.</summary>
    protected DateTimeOffset? StaleSince { get; private set; }
    private DateTimeOffset _loadedAt;

    protected abstract Task LoadAsync();

    protected override async Task OnInitializedAsync()
    {
        await LoadAsync();                       // a failure here reaches the error page (or the sign-in redirect)
        _loadedAt = DateTimeOffset.UtcNow;
        if (_disposed) return;
        Live.Changed += OnChanged;
        _timer = new Timer(_ => _ = OnChanged(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        await Live.EnsureConnectedAsync();
    }

    private async Task OnChanged()
    {
        try { await InvokeAsync(ReloadAsync); }
        catch (ObjectDisposedException) { }      // the circuit went away
    }

    /// <summary>One reload at a time; events that arrive meanwhile cause exactly one more.</summary>
    protected async Task ReloadAsync()
    {
        if (_loading) { _again = true; return; }
        _loading = true;
        try
        {
            do
            {
                _again = false;
                try { await LoadAsync(); _loadedAt = DateTimeOffset.UtcNow; StaleSince = null; }
                catch (Exception ex)
                {
                    StaleSince = _loadedAt;
                    Logs.CreateLogger(GetType()).LogWarning(ex, "Page refresh failed");
                }
            } while (_again && !_disposed);
        }
        finally { _loading = false; }
        if (!_disposed) StateHasChanged();
    }

    public virtual void Dispose()
    {
        _disposed = true;
        Live.Changed -= OnChanged;
        _timer?.Dispose();
        GC.SuppressFinalize(this);
    }
}
