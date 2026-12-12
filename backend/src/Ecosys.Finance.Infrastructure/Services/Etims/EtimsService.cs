using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ecosys.Finance.Infrastructure.Services.Etims;

public sealed record EtimsSettingsRequest(bool Enabled, string BranchId, string? DeviceSerial);

public sealed record EtimsQueueStatus(int Pending, int NeedsAttention, int Rejected, DateTimeOffset? OldestPendingSince);

/// <summary>
/// The eTIMS outbox. Posting a sales invoice or credit note queues its eTIMS request in the same transaction;
/// <see cref="ProcessDueAsync"/> sends due requests one at a time under a row lock, so two workers never send
/// the same one, and retries transient failures with backoff.
/// </summary>
public sealed class EtimsService(
    FinanceDbContext db,
    CompanyContext companies,
    IEtimsClient client,
    TimeProvider clock,
    ILogger<EtimsService> logger,
    Messaging.Notifier notifier)
{
    public async Task<EtimsSettings> GetSettingsAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.EtimsSettings.SingleOrDefaultAsync(s => s.CompanyId == companyId, ct) ?? EtimsSettings.Create(companyId);
    }

    public async Task<EtimsSettings> UpdateSettingsAsync(Guid companyId, EtimsSettingsRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        if (request.Enabled && company.TaxPin is null)
            throw new DomainException("validation", "Set the company's KRA PIN before enabling eTIMS.");
        var settings = await db.EtimsSettings.SingleOrDefaultAsync(s => s.CompanyId == companyId, ct);
        if (settings is null)
        {
            settings = EtimsSettings.Create(companyId);
            db.EtimsSettings.Add(settings);
        }
        settings.Configure(request.Enabled, request.BranchId, request.DeviceSerial);
        if (request.Enabled && !await db.JobTenants.AnyAsync(j => j.Job == JobTenant.Etims && j.TenantId == company.TenantId, ct))
            db.JobTenants.Add(new JobTenant(JobTenant.Etims, company.TenantId));
        await db.SaveChangesAsync(ct);
        return settings;
    }

    /// <summary>Queues a posted sales document, inside the posting transaction. Does nothing when eTIMS is off.</summary>
    internal async Task QueueAsync(Company company, Party customer, TradeDocument document, TradeDocument? original,
        IReadOnlyDictionary<Guid, TaxCode> taxCodes, int decimals, CancellationToken ct)
    {
        if (document.Ledger != TradeLedger.Receivables) return;
        var settings = await db.EtimsSettings.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == company.Id && s.Enabled, ct);
        if (settings is null) return;

        // The eTIMS counter is per device and gap-free; the row lock holds until the posting commits.
        var number = await db.Database.QuerySingleOrDefaultAsync(
            "UPDATE etims_settings SET next_invoice_number = next_invoice_number + 1 WHERE id = @p0 RETURNING next_invoice_number - 1",
            r => r.GetInt64(0), ct, settings.Id);
        var request = EtimsPayload.Build(company, settings, customer, document, original, taxCodes, number, decimals, clock.GetUtcNow());
        db.EtimsSubmissions.Add(EtimsSubmission.Queue(company.Id, document.Id, number, request.ToJson(), clock.GetUtcNow()));
        document.QueueForEtims(number);
    }

    /// <summary>Called when a document is voided: only a request never sent can be cancelled.</summary>
    internal async Task CancelForVoidAsync(TradeDocument document, CancellationToken ct)
    {
        if (document.EtimsStatus != EtimsStatus.Pending) return;
        var id = await db.Database.QuerySingleOrDefaultAsync(
            "SELECT id FROM etims_submissions WHERE document_id = @p0 FOR UPDATE", r => r.GetGuid(0), ct, document.Id);
        var submission = await db.EtimsSubmissions.SingleAsync(s => s.Id == id, ct);
        submission.Cancel(clock.GetUtcNow());
        document.SetEtimsResult(EtimsStatus.Cancelled);
    }

    public async Task<List<EtimsSubmission>> ListAsync(Guid companyId, EtimsStatus? status, bool needsAttention, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.EtimsSubmissions.AsNoTracking().Where(s => s.CompanyId == companyId);
        if (status is { } st) query = query.Where(s => s.Status == st);
        if (needsAttention)
            query = query.Where(s => s.Status == EtimsStatus.Rejected || (s.Status == EtimsStatus.Pending && s.Attempts >= EtimsSubmission.AlertAfterAttempts));
        return await query.OrderByDescending(s => s.CreatedAt).Take(500).ToListAsync(ct);
    }

    public async Task<EtimsQueueStatus> QueueStatusAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var pending = db.EtimsSubmissions.AsNoTracking().Where(s => s.CompanyId == companyId && s.Status == EtimsStatus.Pending);
        return new EtimsQueueStatus(
            await pending.CountAsync(ct),
            await pending.CountAsync(s => s.Attempts >= EtimsSubmission.AlertAfterAttempts, ct),
            await db.EtimsSubmissions.CountAsync(s => s.CompanyId == companyId && s.Status == EtimsStatus.Rejected, ct),
            await pending.MinAsync(s => (DateTimeOffset?)s.CreatedAt, ct));
    }

    public async Task<EtimsSubmission> RetryNowAsync(Guid companyId, Guid submissionId, CancellationToken ct)
    {
        var submission = await db.EtimsSubmissions.SingleOrDefaultAsync(s => s.Id == submissionId && s.CompanyId == companyId, ct)
            ?? throw new NotFoundException("eTIMS submission", submissionId);
        submission.RetryNow(clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await ProcessAsync(submission.Id, ct);
        db.ChangeTracker.Clear();
        return await db.EtimsSubmissions.AsNoTracking().SingleAsync(s => s.Id == submissionId, ct);
    }

    /// <summary>Sends every due request of the tenant in scope. Returns how many were attempted.</summary>
    public async Task<int> ProcessDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var due = await db.EtimsSubmissions.AsNoTracking()
            .Where(s => s.Status == EtimsStatus.Pending && s.NextAttemptAt <= now)
            .OrderBy(s => s.CreatedAt).Select(s => s.Id).Take(100).ToListAsync(ct);
        foreach (var id in due) await ProcessAsync(id, ct);
        return due.Count;
    }

    private async Task ProcessAsync(Guid submissionId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // SKIP LOCKED: another worker already has it.
        var locked = await db.Database.QuerySingleOrDefaultAsync(
            "SELECT status FROM etims_submissions WHERE id = @p0 FOR UPDATE SKIP LOCKED", r => r.GetString(0), ct, submissionId);
        if (locked != nameof(EtimsStatus.Pending)) return;

        var submission = await db.EtimsSubmissions.SingleAsync(s => s.Id == submissionId, ct);
        var document = await db.TradeDocuments.SingleAsync(d => d.Id == submission.DocumentId, ct);
        var request = EtimsSaleRequest.FromJson(submission.RequestPayload);
        var now = clock.GetUtcNow();

        // A credit or debit note goes only after the invoice it refers to has been signed.
        if (document.OriginalDocumentId is { } originalId
            && await db.TradeDocuments.AnyAsync(d => d.Id == originalId && d.EtimsStatus == EtimsStatus.Pending, ct))
        {
            submission.Defer(TimeSpan.FromMinutes(1), now);
        }
        else
        {
            try
            {
                var result = await client.SubmitSaleAsync(request, ct);
                if (result.Outcome == EtimsOutcome.Duplicate) result = await client.LookupSaleAsync(request, ct);
                switch (result.Outcome)
                {
                    case EtimsOutcome.Signed:
                        submission.RecordSigned(result.ReceiptNumber!, result.Signature!, result.RawResponse, now);
                        document.SetEtimsResult(EtimsStatus.Signed, result.ReceiptNumber, result.Signature);
                        break;
                    case EtimsOutcome.Rejected:
                        submission.RecordRejected(result.Message ?? "Rejected by KRA", result.RawResponse, now);
                        document.SetEtimsResult(EtimsStatus.Rejected);
                        notifier.ToAudience(document.CompanyId, Messaging.Audiences.TaxManagers, "eTIMS", $"eTIMS rejected {document.Number}",
                            result.Message ?? "Rejected by KRA", Trade.TradeDocumentService.Link(document));
                        logger.LogError("eTIMS rejected invoice {Number} ({EtimsNumber}): {Message}", document.Number, submission.InvoiceNumber, result.Message);
                        break;
                    default:
                        submission.RecordFailure($"Unexpected eTIMS outcome {result.Outcome}.", now);
                        break;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                submission.RecordFailure(ex.Message, now);
                var log = submission.NeedsAttention ? LogLevel.Error : LogLevel.Warning;
                logger.Log(log, ex, "eTIMS submission {EtimsNumber} for {Number} failed (attempt {Attempts}); retrying at {Next}.",
                    submission.InvoiceNumber, document.Number, submission.Attempts, submission.NextAttemptAt);
            }
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
