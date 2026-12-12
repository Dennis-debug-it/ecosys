using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Infrastructure.Services.Ledger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

public sealed record RecurringJournalResponse(
    Guid Id, string Name, string Description, string? Reference, RecurrenceFrequency Frequency, int Interval,
    DateOnly StartDate, DateOnly? EndDate, int? Occurrences, RecurringStatus Status, int PostedCount, DateOnly? NextRunDate,
    decimal Total, IReadOnlyList<RecurringJournalLine> Lines, string CreatedBy, DateTimeOffset CreatedAt,
    string? ApprovedBy, DateTimeOffset? ApprovedAt, DateTimeOffset? LastRunAt, string? LastError)
{
    public static RecurringJournalResponse From(RecurringJournal r) => new(r.Id, r.Name, r.Description, r.Reference, r.Frequency, r.Interval,
        r.StartDate, r.EndDate, r.Occurrences, r.Status, r.PostedCount, r.NextRunDate, r.Total, r.Lines, r.CreatedBy, r.CreatedAt,
        r.ApprovedBy, r.ApprovedAt, r.LastRunAt, r.LastError);
}

public sealed record RunDueRequest(DateOnly? AsOf);

public sealed record RunDueResponse(int Posted);

/// <summary>
/// Journals that repeat on a schedule: set up by one person, approved by another, then posted automatically on each
/// due date by the scheduler. Use them for rent, standing accruals and releasing prepayments over a number of months.
/// </summary>
[ApiController]
[Route("api/v1/companies/{companyId:guid}/recurring-journals")]
public sealed class RecurringJournalsController(RecurringJournalService service) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<RecurringJournalResponse>> List(Guid companyId, CancellationToken ct) =>
        (await service.ListAsync(companyId, ct)).Select(RecurringJournalResponse.From);

    [HttpGet("{id:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<RecurringJournalResponse> Get(Guid companyId, Guid id, CancellationToken ct) =>
        RecurringJournalResponse.From(await service.GetAsync(companyId, id, ct));

    [HttpGet("{id:guid}/journals")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<JournalResponse>> Journals(Guid companyId, Guid id, CancellationToken ct) =>
        (await service.JournalsAsync(companyId, id, ct)).Select(JournalResponse.From);

    [HttpPost]
    [Authorize(Permissions.JournalsCreate)]
    public async Task<ActionResult<RecurringJournalResponse>> Create(Guid companyId, RecurringJournalRequest request, CancellationToken ct)
    {
        var template = await service.CreateAsync(companyId, request, ct);
        return CreatedAtAction(nameof(Get), new { companyId, id = template.Id }, RecurringJournalResponse.From(template));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Permissions.JournalsCreate)]
    public async Task<RecurringJournalResponse> Update(Guid companyId, Guid id, RecurringJournalRequest request, CancellationToken ct) =>
        RecurringJournalResponse.From(await service.UpdateAsync(companyId, id, request, ct));

    [HttpDelete("{id:guid}")]
    [Authorize(Permissions.JournalsCreate)]
    public async Task<IActionResult> Delete(Guid companyId, Guid id, CancellationToken ct)
    {
        await service.DeleteAsync(companyId, id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/approve")]
    [Authorize(Permissions.JournalsApprove)]
    public async Task<RecurringJournalResponse> Approve(Guid companyId, Guid id, CancellationToken ct) =>
        RecurringJournalResponse.From(await service.ApproveAsync(companyId, id, ct));

    [HttpPost("{id:guid}/pause")]
    [Authorize(Permissions.JournalsCreate)]
    public async Task<RecurringJournalResponse> Pause(Guid companyId, Guid id, CancellationToken ct) =>
        RecurringJournalResponse.From(await service.PauseAsync(companyId, id, ct));

    [HttpPost("{id:guid}/resume")]
    [Authorize(Permissions.JournalsApprove)]
    public async Task<RecurringJournalResponse> Resume(Guid companyId, Guid id, CancellationToken ct) =>
        RecurringJournalResponse.From(await service.ResumeAsync(companyId, id, ct));

    [HttpPost("{id:guid}/end")]
    [Authorize(Permissions.JournalsCreate)]
    public async Task<RecurringJournalResponse> End(Guid companyId, Guid id, CancellationToken ct) =>
        RecurringJournalResponse.From(await service.EndAsync(companyId, id, ct));

    /// <summary>Posts now whatever is due up to today (or an earlier day), without waiting for the scheduler.</summary>
    [HttpPost("run-due")]
    [Authorize(Permissions.JournalsApprove)]
    public async Task<RunDueResponse> RunDue(Guid companyId, RunDueRequest request, [FromServices] TimeProvider clock, CancellationToken ct)
    {
        var today = BusinessDate.Today(clock);
        var asOf = request.AsOf is { } d && d < today ? d : today;
        return new RunDueResponse(await service.ProcessDueAsync(asOf, companyId, ct));
    }
}

public sealed record RevaluationRequest(DateOnly AsOf);

/// <summary>Period-end revaluation of foreign-currency receivables, payables and bank balances.</summary>
[ApiController]
[Route("api/v1/companies/{companyId:guid}/revaluations")]
public sealed class RevaluationsController(RevaluationService service) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<JournalResponse>> List(Guid companyId, CancellationToken ct) =>
        (await service.ListAsync(companyId, ct)).Select(JournalResponse.From);

    [HttpGet("preview")]
    [Authorize(Permissions.LedgerView)]
    public Task<RevaluationPreview> Preview(Guid companyId, [FromQuery] DateOnly asOf, CancellationToken ct) =>
        service.PreviewAsync(companyId, asOf, ct);

    [HttpPost]
    [Authorize(Permissions.RevaluationRun)]
    public async Task<ActionResult<JournalResponse>> Post(Guid companyId, RevaluationRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, JournalResponse.From(await service.PostAsync(companyId, request.AsOf, ct)));
}
