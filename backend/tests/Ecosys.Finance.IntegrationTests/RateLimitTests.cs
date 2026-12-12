using System.Net;

namespace Ecosys.Finance.IntegrationTests;

public sealed class RateLimitTests : IAsyncLifetime
{
    private readonly FinanceApiFactory factory = new();

    public Task InitializeAsync()
    {
        factory.Settings["RateLimiting:Enabled"] = "true";
        factory.Settings["RateLimiting:PerUserPerMinute"] = "5";
        factory.Settings["RateLimiting:PerTenantPerMinute"] = "8";
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await factory.DisposeAsync();

    [Fact]
    public async Task Each_user_and_each_tenant_has_a_budget_and_refusals_say_when_to_retry()
    {
        var tenant = Guid.NewGuid();
        var alice = factory.ClientFor(tenant, "alice@example.test");
        var bob = factory.ClientFor(tenant, "bob@example.test");

        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync("/api/v1/companies")).StatusCode);
        using var refused = await alice.GetAsync("/api/v1/companies");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.True(refused.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.Contains("rate_limited", await refused.Content.ReadAsStringAsync());

        // Bob has his own budget, but the tenant's (8) runs out after three more requests.
        for (var i = 0; i < 2; i++) Assert.Equal(HttpStatusCode.OK, (await bob.GetAsync("/api/v1/companies")).StatusCode);
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++) statuses.Add((await bob.GetAsync("/api/v1/companies")).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);

        // Another tenant is unaffected.
        var other = factory.ClientFor(Guid.NewGuid(), "carol@example.test");
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/v1/companies")).StatusCode);
    }
}
