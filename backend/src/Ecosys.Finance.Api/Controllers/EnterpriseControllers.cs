using Microsoft.AspNetCore.RateLimiting;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Domain.Group;
using Ecosys.Finance.Domain.Integration;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services.Group;
using Ecosys.Finance.Infrastructure.Services.Integration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

public sealed record IntegrationEventResponse(Guid Id, string Source, string EventId, string EventType, DateTimeOffset? OccurredAt,
    IntegrationEventStatus Status, int Attempts, string? LastError, string? ErrorCode, DateTimeOffset ReceivedAt, DateTimeOffset? NextAttemptAt,
    DateTimeOffset? ProcessedAt, Guid? JournalEntryId, string? IgnoredBy, string? IgnoreReason, System.Text.Json.JsonElement? Payload, bool Duplicate = false,
    string? TargetType = null, Guid? TargetId = null)
{
    public static IntegrationEventResponse From(IntegrationEvent e, bool withPayload = false, bool duplicate = false) => new(e.Id, e.Source, e.EventId,
        e.EventType, e.OccurredAt, e.Status, e.Attempts, e.LastError, e.ErrorCode, e.ReceivedAt, e.NextAttemptAt, e.ProcessedAt, e.JournalEntryId,
        e.IgnoredBy, e.IgnoreReason, withPayload ? System.Text.Json.JsonDocument.Parse(e.Payload).RootElement.Clone() : null, duplicate,
        e.TargetType, e.TargetId);
}

public sealed record AccountMapResponse(Guid Id, string Source, string Key, Guid AccountId)
{
    public static AccountMapResponse From(IntegrationAccountMap m) => new(m.Id, m.Source, m.Key, m.AccountId);
}

public sealed record IgnoreEventRequest(string Reason);

public sealed record EventTypeResponse(string Source, string EventType, string Effect);

/// <summary>
/// Events from other Ecosys products and outside systems. Each event is posted as one balanced journal; an event that
/// cannot be posted (for example an unmapped account) waits here to be fixed and retried, and is retried on a backoff.
/// </summary>
[RequiresEdition(Edition.Enterprise)]
[ApiController]
[Route("api/v1/companies/{companyId:guid}/integration")]
public sealed class IntegrationInboxController(IntegrationInboxService service) : ControllerBase
{
    /// <summary>Receive an event. The same source and event id again returns the first result (200); new events return 202.</summary>
    [HttpPost("events")]
    [Authorize(Permissions.PostingsSystem)]
    public async Task<ActionResult<IntegrationEventResponse>> Receive(Guid companyId, IntegrationEventRequest request, CancellationToken ct)
    {
        var result = await service.ReceiveAsync(companyId, request, ct);
        return StatusCode(result.Duplicate ? StatusCodes.Status200OK : StatusCodes.Status202Accepted,
            IntegrationEventResponse.From(result.Event, duplicate: result.Duplicate));
    }

    [HttpGet("events")]
    [Authorize(Permissions.IntegrationManage)]
    public async Task<IEnumerable<IntegrationEventResponse>> List(Guid companyId, [FromQuery] IntegrationEventStatus? status, [FromQuery] string? source,
        CancellationToken ct) => (await service.ListAsync(companyId, status, source, ct)).Select(e => IntegrationEventResponse.From(e));

    [HttpGet("events/{id:guid}")]
    [Authorize(Permissions.IntegrationManage)]
    public async Task<IntegrationEventResponse> Get(Guid companyId, Guid id, CancellationToken ct) =>
        IntegrationEventResponse.From(await service.GetAsync(companyId, id, ct), withPayload: true);

    /// <summary>The typed events from other Ecosys products. Any other event uses the generic posting payload.</summary>
    [HttpGet("event-types")]
    [Authorize(Permissions.IntegrationManage)]
    public IEnumerable<EventTypeResponse> EventTypes() => IntegrationAdapters.Catalogue.Select(c => new EventTypeResponse(c.Source, c.EventType, c.Effect));

    [HttpGet("summary")]
    [Authorize(Permissions.IntegrationManage)]
    public Task<InboxSummary> Summary(Guid companyId, CancellationToken ct) => service.SummaryAsync(companyId, ct);

    [HttpPost("events/{id:guid}/retry")]
    [Authorize(Permissions.IntegrationManage)]
    public async Task<IntegrationEventResponse> Retry(Guid companyId, Guid id, CancellationToken ct) =>
        IntegrationEventResponse.From(await service.RetryAsync(companyId, id, ct));

    [HttpPost("events/{id:guid}/ignore")]
    [Authorize(Permissions.IntegrationManage)]
    public async Task<IntegrationEventResponse> Ignore(Guid companyId, Guid id, IgnoreEventRequest request, CancellationToken ct) =>
        IntegrationEventResponse.From(await service.IgnoreAsync(companyId, id, request.Reason, ct));

