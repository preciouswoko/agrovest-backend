using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace AgroVest.API.Hubs;

/// <summary>
/// Real-time alert hub — Twitter WebSocket pattern
/// Farmers receive instant push notifications for:
/// - Loan status changes
/// - Satellite NDVI alerts
/// - Weather warnings
/// - Order updates
///
/// Connection: ws://api/hubs/alerts?access_token=JWT
/// </summary>
[Authorize]
public class AlertHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var userId = Context.UserIdentifier;
        if (userId != null)
        {
            // Join user-specific group (Twitter: @mention delivery)
            await Groups.AddToGroupAsync(Context.ConnectionId, $"user:{userId}");
        }
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = Context.UserIdentifier;
        if (userId != null)
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"user:{userId}");
        await base.OnDisconnectedAsync(exception);
    }

    public async Task JoinFarmRoom(string farmId)
        => await Groups.AddToGroupAsync(Context.ConnectionId, $"farm:{farmId}");
}

// Helper service to push from background workers
public class AlertNotifier
{
    private readonly IHubContext<AlertHub> _hub;

    public AlertNotifier(IHubContext<AlertHub> hub) => _hub = hub;

    public async Task NotifyUserAsync(string userId, string title, string message, string severity)
    {
        await _hub.Clients.Group($"user:{userId}").SendAsync("NewAlert", new
        {
            title, message, severity, timestamp = DateTime.UtcNow
        });
    }

    public async Task NotifyFarmAsync(string farmId, object data)
        => await _hub.Clients.Group($"farm:{farmId}").SendAsync("FarmUpdate", data);
}
