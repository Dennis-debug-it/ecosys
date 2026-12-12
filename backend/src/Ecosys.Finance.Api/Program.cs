using System.Text.Json.Serialization;
using Ecosys.Finance.Api;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Errors;
using Ecosys.Finance.Infrastructure;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Finance")
    ?? throw new InvalidOperationException("Set the connection string ConnectionStrings:Finance.");

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.Configure<Ecosys.Finance.Infrastructure.Services.Messaging.EmailOptions>(
    builder.Configuration.GetSection(Ecosys.Finance.Infrastructure.Services.Messaging.EmailOptions.Section));
if (!string.IsNullOrWhiteSpace(builder.Configuration["Email:Smtp:Host"]))
    builder.Services.AddSingleton<Ecosys.Finance.Infrastructure.Services.Messaging.IEmailSender, Ecosys.Finance.Infrastructure.Services.Messaging.SmtpEmailSender>();
builder.Services.AddFinanceInfrastructure(connectionString);
builder.Services.Configure<Ecosys.Finance.Infrastructure.Services.Insights.AssistantOptions>(
    builder.Configuration.GetSection(Ecosys.Finance.Infrastructure.Services.Insights.AssistantOptions.Section));
builder.Services.AddFinanceAuth(builder.Configuration);
builder.Services.Configure<Ecosys.Finance.Infrastructure.Services.Privacy.PrivacyOptions>(
    builder.Configuration.GetSection(Ecosys.Finance.Infrastructure.Services.Privacy.PrivacyOptions.Section));
builder.Services.Configure<Ecosys.Finance.Api.Auth.EntitlementOptions>(builder.Configuration.GetSection(Ecosys.Finance.Api.Auth.EntitlementOptions.Section));
// Background jobs: M-Pesa retries and the eTIMS outbox. Tests switch them off to drive the work directly.
if (builder.Configuration.GetValue("BackgroundJobs:Enabled", true))
{
    builder.Services.AddHostedService<Ecosys.Finance.Infrastructure.Services.Banking.MpesaRetryService>();
    builder.Services.AddHostedService<Ecosys.Finance.Infrastructure.Services.Etims.EtimsOutboxService>();
    builder.Services.AddHostedService<Ecosys.Finance.Infrastructure.Services.Scheduling.SchedulerService>();
}

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddFinanceRateLimits(builder.Configuration);
builder.Services.AddExceptionHandler<ExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy =>
    policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod()));

// Behind Nginx: trust X-Forwarded-For and X-Forwarded-Proto from the proxy.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    if (builder.Configuration.GetValue<bool>("ReverseProxy:TrustAllProxies"))
    {
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    }
});

var app = builder.Build();

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    // Migrations run as the table owner; the API itself connects as the restricted app role.
    var migrationConnection = app.Configuration.GetConnectionString("FinanceMigrations");
    if (string.IsNullOrWhiteSpace(migrationConnection)) migrationConnection = connectionString;
    var options = new DbContextOptionsBuilder<FinanceDbContext>();
    DependencyInjection.ConfigureDbContext(options, migrationConnection);
    await using var db = new FinanceDbContext(options.Options, new SystemUser(Guid.Empty, "migrator"), TimeProvider.System);
    await db.Database.MigrateAsync();
}

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapControllers();
app.MapHealthChecks("/health").AllowAnonymous();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.MapDevTokenEndpoint();
}

await app.RunAsync();

/// <summary>Entry point, visible to the integration tests.</summary>
public partial class Program;