    [HttpGet("account-maps")]
    [Authorize(Permissions.IntegrationManage)]
    public async Task<IEnumerable<AccountMapResponse>> Maps(Guid companyId, CancellationToken ct) =>
        (await service.MapsAsync(companyId, ct)).Select(AccountMapResponse.From);

    [HttpPut("account-maps")]
    [Authorize(Permissions.IntegrationManage)]
    public async Task<AccountMapResponse> SetMap(Guid companyId, AccountMapRequest request, CancellationToken ct) =>
        AccountMapResponse.From(await service.SetMapAsync(companyId, request, ct));

    [HttpDelete("account-maps/{id:guid}")]
    [Authorize(Permissions.IntegrationManage)]
    public async Task<IActionResult> DeleteMap(Guid companyId, Guid id, CancellationToken ct)
    {
        await service.DeleteMapAsync(companyId, id, ct);
        return NoContent();
    }
}

public sealed record IntercompanyAccountResponse(Guid Id, Guid CounterpartyCompanyId, Guid AccountId)
{
    public static IntercompanyAccountResponse From(IntercompanyAccount a) => new(a.Id, a.CounterpartyCompanyId, a.AccountId);
}

public sealed record IntercompanyResponse(Guid Id, string? Number, Guid SourceCompanyId, Guid TargetCompanyId, DateOnly Date, string Description,
    string? Reference, IReadOnlyList<IntercompanyLine> SourceLines, IReadOnlyList<IntercompanyLine> TargetLines, decimal ExchangeRate,
    decimal SourceAmount, decimal TargetAmount, Guid? SourceJournalId, Guid? TargetJournalId, string CreatedBy, DateTimeOffset CreatedAt)
{
    public static IntercompanyResponse From(IntercompanyTransaction t) => new(t.Id, t.Number, t.SourceCompanyId, t.TargetCompanyId, t.Date,
        t.Description, t.Reference, t.SourceLines, t.TargetLines, t.ExchangeRate, t.SourceAmount, t.TargetAmount, t.SourceJournalId,
        t.TargetJournalId, t.CreatedBy, t.CreatedAt);
}

