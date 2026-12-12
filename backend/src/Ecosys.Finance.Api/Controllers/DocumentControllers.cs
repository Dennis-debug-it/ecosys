using Microsoft.AspNetCore.RateLimiting;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Domain.Documents;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Exports;
using Ecosys.Finance.Infrastructure.Services.Documents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

/// <summary>Financial reports as PDF (A4, print-ready) or Excel (typed numbers and dates).</summary>
[ApiController]
[Route("api/v1/companies/{companyId:guid}/exports")]
[EnableRateLimiting(RateLimits.Heavy)]
public sealed class ExportsController(ReportExporter exporter) : ControllerBase
{
    /// <summary>
    /// report: trial-balance, profit-and-loss, balance-sheet, cash-flow, ageing, vat-return, withholdings or account-ledger.
    /// format: pdf or xlsx.
    /// </summary>
    [HttpGet("{report}.{format}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IActionResult> Export(Guid companyId, string report, string format, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] DateOnly? asOf, [FromQuery] TradeLedger? ledger, [FromQuery] Guid? accountId, CancellationToken ct)
    {
        var file = await exporter.ExportAsync(companyId, report, format, new ExportRequest(from, to, asOf, ledger, accountId), ct);
        return File(file.Content, file.ContentType, file.FileName);
    }
}

public sealed record AttachmentResponse(
    Guid Id, string EntityType, Guid EntityId, string FileName, string ContentType, long Size, string Sha256,
    string UploadedBy, DateTimeOffset UploadedAt, string? RemovedBy, DateTimeOffset? RemovedAt, string? RemovalReason, DateTimeOffset? PurgedAt)
{
    public static AttachmentResponse From(Attachment a) => new(a.Id, a.EntityType, a.EntityId, a.FileName, a.ContentType, a.Size, a.Sha256,
        a.UploadedBy, a.UploadedAt, a.RemovedBy, a.RemovedAt, a.RemovalReason, a.PurgedAt);
}

public sealed record RemoveAttachmentRequest(string Reason);

/// <summary>
/// Supporting documents on journals, invoices and bills, receipts and payments, cashbook entries, parties and
/// reconciliations. Uploads are checked by content, not by name; downloads are never rendered by the browser as HTML.
/// </summary>
[ApiController]
[Route("api/v1/companies/{companyId:guid}/attachments")]
public sealed class AttachmentsController(AttachmentService attachments) : ControllerBase
{
    private const long UploadLimit = Attachment.MaxBytes + 64 * 1024;

    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<AttachmentResponse>> List(Guid companyId, [FromQuery] string entityType, [FromQuery] Guid entityId,
        [FromQuery] bool includeRemoved, CancellationToken ct) =>
        (await attachments.ListAsync(companyId, entityType, entityId, includeRemoved, ct)).Select(AttachmentResponse.From);

    /// <summary>Multipart form: entityType, entityId and file.</summary>
    [HttpPost]
    [Authorize(Permissions.AttachmentsManage)]
    [RequestSizeLimit(UploadLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = UploadLimit)]
    public async Task<ActionResult<AttachmentResponse>> Upload(Guid companyId, [FromForm] string entityType, [FromForm] Guid entityId,
        IFormFile file, CancellationToken ct)
    {
        if (file.Length > Attachment.MaxBytes)
            return Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Files may be at most 10 MB.", type: "file_too_large");
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        var attachment = await attachments.UploadAsync(companyId, entityType, entityId, file.FileName, buffer.ToArray(), ct);
        return StatusCode(StatusCodes.Status201Created, AttachmentResponse.From(attachment));
    }

    /// <summary>The file. PDFs and images open in the browser with inline=true; everything else downloads.</summary>
    [HttpGet("{attachmentId:guid}/content")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IActionResult> Content(Guid companyId, Guid attachmentId, [FromQuery] bool inline, CancellationToken ct)
    {
        var (attachment, content) = await attachments.DownloadAsync(companyId, attachmentId, ct);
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

    [HttpPost("{attachmentId:guid}/remove")]
    [Authorize(Permissions.AttachmentsManage)]
    public async Task<AttachmentResponse> Remove(Guid companyId, Guid attachmentId, RemoveAttachmentRequest request, CancellationToken ct) =>
        AttachmentResponse.From(await attachments.RemoveAsync(companyId, attachmentId, request.Reason, ct));
}
