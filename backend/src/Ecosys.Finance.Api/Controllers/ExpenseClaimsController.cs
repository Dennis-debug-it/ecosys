using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Domain.Claims;
using Ecosys.Finance.Domain.Documents;
using Ecosys.Finance.Infrastructure.Services.Claims;
using Ecosys.Finance.Infrastructure.Services.Documents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

public sealed record ExpenseClaimResponse(
    Guid Id, string? Number, string ClaimantId, string ClaimantName, string Purpose, ExpenseClaimStatus Status,
    IReadOnlyList<ExpenseClaimLine> Lines, decimal Total, decimal TaxTotal, DateTimeOffset CreatedAt, DateTimeOffset? SubmittedAt,
    string? ManagerApprovedBy, DateTimeOffset? ManagerApprovedAt, string? FinanceApprovedBy, DateTimeOffset? FinanceApprovedAt,
    DateOnly? PostingDate, Guid? JournalEntryId, string? ReturnReason, string? RejectionReason, DateOnly? PaidOn, Guid? PaymentJournalId,
    string? PaymentReference)
{
    public static ExpenseClaimResponse From(ExpenseClaim c) => new(c.Id, c.Number, c.ClaimantId, c.ClaimantName, c.Purpose, c.Status, c.Lines,
        c.Total, c.TaxTotal, c.CreatedAt, c.SubmittedAt, c.ManagerApprovedBy, c.ManagerApprovedAt, c.FinanceApprovedBy, c.FinanceApprovedAt,
        c.PostingDate, c.JournalEntryId, c.ReturnReason, c.RejectionReason, c.PaidOn, c.PaymentJournalId, c.PaymentReference);
}

public sealed record ExpenseClaimSettingsResponse(Guid? PayableAccountId, decimal? ReceiptRequiredAbove);

/// <summary>
/// Staff expense claims: the claimant records receipts and submits; a manager approves; finance reviews, posts and
/// reimburses. Claimants see only their own claims.
/// </summary>
[RequiresEdition(Edition.Professional)]
[ApiController]
[Route("api/v1/companies/{companyId:guid}/expense-claims")]
public sealed class ExpenseClaimsController(ExpenseClaimService service, AttachmentService attachments) : ControllerBase
{
    private ClaimAccess Access => new(Permissions.Has(User, Permissions.ClaimsApprove) || Permissions.Has(User, Permissions.ClaimsFinance)
                                      || Permissions.Has(User, Permissions.LedgerView));

    [HttpGet]
    [Authorize]
    public async Task<IEnumerable<ExpenseClaimResponse>> List(Guid companyId, CancellationToken ct, [FromQuery] ExpenseClaimStatus? status = null,
        [FromQuery] bool mine = false)
    {
        EnsureAnyClaimPermission();
        return (await service.ListAsync(companyId, Access, status, mine, ct)).Select(ExpenseClaimResponse.From);
    }

    [HttpGet("{id:guid}")]
    [Authorize]
    public async Task<ExpenseClaimResponse> Get(Guid companyId, Guid id, CancellationToken ct)
    {
        EnsureAnyClaimPermission();
        return ExpenseClaimResponse.From(await service.GetAsync(companyId, id, Access, ct));
    }

