using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Integration;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ecosys.Finance.Infrastructure.Services.Integration;

/// <summary>An event as sent. Payload is the event's own JSON; posting events carry date and lines (see <see cref="InboxPayload"/>).</summary>
public sealed record IntegrationEventRequest(string Source, string EventId, string EventType, JsonElement Payload, DateTimeOffset? OccurredAt = null);

/// <summary>
/// The posting content of an event. Each line names its account by code, or by a key the company maps for the source
/// (for example "pos.cash"). Amounts are in the event's currency, the company's base currency by default.
/// </summary>
public sealed record InboxPayload(DateOnly? Date, string? Description, string? Reference, string? Currency, decimal? ExchangeRate, List<InboxLine>? Lines);

public sealed record InboxLine(string? AccountCode, string? Account, decimal Debit, decimal Credit, string? Description = null, string? BranchCode = null,
    string? CostCentreCode = null, string? DepartmentCode = null, string? ProjectCode = null);

public sealed record AccountMapRequest(string Source, string Key, Guid AccountId);

public sealed record InboxSummary(int Pending, int Failed, int Posted, int Ignored, DateTimeOffset? OldestFailedAt, int Applied = 0);

public sealed record ReceiveResult(IntegrationEvent Event, bool Duplicate);

/// <summary>
/// The integration inbox. Events are stored first, then posted, so nothing a source sends is lost: a failure stays in
/// the inbox with its reason, is retried with backoff, and can be retried or set aside by a person.
/// </summary>
public sealed class IntegrationInboxService(
    FinanceDbContext db,
    CompanyContext companies,
    PostingEngine posting,
    JournalLineResolver resolver,
    IntegrationAdapters adapters,
    ICurrentUser user,
    TimeProvider clock,
    Messaging.Notifier notifier,
    ILogger<IntegrationInboxService> logger) : Scheduling.IScheduledJob
{
    public const string AudiencePermission = "finance.integration.manage";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Name => "integration-inbox";

    public async Task<ReceiveResult> ReceiveAsync(Guid companyId, IntegrationEventRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var payload = request.Payload.ValueKind == JsonValueKind.Undefined ? "{}" : request.Payload.GetRawText();
        if (Encoding.UTF8.GetByteCount(payload) > IntegrationEvent.MaxPayloadBytes) throw new DomainException("validation", "The event payload is over 256 KB.");
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
        var source = (request.Source ?? "").Trim().ToLowerInvariant();

        var existing = await db.IntegrationEvents.AsNoTracking()
            .SingleOrDefaultAsync(e => e.CompanyId == companyId && e.Source == source && e.EventId == request.EventId, ct);
        if (existing is not null) return Duplicate(existing, hash);

        var received = IntegrationEvent.Receive(companyId, source, request.EventId, request.EventType, request.OccurredAt, payload, hash, clock.GetUtcNow());
        db.IntegrationEvents.Add(received);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The same event arrived twice at once.
            db.ChangeTracker.Clear();
            return Duplicate(await db.IntegrationEvents.AsNoTracking()
                .SingleAsync(e => e.CompanyId == companyId && e.Source == source && e.EventId == request.EventId, ct), hash);
        }
        await JobTenant.EnsureAsync(db, JobTenant.Scheduler, company.TenantId, ct);
        await db.SaveChangesAsync(ct);
        return new ReceiveResult(await ProcessAsync(companyId, received.Id, ct), false);
    }

    private static ReceiveResult Duplicate(IntegrationEvent existing, string hash) =>
        existing.PayloadHash == hash
            ? new ReceiveResult(existing, true)
            : throw new ConflictException("event_conflict", $"Event {existing.EventId} from {existing.Source} was already received with different content.");

    public async Task<List<IntegrationEvent>> ListAsync(Guid companyId, IntegrationEventStatus? status, string? source, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.IntegrationEvents.AsNoTracking().Where(e => e.CompanyId == companyId);
        if (status is { } s) query = query.Where(e => e.Status == s);
        if (!string.IsNullOrWhiteSpace(source)) query = query.Where(e => e.Source == source.ToLowerInvariant());
        return await query.OrderByDescending(e => e.ReceivedAt).Take(500).ToListAsync(ct);
    }

    public async Task<IntegrationEvent> GetAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.IntegrationEvents.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id && e.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Integration event", id);

    public async Task<InboxSummary> SummaryAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var counts = await db.IntegrationEvents.AsNoTracking().Where(e => e.CompanyId == companyId)
            .GroupBy(e => e.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var oldest = await db.IntegrationEvents.AsNoTracking().Where(e => e.CompanyId == companyId && e.Status == IntegrationEventStatus.Failed)
            .MinAsync(e => (DateTimeOffset?)e.ReceivedAt, ct);
        return new InboxSummary(counts.GetValueOrDefault(IntegrationEventStatus.Pending), counts.GetValueOrDefault(IntegrationEventStatus.Failed),
            counts.GetValueOrDefault(IntegrationEventStatus.Posted), counts.GetValueOrDefault(IntegrationEventStatus.Ignored), oldest,
            counts.GetValueOrDefault(IntegrationEventStatus.Applied));
    }

    public async Task<IntegrationEvent> RetryAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var e = await GetAsync(companyId, id, ct);
        e.EnsureCanRetry();
        return await ProcessAsync(companyId, id, ct);
    }

    public async Task<IntegrationEvent> IgnoreAsync(Guid companyId, Guid id, string reason, CancellationToken ct)
    {
        var e = await db.IntegrationEvents.SingleOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId, ct) ?? throw new NotFoundException("Integration event", id);
        e.Ignore(user.UserId, reason, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return e;
    }

    // ---- Account maps

    public async Task<List<IntegrationAccountMap>> MapsAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.IntegrationAccountMaps.AsNoTracking().Where(m => m.CompanyId == companyId).OrderBy(m => m.Source).ThenBy(m => m.Key).ToListAsync(ct);
    }

    public async Task<IntegrationAccountMap> SetMapAsync(Guid companyId, AccountMapRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == request.AccountId && a.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Account", request.AccountId);
        if (!account.IsPostable) throw new DomainException("validation", $"Account {account.Code} is a heading.");
        var source = request.Source.Trim().ToLowerInvariant();
        var map = await db.IntegrationAccountMaps.SingleOrDefaultAsync(m => m.CompanyId == companyId && m.Source == source && m.Key == request.Key, ct);
        if (map is null) db.IntegrationAccountMaps.Add(map = new IntegrationAccountMap(companyId, source, request.Key, request.AccountId));
        else map.Remap(request.AccountId);
        await db.SaveChangesAsync(ct);
        return map;
    }

    public async Task DeleteMapAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var map = await db.IntegrationAccountMaps.SingleOrDefaultAsync(m => m.Id == id && m.CompanyId == companyId, ct) ?? throw new NotFoundException("Account map", id);
        db.IntegrationAccountMaps.Remove(map);
        await db.SaveChangesAsync(ct);
    }

    // ---- Processing

    /// <summary>Retries failed and pending events that are due, for every company of the tenant in scope.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var due = await db.IntegrationEvents.AsNoTracking()
            .Where(e => (e.Status == IntegrationEventStatus.Pending || e.Status == IntegrationEventStatus.Failed) && e.NextAttemptAt != null && e.NextAttemptAt <= now)
            .OrderBy(e => e.ReceivedAt).Select(e => new { e.Id, e.CompanyId }).Take(100).ToListAsync(ct);
        foreach (var e in due) await ProcessAsync(e.CompanyId, e.Id, ct);
    }

    private async Task<IntegrationEvent> ProcessAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var company = await companies.GetAsync(companyId, ct);
        var e = await db.IntegrationEvents.SingleAsync(x => x.Id == id, ct);
        var key = $"inbox:{e.Source}:{e.EventId}";
        try
        {
            if (IntegrationAdapters.Handles(e.Source, e.EventType))
            {
                await posting.ExecuteInTransactionAsync(async () =>
                {
                    var outcome = await adapters.ApplyAsync(company, e, ct);
                    e.MarkApplied(outcome.TargetType, outcome.TargetId, outcome.JournalId, clock.GetUtcNow());
                    await db.SaveChangesAsync(ct);
                }, ct);
                return e;
            }

            InboxPayload payload;
            try
            {
                payload = JsonSerializer.Deserialize<InboxPayload>(e.Payload, Json) ?? throw new JsonException("Empty payload.");
            }
            catch (JsonException ex)
            {
                throw new DomainException("invalid_payload", $"The payload is not a valid posting event: {ex.Message}");
            }
            if (payload.Lines is not { Count: > 0 })
            {
                e.MarkNothingToPost(clock.GetUtcNow());
                await db.SaveChangesAsync(ct);
                return e;
            }

            await posting.ExecuteInTransactionAsync(async () =>
            {
                var date = payload.Date ?? throw new DomainException("invalid_payload", "The payload has lines but no date.");
                var lines = await ResolveAsync(company, e.Source, payload, date, ct);
                var journal = await posting.PostDocumentAsync(company, new DocumentPosting(Truncate(e.Source.ToUpperInvariant(), 50), Truncate(e.EventId, 100), key, date,
                    Truncate(payload.Description ?? $"{e.EventType} from {e.Source}", 500), Truncate(payload.Reference ?? e.EventId, 100), lines), ct);
                e.MarkPosted(journal.Id, clock.GetUtcNow());
                await db.SaveChangesAsync(ct);
            }, ct);
        }
        catch (DomainException ex)
        {
            db.ChangeTracker.Clear();
            e = await db.IntegrationEvents.SingleAsync(x => x.Id == id, ct);
            if (ex.Code == "already_posted" && await db.JournalEntries.AsNoTracking().Where(j => j.CompanyId == companyId && j.IdempotencyKey == key)
                    .Select(j => (Guid?)j.Id).SingleOrDefaultAsync(ct) is { } posted)
            {
                e.MarkPosted(posted, clock.GetUtcNow());
            }
            else
            {
                e.MarkFailed(ex.Code, ex.Message, clock.GetUtcNow());
                logger.LogWarning("Integration event {Source}/{EventId} failed: {Code} {Message}", e.Source, e.EventId, ex.Code, ex.Message);
                if (e.Attempts == 1)
                    notifier.ToAudience(companyId, AudiencePermission, "Integration", $"Event from {e.Source} could not be posted", ex.Message, $"/integration/events/{e.Id}");
            }
            await db.SaveChangesAsync(ct);
        }
        return e;
    }

    private async Task<List<JournalLineSpec>> ResolveAsync(Domain.Setup.Company company, string source, InboxPayload payload, DateOnly date, CancellationToken ct)
    {
        var currency = payload.Currency?.ToUpperInvariant() ?? company.BaseCurrency;
        var rate = payload.ExchangeRate ?? await resolver.ExchangeRateAsync(company, currency, date, ct);
        var codes = payload.Lines!.Select(l => l.AccountCode).OfType<string>().Distinct().ToList();
        var byCode = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == company.Id && codes.Contains(a.Code)).ToDictionaryAsync(a => a.Code, a => a.Id, ct);
        var keys = payload.Lines!.Select(l => l.Account).OfType<string>().Distinct().ToList();
        var maps = await db.IntegrationAccountMaps.AsNoTracking().Where(m => m.CompanyId == company.Id && m.Source == source && keys.Contains(m.Key))
            .ToDictionaryAsync(m => m.Key, m => m.AccountId, ct);
        var branches = await db.Branches.AsNoTracking().Where(b => b.CompanyId == company.Id).ToDictionaryAsync(b => b.Code, b => b.Id, ct);
        var dims = await db.Dimensions.AsNoTracking().Where(d => d.CompanyId == company.Id).Select(d => new { d.Id, d.Type, d.Code }).ToListAsync(ct);

        Guid? Dim(string? code, DimensionType type) => code is null ? null
            : dims.FirstOrDefault(d => d.Type == type && d.Code == code.ToUpperInvariant())?.Id
              ?? throw new DomainException("mapping_missing", $"No {type} with code {code}.");

        return payload.Lines!.Select((l, i) =>
        {
            Guid account;
            if (l.AccountCode is { } code) account = byCode.TryGetValue(code, out var a) ? a : throw new DomainException("mapping_missing", $"Line {i + 1}: no account {code}.");
            else if (l.Account is { } k) account = maps.TryGetValue(k, out var m) ? m : throw new DomainException("mapping_missing", $"Line {i + 1}: no account is mapped for {source} key '{k}'.");
            else throw new DomainException("invalid_payload", $"Line {i + 1}: give accountCode or account.");
            Guid? branch = l.BranchCode is { } bc ? branches.TryGetValue(bc, out var b) ? b : throw new DomainException("mapping_missing", $"No branch {bc}.") : null;
            return new JournalLineSpec(account, l.Debit, l.Credit, currency, rate, branch, l.Description,
                Dimensions: new LineDimensions(Dim(l.CostCentreCode, DimensionType.CostCentre), Dim(l.DepartmentCode, DimensionType.Department), Dim(l.ProjectCode, DimensionType.Project)));
        }).ToList();
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
