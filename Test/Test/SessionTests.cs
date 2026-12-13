using Application.Abstractions;
using Application.DTOs.Orders;
using Application.DTOs.Store;
using Application.Features.Auth;
using Application.Features.Users;
using Domain.Entities;
using Domain.Enums;

namespace Test;

public class SessionTests
{
    private static User Cook() => User.CreateStaff("Cocina", "cocina", null, null, "hash", UserRole.Cook);

    [Fact]
    public void Password_change_can_keep_the_current_session()
    {
        var user = Cook();
        var before = user.SecurityStamp;

        user.ChangePassword("new-hash", rotateStamp: false);

        Assert.Equal(before, user.SecurityStamp);
    }

    [Fact]
    public async Task Logout_revokes_only_the_requested_session()
    {
        var store = new FakeSessionStore();
        var events = new FakeOrderEvents();
        var connections = new FakeConnections();
        var session = Guid.NewGuid();

        await new LogoutHandler(store, events, connections).Handle(new LogoutCommand(7, session), default);

        Assert.Equal((7, session), Assert.Single(store.Revoked));
        Assert.Equal(session, Assert.Single(events.RevokedSessions));
        Assert.Equal((7, session), Assert.Single(connections.AbortedSessions));
        Assert.Null(store.RevokedAll);
    }

    [Fact]
    public async Task Changing_own_password_revokes_the_other_sessions_only()
    {
        var user = Cook();
        var current = Guid.NewGuid();
        var other = Guid.NewGuid();
        var store = new FakeSessionStore { OthersToRevoke = [other] };
        var events = new FakeOrderEvents();
        var connections = new FakeConnections();
        var sessions = new UserSessions(store, events, connections);

        await sessions.RevokeOtherSessionsAsync(user.Id, current, default);

        Assert.Equal((user.Id, current), store.RevokeOthersArgs);
        Assert.Equal(other, Assert.Single(events.RevokedSessions));
        Assert.Equal((user.Id, other), Assert.Single(connections.AbortedSessions));
        Assert.Null(events.RevokedUsers);
    }

    [Fact]
    public async Task Stamp_rotation_revokes_every_session()
    {
        var user = Cook();
        var before = user.SecurityStamp;
        user.ChangePassword("new-hash");
        var store = new FakeSessionStore();
        var events = new FakeOrderEvents();
        var connections = new FakeConnections();
        var sessions = new UserSessions(store, events, connections);

        await sessions.RevokeIfChangedAsync(user, before, default);

        Assert.Equal(user.Id, store.RevokedAll);
        Assert.Equal(user.Id, events.RevokedUsers);
        Assert.Equal(user.Id, Assert.Single(connections.AbortedUsers));
    }

    [Fact]
    public async Task Same_stamp_does_not_touch_any_session()
    {
        var user = Cook();
        var store = new FakeSessionStore();
        var events = new FakeOrderEvents();
        var connections = new FakeConnections();
        var sessions = new UserSessions(store, events, connections);

        await sessions.RevokeIfChangedAsync(user, user.SecurityStamp, default);

        Assert.Null(store.RevokedAll);
        Assert.Null(events.RevokedUsers);
        Assert.Empty(connections.AbortedUsers);
    }

    private sealed class FakeSessionStore : IUserSessionStore
    {
        public List<Guid> OthersToRevoke { get; init; } = [];
        public List<(int UserId, Guid SessionId)> Revoked { get; } = [];
        public (int UserId, Guid KeepSessionId)? RevokeOthersArgs { get; private set; }
        public int? RevokedAll { get; private set; }
        public IReadOnlyCollection<UserRole>? RevokedRoles { get; private set; }

        public Task StartAsync(Guid sessionId, int userId, UserRole role, string? device, string? ip, DateTime expiresAt, CancellationToken ct) =>
            Task.CompletedTask;

        public ValueTask<bool> IsActiveAsync(int userId, Guid sessionId, CancellationToken ct) =>
            ValueTask.FromResult(true);

        public Task RevokeAsync(int userId, Guid sessionId, CancellationToken ct)
        {
            Revoked.Add((userId, sessionId));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Guid>> RevokeOthersAsync(int userId, Guid keepSessionId, CancellationToken ct)
        {
            RevokeOthersArgs = (userId, keepSessionId);
            return Task.FromResult<IReadOnlyList<Guid>>(OthersToRevoke);
        }

        public Task RevokeAllAsync(int userId, CancellationToken ct)
        {
            RevokedAll = userId;
            return Task.CompletedTask;
        }

        public Task RevokeRolesAsync(IReadOnlyCollection<UserRole> roles, CancellationToken ct)
        {
            RevokedRoles = roles;
            return Task.CompletedTask;
        }

        public Task<int> PurgeAsync(DateTime cutoff, CancellationToken ct) => Task.FromResult(0);
    }

    private sealed class FakeConnections : ISessionConnectionRegistry
    {
        public List<(int UserId, Guid SessionId)> AbortedSessions { get; } = [];
        public List<int> AbortedUsers { get; } = [];
        public IReadOnlyCollection<UserRole>? AbortedRoles { get; private set; }

        public void AbortSession(int userId, Guid sessionId) => AbortedSessions.Add((userId, sessionId));

        public void AbortUser(int userId) => AbortedUsers.Add(userId);

        public void AbortRoles(IReadOnlyCollection<UserRole> roles) => AbortedRoles = roles;
    }

    private sealed class FakeOrderEvents : IOrderEvents
    {
        public int? RevokedUsers { get; private set; }
        public List<Guid> RevokedSessions { get; } = [];

        public Task OrderCreatedAsync(OrderResponse order, CancellationToken ct) => Task.CompletedTask;
        public Task PaymentSubmittedAsync(OrderResponse order, CancellationToken ct) => Task.CompletedTask;
        public Task OrderConfirmedAsync(OrderResponse order, CancellationToken ct) => Task.CompletedTask;
        public Task OrderUpdatedAsync(OrderResponse order, CancellationToken ct) => Task.CompletedTask;
        public Task OrderDelayedAsync(OrderResponse order, int minutesWaiting, CancellationToken ct) => Task.CompletedTask;
        public Task OrderEscalatedAsync(OrderResponse order, int minutesWaiting, CancellationToken ct) => Task.CompletedTask;
        public Task StoreStatusChangedAsync(StoreStatusResponse status, CancellationToken ct) => Task.CompletedTask;
        public Task StaffSessionsRevokedAsync(CancellationToken ct) => Task.CompletedTask;

        public Task UserSessionRevokedAsync(int userId, CancellationToken ct)
        {
            RevokedUsers = userId;
            return Task.CompletedTask;
        }

        public Task SessionRevokedAsync(Guid sessionId, CancellationToken ct)
        {
            RevokedSessions.Add(sessionId);
            return Task.CompletedTask;
        }
    }
}