    [HttpPost]
    [Authorize(Permissions.ClaimsSubmit)]
    public async Task<ActionResult<ExpenseClaimResponse>> Create(Guid companyId, ExpenseClaimRequest request, CancellationToken ct)
    {
        var claim = await service.CreateAsync(companyId, request, ct);
        return CreatedAtAction(nameof(Get), new { companyId, id = claim.Id }, ExpenseClaimResponse.From(claim));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Permissions.ClaimsSubmit)]
    public async Task<ExpenseClaimResponse> Update(Guid companyId, Guid id, ExpenseClaimRequest request, CancellationToken ct) =>
        ExpenseClaimResponse.From(await service.UpdateAsync(companyId, id, request, ct));

    [HttpDelete("{id:guid}")]
    [Authorize(Permissions.ClaimsSubmit)]
    public async Task<IActionResult> Delete(Guid companyId, Guid id, CancellationToken ct)
    {
        await service.DeleteAsync(companyId, id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/submit")]
    [Authorize(Permissions.ClaimsSubmit)]
    public async Task<ExpenseClaimResponse> Submit(Guid companyId, Guid id, CancellationToken ct) =>
        ExpenseClaimResponse.From(await service.SubmitAsync(companyId, id, ct));

    [HttpPost("{id:guid}/approve")]
    [Authorize(Permissions.ClaimsApprove)]
    public async Task<ExpenseClaimResponse> Approve(Guid companyId, Guid id, CancellationToken ct) =>
        ExpenseClaimResponse.From(await service.ApproveAsManagerAsync(companyId, id, ct));

    [HttpPost("{id:guid}/finance-approve")]
    [Authorize(Permissions.ClaimsFinance)]
    public async Task<ExpenseClaimResponse> FinanceApprove(Guid companyId, Guid id, ClaimFinanceApproveRequest request, CancellationToken ct) =>
        ExpenseClaimResponse.From(await service.ApproveAsFinanceAsync(companyId, id, request, ct));

    [HttpPost("{id:guid}/return")]
    [Authorize]
    public async Task<ExpenseClaimResponse> Return(Guid companyId, Guid id, ClaimReasonRequest request, CancellationToken ct)
    {
        EnsureReviewer();
        return ExpenseClaimResponse.From(await service.ReturnAsync(companyId, id, request.Reason, ct));
    }

    [HttpPost("{id:guid}/reject")]
    [Authorize]
    public async Task<ExpenseClaimResponse> Reject(Guid companyId, Guid id, ClaimReasonRequest request, CancellationToken ct)
    {
        EnsureReviewer();
        return ExpenseClaimResponse.From(await service.RejectAsync(companyId, id, request.Reason, ct));
    }

    [HttpPost("{id:guid}/pay")]
    [Authorize(Permissions.ClaimsFinance)]
    public async Task<ExpenseClaimResponse> Pay(Guid companyId, Guid id, ClaimPaymentRequest request, CancellationToken ct) =>
        ExpenseClaimResponse.From(await service.PayAsync(companyId, id, request, ct));

    [HttpGet("{id:guid}/receipts")]
    [Authorize]
    public async Task<IEnumerable<AttachmentResponse>> Receipts(Guid companyId, Guid id, CancellationToken ct)
    {
        EnsureAnyClaimPermission();
        await service.GetAsync(companyId, id, Access, ct);
        return (await attachments.ListAsync(companyId, AttachmentTargets.ExpenseClaim, id, false, ct)).Select(AttachmentResponse.From);
    }

    /// <summary>Adds a receipt (photo or PDF) to the claimant's own draft.</summary>
    [HttpPost("{id:guid}/receipts")]
    [Authorize(Permissions.ClaimsSubmit)]
    [RequestSizeLimit(Attachment.MaxBytes + 64 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = Attachment.MaxBytes + 64 * 1024)]
    public async Task<ActionResult<AttachmentResponse>> AddReceipt(Guid companyId, Guid id, IFormFile file, CancellationToken ct)
    {
        var claim = await service.GetAsync(companyId, id, new ClaimAccess(false), ct);
        claim.EnsureDraft();
        if (file.Length > Attachment.MaxBytes)
            return Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Files may be at most 10 MB.", type: "file_too_large");
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        var attachment = await attachments.UploadAsync(companyId, AttachmentTargets.ExpenseClaim, id, file.FileName, buffer.ToArray(), ct);
        return StatusCode(StatusCodes.Status201Created, AttachmentResponse.From(attachment));
    }

    [HttpGet("{id:guid}/receipts/{attachmentId:guid}")]
    [Authorize]
    public async Task<IActionResult> Receipt(Guid companyId, Guid id, Guid attachmentId, CancellationToken ct, [FromQuery] bool inline = false)
    {
        EnsureAnyClaimPermission();
        await service.GetAsync(companyId, id, Access, ct);
        var (attachment, content) = await attachments.DownloadAsync(companyId, attachmentId, ct);
        if (attachment.EntityType != AttachmentTargets.ExpenseClaim || attachment.EntityId != id)
            throw new Domain.Common.NotFoundException("Receipt", attachmentId);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        Response.Headers.CacheControl = "private, no-store";
        var viewable = attachment.ContentType == "application/pdf" || attachment.ContentType.StartsWith("image/", StringComparison.Ordinal);
        if (inline && viewable)
        {
            Response.Headers.ContentDisposition = new System.Net.Mime.ContentDisposition { Inline = true, FileName = attachment.FileName }.ToString();
            return File(content, attachment.ContentType);
        }
        return File(content, attachment.ContentType, attachment.FileName);
    }

    [HttpGet("settings")]
    [Authorize]
    public async Task<ExpenseClaimSettingsResponse> Settings(Guid companyId, CancellationToken ct)
    {
        EnsureAnyClaimPermission();
        var s = await service.SettingsAsync(companyId, ct);
        return new ExpenseClaimSettingsResponse(s.PayableAccountId, s.ReceiptRequiredAbove);
    }

    [HttpPut("settings")]
    [Authorize(Permissions.ClaimsFinance)]
    public async Task<ExpenseClaimSettingsResponse> UpdateSettings(Guid companyId, ExpenseClaimSettingsRequest request, CancellationToken ct)
    {
        var s = await service.UpdateSettingsAsync(companyId, request, ct);
        return new ExpenseClaimSettingsResponse(s.PayableAccountId, s.ReceiptRequiredAbove);
    }

    private void EnsureAnyClaimPermission()
    {
        if (!Permissions.Has(User, Permissions.ClaimsSubmit) && !Access.SeesAll) throw new UnauthorizedAccessException();
    }

    private void EnsureReviewer()
    {
        if (!Permissions.Has(User, Permissions.ClaimsApprove) && !Permissions.Has(User, Permissions.ClaimsFinance)) throw new UnauthorizedAccessException();
    }
}
