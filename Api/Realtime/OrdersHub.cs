using Api.Security;
using Domain.Enums;
using Infrastructure.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Api.Realtime;

/// <summary>
/// Real-time channel for staff screens. Each connection joins the group of its role
/// (Admin, Cook, Delivery) so every view only gets what it needs.
/// </summary>
[Authorize(Policy = Policies.Staff)]
public sealed class OrdersHub(SessionConnectionRegistry connections) : Hub
{
    public const string Path = "/hubs/orders";

    public static string RoleGroup(string role) => $"role:{role}";

    /// <summary>All open screens of one user (to sign them out when their access changes).</summary>
    public static string UserGroup(int userId) => $"user:{userId}";

    /// <summary>The open screens of a single sign-in/device.</summary>
    public static string SessionGroup(Guid sessionId) => $"session:{sessionId}";

    public override async Task OnConnectedAsync()
    {
        var roleValue = Context.User?.FindFirst("role")?.Value;
        var hasUser = int.TryParse(Context.User?.FindFirst("sub")?.Value, out var userId);
        var hasSession = Guid.TryParse(Context.User?.FindFirst(SessionClaims.SessionId)?.Value, out var sessionId);

        if (!string.IsNullOrEmpty(roleValue))
            await Groups.AddToGroupAsync(Context.ConnectionId, RoleGroup(roleValue));
        if (hasUser)
            await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId));
        if (hasSession)
            await Groups.AddToGroupAsync(Context.ConnectionId, SessionGroup(sessionId));

        if (hasUser && hasSession && Enum.TryParse<UserRole>(roleValue, out var role))
            connections.Register(Context, userId, sessionId, role);

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Unregister(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }
}
