using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Infrastructure.Services.Etims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

public sealed record EtimsSettingsResponse(Guid CompanyId, bool Enabled, string BranchId, string? DeviceSerial, long NextInvoiceNumber)
{
    public static EtimsSettingsResponse From(EtimsSettings s) => new(s.CompanyId, s.Enabled, s.BranchId, s.DeviceSerial, s.NextInvoiceNumber);
}

public sealed record EtimsSubmissionResponse(
    Guid Id, Guid DocumentId, long InvoiceNumber, EtimsStatus Status, int Attempts, DateTimeOffset NextAttemptAt, string? LastError,
    string? ReceiptNumber, string? Signature, bool NeedsAttention, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt)
{
    public static EtimsSubmissionResponse From(EtimsSubmission s) => new(s.Id, s.DocumentId, s.InvoiceNumber, s.Status, s.Attempts,
        s.NextAttemptAt, s.LastError, s.ReceiptNumber, s.Signature, s.NeedsAttention, s.CreatedAt, s.CompletedAt);
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}/etims")]
public sealed class EtimsController(EtimsService etims) : ControllerBase
{
    [HttpGet("settings")]
    [Authorize(Permissions.LedgerView)]
    public async Task<EtimsSettingsResponse> Settings(Guid companyId, CancellationToken ct) =>
        EtimsSettingsResponse.From(await etims.GetSettingsAsync(companyId, ct));

    [HttpPut("settings")]
    [Authorize(Permissions.TaxManage)]
    public async Task<EtimsSettingsResponse> UpdateSettings(Guid companyId, EtimsSettingsRequest request, CancellationToken ct) =>
        EtimsSettingsResponse.From(await etims.UpdateSettingsAsync(companyId, request, ct));

    /// <summary>Queue health: pending requests, those failing repeatedly, and rejections. Alert on NeedsAttention.</summary>
    [HttpGet("status")]
    [Authorize(Permissions.LedgerView)]
    public Task<EtimsQueueStatus> Status(Guid companyId, CancellationToken ct) => etims.QueueStatusAsync(companyId, ct);

    [HttpGet("submissions")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<EtimsSubmissionResponse>> Submissions(Guid companyId, [FromQuery] EtimsStatus? status,
        [FromQuery] bool needsAttention, CancellationToken ct) =>
        (await etims.ListAsync(companyId, status, needsAttention, ct)).Select(EtimsSubmissionResponse.From);

    /// <summary>Sends a pending request now instead of waiting for its next scheduled attempt.</summary>
    [HttpPost("submissions/{submissionId:guid}/retry")]
    [Authorize(Permissions.TaxManage)]
    public async Task<EtimsSubmissionResponse> Retry(Guid companyId, Guid submissionId, CancellationToken ct) =>
        EtimsSubmissionResponse.From(await etims.RetryNowAsync(companyId, submissionId, ct));
}
