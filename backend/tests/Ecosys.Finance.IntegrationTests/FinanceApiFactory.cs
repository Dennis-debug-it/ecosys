using System.Net.Http.Headers;
using Ecosys.Finance.Api.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Npgsql;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>
/// Runs the API in memory against a real PostgreSQL database, created for each test class and dropped afterwards.
/// Migrations run as the server's admin user; the API connects as the restricted app role, so row-level
/// security is exercised exactly as in production.
/// Set ECOSYS_TEST_DB to point at another server (default: localhost, user postgres).
/// </summary>
public sealed class FinanceApiFactory : WebApplicationFactory<Program>
{
    public const string SigningKey = "integration-test-signing-key-0123456789abcdef";

    private static readonly string ServerConnection =
        Environment.GetEnvironmentVariable("ECOSYS_TEST_DB") ?? "Host=localhost;Port=5432;Username=postgres;Password=postgres";

    public const string AppRolePassword = "ecosys-app-test-password";

    public FinanceApiFactory()
    {
        DatabaseName = $"ecosys_finance_test_{Guid.NewGuid():N}";
        AdminConnectionString = new NpgsqlConnectionStringBuilder(ServerConnection) { Database = DatabaseName }.ConnectionString;
        ConnectionString = new NpgsqlConnectionStringBuilder(ServerConnection)
        {
            Database = DatabaseName,
            Username = Ecosys.Finance.Infrastructure.Persistence.TenantSecurity.AppRole,
            Password = AppRolePassword,
        }.ConnectionString;
        EnsureAppRole();
    }

    public string DatabaseName { get; }

    /// <summary>Replaces services before the host starts, for example the KRA eTIMS client.</summary>
    public Action<Microsoft.Extensions.DependencyInjection.IServiceCollection>? ConfigureTestServices { get; init; }

    /// <summary>Configuration overrides applied after the test defaults.</summary>
    public IDictionary<string, string> Settings { get; } = new Dictionary<string, string>();

    /// <summary>Connects as the table owner, bypassing row-level security. For setup and integrity tests only.</summary>
    public string AdminConnectionString { get; }

    /// <summary>Connects as the restricted app role, like the API.</summary>
    public string ConnectionString { get; }

    private static readonly Lazy<bool> AppRoleReady = new(CreateAppRole, LazyThreadSafetyMode.ExecutionAndPublication);

    private static void EnsureAppRole() => _ = AppRoleReady.Value;

    private static bool CreateAppRole()
    {
        using var connection = new NpgsqlConnection(ServerConnection);
        connection.Open();
        using var command = new NpgsqlCommand($"""
            DO $$
            BEGIN
                CREATE ROLE {Ecosys.Finance.Infrastructure.Persistence.TenantSecurity.AppRole} LOGIN PASSWORD '{AppRolePassword}';
            EXCEPTION WHEN duplicate_object OR unique_violation THEN
                -- The role is shared with a local development API, which may have set another password.
                ALTER ROLE {Ecosys.Finance.Infrastructure.Persistence.TenantSecurity.AppRole} LOGIN PASSWORD '{AppRolePassword}';
            END $$;
            """, connection);
        command.ExecuteNonQuery();
        return true;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Finance", ConnectionString);
        builder.UseSetting("ConnectionStrings:FinanceMigrations", AdminConnectionString);
        builder.UseSetting("Auth:Issuer", "ecosys-test");
        builder.UseSetting("Auth:Audience", "ecosys-finance");
        builder.UseSetting("Auth:SigningKey", SigningKey);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("BackgroundJobs:Enabled", "false");
        builder.UseSetting("RateLimiting:Enabled", "false");
        builder.UseSetting("Entitlements:DefaultEdition", "Enterprise");
        foreach (var (key, value) in Settings) builder.UseSetting(key, value);
        if (ConfigureTestServices is { } configure) builder.ConfigureTestServices(configure);
    }

    /// <summary>An HTTP client signed in as the given user of the given tenant.</summary>
    public HttpClient ClientFor(Guid tenantId, string userId, params string[] permissions) => ClientFor(tenantId, userId, null, permissions);

    /// <summary>An HTTP client whose token carries the given edition (none: the configured default, Enterprise in tests).</summary>
    public HttpClient ClientFor(Guid tenantId, string userId, Edition? edition, params string[] permissions) =>
        Client(tenantId, userId, edition, mfa: true, permissions);

    /// <summary>An HTTP client whose user signed in with a password only, without a second factor.</summary>
    public HttpClient SingleFactorClientFor(Guid tenantId, string userId, params string[] permissions) =>
        Client(tenantId, userId, null, mfa: false, permissions);

    /// <summary>A user with every permission whose sign-in carries these roles.</summary>
    public HttpClient ClientWithRoles(Guid tenantId, string userId, params string[] roles) =>
        Client(tenantId, userId, null, mfa: true, [], roles);

    private HttpClient Client(Guid tenantId, string userId, Edition? edition, bool mfa, string[] permissions, string[]? roles = null)
    {
        var client = CreateClient();
        var token = DevTokenEndpoint.Issue(
            new AuthOptions { Issuer = "ecosys-test", Audience = "ecosys-finance", SigningKey = SigningKey },
            tenantId, userId, permissions.Length == 0 ? [Permissions.All] : permissions, edition, mfa, roles);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var connection = new NpgsqlConnection(ServerConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{DatabaseName}\" WITH (FORCE)", connection);
        await command.ExecuteNonQueryAsync();
    }
}
