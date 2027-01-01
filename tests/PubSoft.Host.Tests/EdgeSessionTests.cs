using Microsoft.Extensions.DependencyInjection;
using PubSoft.Edge;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class EdgeSessionTests
{
    [Fact]
    public async Task Create_And_Validate_Should_RoundTrip()
    {
        var manager = new EdgeSessionManager(new InMemoryEdgeSessionStore(), TimeSpan.FromHours(1));
        var key = await manager.CreateAsync("client1", "app1", "jwt-token", userId: "u1", memberId: "m1", roles: ["admin"], ct: TestContext.Current.CancellationToken);
        var session = await manager.ValidateAsync(key, ct: TestContext.Current.CancellationToken);

        Assert.NotNull(session);
        Assert.Equal("jwt-token", session!.Token);
        Assert.Equal("u1", session.UserId);
        Assert.Equal("m1", session.MemberId);
        Assert.Equal("client1", session.ClientId);
        Assert.Equal("app1", session.AppId);
        Assert.Contains("admin", session.Roles);
    }

    [Fact]
    public void SessionKey_Format_Should_Be_Client_App_Guid()
    {
        var key = EdgeSessionManager.GenerateSessionKey("myclient", "myapp");
        var parts = key.Split(':');
        Assert.Equal(3, parts.Length);
        Assert.Equal("myclient", parts[0]);
        Assert.Equal("myapp", parts[1]);
        Assert.Equal(32, parts[2].Length);
    }

    [Fact]
    public async Task Validate_With_Unknown_Key_Should_Return_Null()
    {
        var manager = new EdgeSessionManager(new InMemoryEdgeSessionStore());
        Assert.Null(await manager.ValidateAsync("nonexistent:key:xyz", ct: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Revoke_Should_Invalidate_Session()
    {
        var manager = new EdgeSessionManager(new InMemoryEdgeSessionStore());
        var key = await manager.CreateAsync("c", "a", "t", ct: TestContext.Current.CancellationToken);
        await manager.RevokeAsync(key, TestContext.Current.CancellationToken);
        Assert.Null(await manager.ValidateAsync(key, ct: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Expired_Session_Should_Return_Null()
    {
        var manager = new EdgeSessionManager(new InMemoryEdgeSessionStore(), TimeSpan.FromMilliseconds(-1));
        var key = await manager.CreateAsync("c", "a", "t", ct: TestContext.Current.CancellationToken);
        Assert.Null(await manager.ValidateAsync(key, ct: TestContext.Current.CancellationToken));
    }


    [Fact]
    public async Task Remove_Concurrent_With_Renew_Should_Not_Resurrect_Session()
    {
        for (var iteration = 0; iteration < 300; iteration++)
        {
            using var store = new InMemoryEdgeSessionStore();
            var manager = new EdgeSessionManager(store, TimeSpan.FromHours(1));
            var key = await manager.CreateAsync("c", "a", "t", ct: TestContext.Current.CancellationToken);
            using var start = new ManualResetEventSlim(false);
            var renew = Task.Run(async () =>
            {
                start.Wait(TestContext.Current.CancellationToken);
                await store.RenewAsync(key, TimeSpan.FromHours(1), TestContext.Current.CancellationToken);
            }, TestContext.Current.CancellationToken);
            var remove = Task.Run(async () =>
            {
                start.Wait(TestContext.Current.CancellationToken);
                await store.RemoveAsync(key, TestContext.Current.CancellationToken);
            }, TestContext.Current.CancellationToken);
            start.Set();
            await Task.WhenAll(renew, remove);

            Assert.Null(await store.GetAsync(key, TestContext.Current.CancellationToken));
        }
    }


    [Fact]
    public async Task Store_And_Manager_Should_Use_Injected_Clock()
    {
        var time = new PubSoft.Testing.TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var store = new InMemoryEdgeSessionStore(time);
        var manager = new EdgeSessionManager(store, time, TimeSpan.FromMinutes(1));
        var key = await manager.CreateAsync("c", "a", "t", ct: TestContext.Current.CancellationToken);

        Assert.NotNull(await manager.ValidateAsync(key, ct: TestContext.Current.CancellationToken));
        time.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(await manager.ValidateAsync(key, autoRenew: false, ct: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Validate_Should_AutoRenew_By_Default()
    {
        var store = new InMemoryEdgeSessionStore();
        var manager = new EdgeSessionManager(store, TimeSpan.FromHours(1));
        var key = await manager.CreateAsync("c", "a", "t", expiry: TimeSpan.FromMinutes(10), ct: TestContext.Current.CancellationToken);
        var before = (await store.GetAsync(key, TestContext.Current.CancellationToken))!.ExpiresAt;
        await manager.ValidateAsync(key, ct: TestContext.Current.CancellationToken);
        var after = (await store.GetAsync(key, TestContext.Current.CancellationToken))!.ExpiresAt;
        Assert.True(after > before);
    }

    [Fact]
    public async Task Validate_WithSlidingRenewalDisabled_Should_Keep_Fixed_Window()
    {
        var store = new InMemoryEdgeSessionStore();
        var manager = new EdgeSessionManager(store, TimeSpan.FromHours(1)) { SlidingRenewalEnabled = false };
        var key = await manager.CreateAsync("c", "a", "t", expiry: TimeSpan.FromMinutes(10), ct: TestContext.Current.CancellationToken);
        var before = (await store.GetAsync(key, TestContext.Current.CancellationToken))!.ExpiresAt;

        Assert.NotNull(await manager.ValidateAsync(key, ct: TestContext.Current.CancellationToken));

        var after = (await store.GetAsync(key, TestContext.Current.CancellationToken))!.ExpiresAt;
        Assert.Equal(before, after);
    }

    [Fact]
    public void SessionRegistration_Can_Disable_Sliding_Renewal()
    {
        using var provider = new ServiceCollection()
            .AddEdgeInMemoryFixedWindowSession(TimeSpan.FromHours(2))
            .BuildServiceProvider();

        Assert.False(provider.GetRequiredService<EdgeSessionManager>().SlidingRenewalEnabled);
    }

    [Fact]
    public void FixedWindowSessionRegistration_RejectsNonPositiveWindows_AndSlidingRemainsDefault()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddEdgeInMemoryFixedWindowSession(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddEdgeFixedWindowSession<InMemoryEdgeSessionStore>(TimeSpan.FromSeconds(-1)));

        using var provider = new ServiceCollection()
            .AddEdgeInMemorySession(TimeSpan.FromHours(2))
            .BuildServiceProvider();
        Assert.True(provider.GetRequiredService<EdgeSessionManager>().SlidingRenewalEnabled);
    }
}
