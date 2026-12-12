using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

[ApiController]
[Route("api/v1/companies/{companyId:guid}/journals")]
public sealed class JournalsController(JournalService journals, PostingEngine posting) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<PagedResponse<JournalResponse>> List(
        Guid companyId,
        [FromQuery] JournalStatus? status,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default)
    {
        var query = new JournalQuery(status, from, to, search, page, pageSize);
        var (items, total) = await journals.ListAsync(companyId, query, ct);
        return new PagedResponse<JournalResponse>(items.Select(JournalResponse.From).ToList(), Math.Max(page, 1), Math.Clamp(pageSize, 1, 200), total);
    }

    [HttpGet("{journalId:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<JournalResponse> Get(Guid companyId, Guid journalId, CancellationToken ct) =>
        JournalResponse.From(await journals.GetAsync(companyId, journalId, ct));

    /// <summary>The record the journal came from (invoice, payment, asset, claim…), for drill-down. 204 for manual journals.</summary>
    [HttpGet("{journalId:guid}/source")]
    [Authorize(Permissions.LedgerView)]
    public async Task<ActionResult<Infrastructure.Services.Ledger.JournalSource>> Source(Guid companyId, Guid journalId,
        [FromServices] Infrastructure.Services.Ledger.JournalSourceLocator locator, CancellationToken ct) =>
        await locator.FindAsync(companyId, journalId, ct) is { } source ? source : NoContent();

    [HttpPost]
    [Authorize(Permissions.JournalsCreate)]
    public async Task<ActionResult<JournalResponse>> CreateDraft(Guid companyId, JournalDraftRequest request, CancellationToken ct)
    {
        var journal = await journals.CreateDraftAsync(companyId, request, ct);
        return CreatedAtAction(nameof(Get), new { companyId, journalId = journal.Id }, JournalResponse.From(journal));
    }

    [HttpPut("{journalId:guid}")]
    [Authorize(Permissions.JournalsCreate)]
    public async Task<JournalResponse> UpdateDraft(Guid companyId, Guid journalId, JournalDraftRequest request, CancellationToken ct) =>
        JournalResponse.From(await journals.UpdateDraftAsync(companyId, journalId, request, ct));

    [HttpDelete("{journalId:guid}")]
    [Authorize(Permissions.JournalsCreate)]
    public async Task<IActionResult> DeleteDraft(Guid companyId, Guid journalId, CancellationToken ct)
    {
        await journals.DeleteDraftAsync(companyId, journalId, ct);
        return NoContent();
    }

    [HttpPost("{journalId:guid}/submit")]
    [Authorize(Permissions.JournalsCreate)]
    public async Task<JournalResponse> Submit(Guid companyId, Guid journalId, CancellationToken ct) =>
        JournalResponse.From(await journals.SubmitAsync(companyId, journalId, ct));

    [HttpPost("{journalId:guid}/return")]
    [Authorize(Permissions.JournalsApprove)]
    public async Task<JournalResponse> ReturnToDraft(Guid companyId, Guid journalId, CancellationToken ct) =>
        JournalResponse.From(await journals.ReturnToDraftAsync(companyId, journalId, ct));

    /// <summary>Approve and post. The approver must be a different user from the journal's creator.</summary>
    [HttpPost("{journalId:guid}/post")]
    [Authorize(Permissions.JournalsApprove)]
    public async Task<JournalResponse> Post(Guid companyId, Guid journalId, CancellationToken ct) =>
        JournalResponse.From(await posting.PostAsync(companyId, journalId, ct));

    [HttpPost("{journalId:guid}/reverse")]
    [Authorize(Permissions.JournalsReverse)]
    public async Task<ActionResult<JournalResponse>> Reverse(Guid companyId, Guid journalId, ReverseJournalRequest request, CancellationToken ct)
    {
        var reversal = await posting.ReverseAsync(companyId, journalId, request, ct);
        return CreatedAtAction(nameof(Get), new { companyId, journalId = reversal.Id }, JournalResponse.From(reversal));
    }
}

/// <summary>
/// The posting API for sub-ledgers and other Ecosys products (HRMIS payroll, ServiceOps billing and so on).
/// Journals post immediately. Retries with the same idempotency key are safe.
/// </summary>
[ApiController]
[Route("api/v1/companies/{companyId:guid}/postings")]
public sealed class PostingsController(PostingEngine posting) : ControllerBase
{
    [HttpPost]
    [Authorize(Permissions.PostingsSystem)]
    public async Task<ActionResult<JournalResponse>> Post(Guid companyId, SystemPostingRequest request, CancellationToken ct)
    {
        var (journal, created) = await posting.PostSystemAsync(companyId, request, ct);
        var body = JournalResponse.From(journal);
        return created
            ? CreatedAtAction(nameof(JournalsController.Get), "Journals", new { companyId, journalId = journal.Id }, body)
            : Ok(body);
    }
}