[RequiresEdition(Edition.Enterprise)]
[ApiController]
[Route("api/v1/companies/{companyId:guid}/intercompany")]
public sealed class IntercompanyController(IntercompanyService service) : ControllerBase
{
    [HttpGet("accounts")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<IntercompanyAccountResponse>> Accounts(Guid companyId, CancellationToken ct) =>
        (await service.AccountsAsync(companyId, ct)).Select(IntercompanyAccountResponse.From);

    [HttpPut("accounts")]
    [Authorize(Permissions.IntercompanyManage)]
    public async Task<IntercompanyAccountResponse> SetAccount(Guid companyId, IntercompanyAccountRequest request, CancellationToken ct) =>
        IntercompanyAccountResponse.From(await service.SetAccountAsync(companyId, request, ct));

    [HttpGet("transactions")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<IntercompanyResponse>> List(Guid companyId, CancellationToken ct) =>
        (await service.ListAsync(companyId, ct)).Select(IntercompanyResponse.From);

    [HttpGet("transactions/{id:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IntercompanyResponse> Get(Guid companyId, Guid id, CancellationToken ct) =>
        IntercompanyResponse.From(await service.GetAsync(companyId, id, ct));

    /// <summary>Post to this company and the counterparty in one transaction.</summary>
    [HttpPost("transactions")]
    [Authorize(Permissions.IntercompanyManage)]
    public async Task<ActionResult<IntercompanyResponse>> Post(Guid companyId, IntercompanyRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, IntercompanyResponse.From(await service.PostAsync(companyId, request, ct)));
}

[RequiresEdition(Edition.Enterprise)]
[ApiController]
[Route("api/v1/intercompany/reconciliation")]
public sealed class IntercompanyReconciliationController(IntercompanyService service) : ControllerBase
{
    /// <summary>Every pair of companies with intercompany accounts, with each side's balance and the difference.</summary>
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public Task<IntercompanyReconciliation> Get([FromQuery] DateOnly asOf, CancellationToken ct) => service.ReconcileAsync(asOf, ct);
}

public sealed record ConsolidationGroupResponse(Guid Id, string Name, Guid ParentCompanyId, string Currency, IReadOnlyList<ConsolidationMember> Members)
{
    public static ConsolidationGroupResponse From(ConsolidationGroup g) => new(g.Id, g.Name, g.ParentCompanyId, g.Currency, g.Members);
}

public sealed record ConsolidationAdjustmentResponse(Guid Id, DateOnly Date, string Description, IReadOnlyList<ConsolidationAdjustmentLine> Lines,
    string CreatedBy, DateTimeOffset CreatedAt)
{
    public static ConsolidationAdjustmentResponse From(ConsolidationAdjustment a) => new(a.Id, a.Date, a.Description, a.Lines, a.CreatedBy, a.CreatedAt);
}

[RequiresEdition(Edition.Enterprise)]
[ApiController]
[Route("api/v1/consolidation-groups")]
public sealed class ConsolidationController(ConsolidationService service) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<ConsolidationGroupResponse>> List(CancellationToken ct) =>
        (await service.ListAsync(ct)).Select(ConsolidationGroupResponse.From);

    [HttpGet("{id:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<ConsolidationGroupResponse> Get(Guid id, CancellationToken ct) => ConsolidationGroupResponse.From(await service.GetAsync(id, ct));

    [HttpPost]
    [Authorize(Permissions.ConsolidationManage)]
    public async Task<ActionResult<ConsolidationGroupResponse>> Create(ConsolidationGroupRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, ConsolidationGroupResponse.From(await service.CreateAsync(request, ct)));

    [HttpPut("{id:guid}")]
    [Authorize(Permissions.ConsolidationManage)]
    public async Task<ConsolidationGroupResponse> Update(Guid id, ConsolidationGroupRequest request, CancellationToken ct) =>
        ConsolidationGroupResponse.From(await service.UpdateAsync(id, request, ct));

    [HttpGet("{id:guid}/adjustments")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<ConsolidationAdjustmentResponse>> Adjustments(Guid id, CancellationToken ct) =>
        (await service.AdjustmentsAsync(id, ct)).Select(ConsolidationAdjustmentResponse.From);

    [HttpPost("{id:guid}/adjustments")]
    [Authorize(Permissions.ConsolidationManage)]
    public async Task<ActionResult<ConsolidationAdjustmentResponse>> AddAdjustment(Guid id, ConsolidationAdjustmentRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, ConsolidationAdjustmentResponse.From(await service.AddAdjustmentAsync(id, request, ct)));

    [HttpDelete("{id:guid}/adjustments/{adjustmentId:guid}")]
    [Authorize(Permissions.ConsolidationManage)]
    public async Task<IActionResult> DeleteAdjustment(Guid id, Guid adjustmentId, CancellationToken ct)
    {
        await service.DeleteAdjustmentAsync(id, adjustmentId, ct);
        return NoContent();
    }

    /// <summary>The consolidated trial balance and summary for the period; balance sheet items are at the end date.</summary>
    [EnableRateLimiting(RateLimits.Heavy)]
    [HttpGet("{id:guid}/consolidation")]
    [Authorize(Permissions.LedgerView)]
    public Task<Consolidation> Consolidate(Guid id, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        service.ConsolidateAsync(id, from, to, ct);
}

[RequiresEdition(Edition.Enterprise)]
[ApiController]
[Route("api/v1/companies/{companyId:guid}/intelligence")]
public sealed class IntelligenceController(FinancialIntelligence intelligence) : ControllerBase
{
    [HttpGet("anomalies")]
    [Authorize(Permissions.LedgerView)]
    public Task<AnomalyReport> Anomalies(Guid companyId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        intelligence.AnomaliesAsync(companyId, from, to, ct);

    [HttpGet("cash-forecast")]
    [Authorize(Permissions.LedgerView)]
    public Task<CashForecast> CashForecast(Guid companyId, [FromQuery] DateOnly asOf, [FromQuery] int weeks = 13, CancellationToken ct = default) =>
        intelligence.CashForecastAsync(companyId, asOf, weeks, ct);

    [HttpGet("indicators")]
    [Authorize(Permissions.LedgerView)]
    public Task<KeyIndicators> Indicators(Guid companyId, [FromQuery] DateOnly asOf, CancellationToken ct) =>
        intelligence.KeyIndicatorsAsync(companyId, asOf, ct);
}

/// <summary>
/// Accepted quotations (from CRM) and approved purchase orders (from Procurement). They post nothing; they arrive through
/// the integration inbox and give the order book and committed cost. Invoices, bills and goods received notes that name
/// them use them up.
/// </summary>
[RequiresEdition(Edition.Enterprise)]
[ApiController]
[Route("api/v1/companies/{companyId:guid}/commitments")]
public sealed class CommitmentsController(CommitmentReports reports, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public Task<CommitmentSummary> List(Guid companyId, CancellationToken ct, [FromQuery] Domain.Commitments.CommitmentKind? kind = null,
        [FromQuery] DateOnly? asOf = null, [FromQuery] bool openOnly = false) =>
        reports.ListAsync(companyId, asOf ?? Domain.Common.BusinessDate.Today(clock), kind, openOnly, ct);

    [HttpGet("{id:guid}")]
    [Authorize(Permissions.LedgerView)]
    public Task<CommitmentDetail> Get(Guid companyId, Guid id, CancellationToken ct) => reports.GetAsync(companyId, id, ct);
}
