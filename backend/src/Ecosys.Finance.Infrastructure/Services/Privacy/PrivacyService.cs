using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Messaging;
using Ecosys.Finance.Domain.Privacy;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ecosys.Finance.Infrastructure.Services.Privacy;

public sealed class PrivacyOptions
{
    public const string Section = "Privacy";

    /// <summary>
    /// Years to keep a party's records after the end of the financial year of its last transaction. The Tax Procedures Act 2015
    /// asks for five years after the reporting period; seven gives room for late assessments and audits. Confirm with a tax adviser.
    /// </summary>
    public int RetentionYears { get; set; } = 7;

    /// <summary>
    /// Days a removed attachment's file is kept after removal even when past retention, so a mistaken removal can be noticed
    /// in the audit trail and the file recovered from a backup.
    /// </summary>
    public int AttachmentPurgeGraceDays { get; set; } = 90;
}

public enum ErasureMode
{
    /// <summary>Email, phone and address, and the emails sent to the party. Allowed at any time.</summary>
    ContactDetails,

    /// <summary>Everything that identifies the party. Only after the retention period, and only with nothing outstanding.</summary>
    Full,
}

public sealed record ErasureRequest(ErasureMode Mode, string Reason);

public sealed record RetentionStatus(DateOnly? LastActivity, DateOnly? RetainUntil, bool CanAnonymise, string Explanation, DateTimeOffset? AnonymisedAt);

public sealed record ErasureResult(ErasureMode Mode, int Emails, int MpesaPayments, int BankDetailChanges, int IntegrationEvents, int EtimsSubmissions,
    int AuditEntries, Guid RequestId);

public sealed record ErasureCandidate(Guid PartyId, TradeLedger Ledger, string Code, string Name, DateOnly? LastActivity, DateOnly? RetainUntil);

public sealed record AuditRecord(DateTimeOffset OccurredAt, string EntityType, string EntityId, string Action, string UserId, string? Changes);

public sealed record PartyExport(
    DateTimeOffset GeneratedAt,
    string GeneratedBy,
    string Controller,
    object Party,
    RetentionStatus Retention,
    List<object> Documents,
    List<object> Payments,
    List<object> Emails,
    List<object> MpesaPayments,
    List<object> BankDetailChanges,
    List<object> IntegrationEvents,
    List<AuditRecord> History);

public sealed record UserExport(
    DateTimeOffset GeneratedAt,
    string GeneratedBy,
    string Controller,
    string UserId,
    List<object> ExpenseClaims,
    List<object> VarianceComments,
    List<object> EmailsQueued,
    List<AuditRecord> Actions,
    bool ActionsTruncated);

/// <summary>
/// Data subject rights under the Data Protection Act 2019: a copy of what is held (access), erasure of contact details at any
/// time, and anonymisation once the tax retention period is over. Ledger amounts are never touched; only what identifies a person.
/// Every action is entered in the privacy register.
/// </summary>
public sealed class PrivacyService(
    FinanceDbContext db,
    CompanyContext companies,
    PostingEngine posting,
    ICurrentUser user,
    TimeProvider clock,
    IOptions<PrivacyOptions> options,
    ILogger<PrivacyService> logger)
{
    public const int MaxUserActions = 5_000;

    private static readonly string[] ContactFields = [nameof(Party.Email), nameof(Party.Phone), nameof(Party.Address)];

    private static readonly string[] IdentityFields =
    [
        nameof(Party.Code), nameof(Party.Name), nameof(Party.TaxPin), nameof(Party.BankName), nameof(Party.BankAccountName),
        nameof(Party.BankAccountNumber), nameof(Party.BankBranchCode), nameof(Party.ExternalId),
    ];

    private static readonly string[] EmailFields = [nameof(EmailMessage.To), nameof(EmailMessage.Subject), nameof(EmailMessage.Body), nameof(EmailMessage.Attachments)];

    public async Task<RetentionStatus> RetentionAsync(Guid companyId, Guid partyId, CancellationToken ct)
    {
        var party = await FindAsync(companyId, partyId, ct);
        return await RetentionAsync(party, ct);
    }

    public async Task<PartyExport> ExportPartyAsync(Guid companyId, Guid partyId, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var party = await FindAsync(companyId, partyId, ct);
        var retention = await RetentionAsync(party, ct);

        var documents = await db.TradeDocuments.AsNoTracking().Where(d => d.CompanyId == companyId && d.PartyId == partyId)
            .OrderBy(d => d.Date)
            .Select(d => (object)new { d.Kind, d.Number, d.Date, d.DueDate, d.Reference, d.Description, d.CurrencyCode, d.Total, Outstanding = d.Status == Domain.Trade.DocumentStatus.Posted ? d.Total - d.AllocatedAmount : 0m, d.Status })
            .ToListAsync(ct);
        var payments = await db.Settlements.AsNoTracking().Where(s => s.CompanyId == companyId && s.PartyId == partyId)
            .OrderBy(s => s.Date)
            .Select(s => (object)new { s.Number, s.Date, s.Method, s.Reference, s.CurrencyCode, s.CashAmount, s.WithholdingAmount, s.Status })
            .ToListAsync(ct);
        var emails = await EmailsAsync(companyId, party, ct);
        var mpesa = await db.MpesaTransactions.AsNoTracking().Where(m => m.CompanyId == companyId && m.CustomerId == partyId)
            .OrderBy(m => m.TransTime)
            .Select(m => (object)new { m.TransId, m.TransTime, m.Amount, m.BillRefNumber, m.Msisdn, m.PayerName, m.Status })
            .ToListAsync(ct);
        var bankChanges = await db.BankDetailChanges.AsNoTracking().Where(c => c.CompanyId == companyId && c.PartyId == partyId)
            .OrderBy(c => c.RequestedAt)
            .Select(c => (object)new { c.BankName, c.BankAccountName, c.BankAccountNumber, c.BankBranchCode, c.RequestedBy, c.RequestedAt, c.ApprovedBy, c.ApprovedAt })
            .ToListAsync(ct);
        var events = await db.IntegrationEvents.AsNoTracking().Where(e => e.CompanyId == companyId && e.TargetId == partyId)
            .OrderBy(e => e.ReceivedAt)
            .Select(e => (object)new { e.Source, e.EventType, e.EventId, e.ReceivedAt, e.Payload })
            .ToListAsync(ct);
        var history = await db.AuditEntries.AsNoTracking().Where(a => a.EntityType == nameof(Party) && a.EntityId == partyId.ToString())
            .OrderBy(a => a.OccurredAt)
            .Select(a => new AuditRecord(a.OccurredAt, a.EntityType, a.EntityId, a.Action, a.UserId, a.Changes))
            .ToListAsync(ct);

        var export = new PartyExport(clock.GetUtcNow(), user.UserId, $"{company.Name} ({company.Code})",
            new
            {
                party.Id, party.Ledger, party.Code, party.Name, party.TaxPin, party.Email, party.Phone, party.Address, party.CurrencyCode,
                party.PaymentTermsDays, party.CreditLimit, party.BankName, party.BankAccountName, party.BankAccountNumber, party.BankBranchCode,
                party.ExternalSystem, party.ExternalId, party.IsActive, party.AnonymisedAt,
            },
            retention, documents, payments,
            emails.Select(e => (object)new { e.To, e.Subject, e.Category, e.Status, e.CreatedAt, e.SentAt }).ToList(),
            mpesa, bankChanges, events, history);

        await RecordAsync(companyId, PrivacySubject.Party, partyId.ToString(), PrivacyAction.Export, null,
            Counts((documents.Count, "document", "documents"), (payments.Count, "payment", "payments"), (emails.Count, "email", "emails"),
                (mpesa.Count, "M-Pesa payment", "M-Pesa payments"), (history.Count, "history entry", "history entries")), ct);
        return export;
    }

    /// <summary>
    /// What is held about a person who uses the system: their expense claims, comments, emails they queued and what they did.
    /// Their user id is also on the records they prepared or approved; those are kept, as the audit trail of the books.
    /// </summary>
    public async Task<UserExport> ExportUserAsync(Guid companyId, string userId, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        userId = Required(userId, "User", 100);
        var claims = await db.ExpenseClaims.AsNoTracking().Where(c => c.CompanyId == companyId && c.ClaimantId == userId)
            .OrderBy(c => c.CreatedAt)
            .Select(c => (object)new { c.Number, c.ClaimantName, c.Purpose, c.Status, c.Total, c.TaxTotal, c.CreatedAt, c.SubmittedAt, c.Lines })
            .ToListAsync(ct);
        var comments = await db.VarianceComments.AsNoTracking().Where(c => c.CompanyId == companyId && c.Author == userId)
            .OrderBy(c => c.CreatedAt)
            .Select(c => (object)new { c.AccountId, c.From, c.To, c.Text, c.FollowUpBy, c.CreatedAt, c.UpdatedAt })
            .ToListAsync(ct);
        var emails = await db.EmailMessages.AsNoTracking().Where(e => e.CompanyId == companyId && e.CreatedBy == userId)
            .OrderBy(e => e.CreatedAt)
            .Select(e => (object)new { e.To, e.Subject, e.Category, e.Status, e.CreatedAt })
            .ToListAsync(ct);
        var actions = await db.AuditEntries.AsNoTracking().Where(a => a.UserId == userId)
            .OrderByDescending(a => a.OccurredAt).Take(MaxUserActions + 1)
            .Select(a => new AuditRecord(a.OccurredAt, a.EntityType, a.EntityId, a.Action, a.UserId, null))
            .ToListAsync(ct);
        var truncated = actions.Count > MaxUserActions;
        if (truncated) actions.RemoveAt(actions.Count - 1);

        await RecordAsync(companyId, PrivacySubject.User, userId, PrivacyAction.Export, null,
            Counts((claims.Count, "expense claim", "expense claims"), (comments.Count, "comment", "comments"), (emails.Count, "email", "emails"),
                (actions.Count, "action", "actions")), ct);
        return new UserExport(clock.GetUtcNow(), user.UserId, $"{company.Name} ({company.Code})", userId, claims, comments, emails, actions, truncated);
    }

    public async Task<ErasureResult> EraseAsync(Guid companyId, Guid partyId, ErasureRequest request, CancellationToken ct)
    {
        var reason = Required(request.Reason, "Reason", 500);
        var result = default(ErasureResult);
        await posting.ExecuteInTransactionAsync(async () =>
        {
            var party = await db.Parties.SingleOrDefaultAsync(p => p.Id == partyId && p.CompanyId == companyId, ct)
                ?? throw new NotFoundException("Party", partyId);
            var now = clock.GetUtcNow();
            if (party.AnonymisedAt is not null)
                throw new DomainException("already_anonymised", "This party has already been anonymised.");

            if (request.Mode == ErasureMode.Full)
            {
                var retention = await RetentionAsync(party, ct);
                if (!retention.CanAnonymise)
                    throw new DomainException("retention_period", retention.Explanation);
                if (await HasOpenItemsAsync(party, ct))
                    throw new DomainException("open_items", $"{party.Code} still has open documents or unallocated payments. Settle or write them off first.");
            }

            // Emails are correspondence, not the tax record: they go in both modes. Matched on the address or on the party's documents.
            var emails = await EmailsAsync(companyId, party, ct, tracked: true);
            foreach (var email in emails) email.Redact();

            var auditCount = 0;
            int mpesaCount = 0, bankCount = 0, eventCount = 0, etimsCount = 0;
            if (request.Mode == ErasureMode.ContactDetails)
            {
                party.ClearContactDetails();
            }
            else
            {
                party.Anonymise(now);
                var mpesa = await db.MpesaTransactions.Where(m => m.CompanyId == companyId && m.CustomerId == partyId).ToListAsync(ct);
                foreach (var m in mpesa) m.Redact();
                var changes = await db.BankDetailChanges.Where(c => c.CompanyId == companyId && c.PartyId == partyId).ToListAsync(ct);
                foreach (var c in changes) c.Redact();
                var events = await db.IntegrationEvents.Where(e => e.CompanyId == companyId && e.TargetId == partyId).ToListAsync(ct);
                foreach (var e in events) e.RedactPayload();
                var documentIds = db.TradeDocuments.Where(d => d.CompanyId == companyId && d.PartyId == partyId).Select(d => d.Id);
                var etims = await db.EtimsSubmissions.Where(s => s.CompanyId == companyId && documentIds.Contains(s.DocumentId)).ToListAsync(ct);
                foreach (var s in etims) s.Redact();
                (mpesaCount, bankCount, eventCount, etimsCount) = (mpesa.Count, changes.Count, events.Count, etims.Count);

                await db.SaveChangesAsync(ct);
                auditCount += await RedactAuditAsync(nameof(Domain.Banking.MpesaTransaction), mpesa.Select(m => m.Id),
                    [nameof(Domain.Banking.MpesaTransaction.Msisdn), nameof(Domain.Banking.MpesaTransaction.PayerName), nameof(Domain.Banking.MpesaTransaction.RawPayload)], ct);
                auditCount += await RedactAuditAsync(nameof(BankDetailChange), changes.Select(c => c.Id),
                    [nameof(BankDetailChange.BankName), nameof(BankDetailChange.BankAccountName), nameof(BankDetailChange.BankAccountNumber), nameof(BankDetailChange.BankBranchCode)], ct);
                auditCount += await RedactAuditAsync(nameof(Domain.Integration.IntegrationEvent), events.Select(e => e.Id),
                    [nameof(Domain.Integration.IntegrationEvent.Payload)], ct);
                auditCount += await RedactAuditAsync(nameof(Domain.Tax.EtimsSubmission), etims.Select(s => s.Id),
                    [nameof(Domain.Tax.EtimsSubmission.RequestPayload), nameof(Domain.Tax.EtimsSubmission.ResponsePayload)], ct);
            }

            // Save first so the audit entries written for this change exist, then erase the old values from the whole trail.
            await db.SaveChangesAsync(ct);
            auditCount += await RedactAuditAsync(nameof(Party), [party.Id],
                request.Mode == ErasureMode.Full ? [.. ContactFields, .. IdentityFields] : ContactFields, ct);
            auditCount += await RedactAuditAsync(nameof(EmailMessage), emails.Select(e => e.Id), EmailFields, ct);

            var action = request.Mode == ErasureMode.Full ? PrivacyAction.Anonymisation : PrivacyAction.ContactErasure;
            var entry = await RecordAsync(companyId, PrivacySubject.Party, partyId.ToString(), action, reason,
                Counts((emails.Count, "email", "emails"), (mpesaCount, "M-Pesa payment", "M-Pesa payments"),
                    (bankCount, "bank detail change", "bank detail changes"), (eventCount, "integration event", "integration events"),
                    (etimsCount, "eTIMS submission", "eTIMS submissions"), (auditCount, "history entry", "history entries")), ct);
            result = new ErasureResult(request.Mode, emails.Count, mpesaCount, bankCount, eventCount, etimsCount, auditCount, entry.Id);
            logger.LogInformation("Privacy {Action} of party {PartyId} in company {CompanyId}: {AuditEntries} history entries redacted",
                action, partyId, companyId, auditCount);
        }, ct);
        return result!;
    }

    /// <summary>Inactive parties whose records are past the retention period and have nothing outstanding: ready to anonymise.</summary>
    public async Task<List<ErasureCandidate>> CandidatesAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var parties = await db.Parties.AsNoTracking().Where(p => p.CompanyId == companyId && !p.IsActive && p.AnonymisedAt == null).ToListAsync(ct);
        var result = new List<ErasureCandidate>();
        foreach (var party in parties)
        {
            var retention = await RetentionAsync(party, ct);
            if (retention.CanAnonymise && !await HasOpenItemsAsync(party, ct))
                result.Add(new ErasureCandidate(party.Id, party.Ledger, party.Code, party.Name, retention.LastActivity, retention.RetainUntil));
        }
        return [.. result.OrderBy(c => c.LastActivity)];
    }

    public async Task<List<PrivacyRequest>> RegisterAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.PrivacyRequests.AsNoTracking().Where(r => r.CompanyId == companyId).OrderByDescending(r => r.PerformedAt).Take(1000).ToListAsync(ct);
    }

    private async Task<RetentionStatus> RetentionAsync(Party party, CancellationToken ct)
    {
        if (party.AnonymisedAt is not null)
            return new RetentionStatus(null, null, false, "Already anonymised.", party.AnonymisedAt);

        var documents = await db.TradeDocuments.Where(d => d.CompanyId == party.CompanyId && d.PartyId == party.Id).MaxAsync(d => (DateOnly?)d.Date, ct);
        var payments = await db.Settlements.Where(s => s.CompanyId == party.CompanyId && s.PartyId == party.Id).MaxAsync(s => (DateOnly?)s.Date, ct);
        var mpesa = await db.MpesaTransactions.Where(m => m.CompanyId == party.CompanyId && m.CustomerId == party.Id).MaxAsync(m => (DateTimeOffset?)m.TransTime, ct);
        var last = new[] { documents, payments, mpesa is { } t ? DateOnly.FromDateTime(t.UtcDateTime) : null }.Max();
        if (last is null)
            return new RetentionStatus(null, null, true, "No transactions: nothing has to be kept.", null);

        // The retention period runs from the end of the financial year of the last transaction.
        var yearEnd = await db.FiscalYears.AsNoTracking()
            .Where(y => y.CompanyId == party.CompanyId && y.StartDate <= last && y.EndDate >= last)
            .Select(y => (DateOnly?)y.EndDate).SingleOrDefaultAsync(ct) ?? new DateOnly(last.Value.Year, 12, 31);
        var until = yearEnd.AddYears(options.Value.RetentionYears);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return today > until
            ? new RetentionStatus(last, until, true, $"Records were kept until {until:d MMM yyyy}; the retention period is over.", null)
            : new RetentionStatus(last, until, false,
                $"The last transaction was on {last:d MMM yyyy}, so records must be kept until {until:d MMM yyyy} ({options.Value.RetentionYears} years " +
                "after that financial year). Contact details can be erased now.", null);
    }

    private async Task<bool> HasOpenItemsAsync(Party party, CancellationToken ct) =>
        await db.TradeDocuments.AnyAsync(d => d.PartyId == party.Id && d.Status == Domain.Trade.DocumentStatus.Posted && d.Total != d.AllocatedAmount, ct)
        || await db.Settlements.AnyAsync(s => s.PartyId == party.Id && s.Status == Domain.Trade.DocumentStatus.Posted && s.CashAmount + s.WithholdingAmount != s.AllocatedAmount, ct)
        || await db.TradeDocuments.AnyAsync(d => d.PartyId == party.Id && (d.Status == Domain.Trade.DocumentStatus.Draft || d.Status == Domain.Trade.DocumentStatus.Submitted), ct);

    private async Task<List<EmailMessage>> EmailsAsync(Guid companyId, Party party, CancellationToken ct, bool tracked = false)
    {
        var documentIds = db.TradeDocuments.Where(d => d.CompanyId == companyId && d.PartyId == party.Id).Select(d => d.Id);
        var query = db.EmailMessages.Where(e => e.CompanyId == companyId && e.To != EmailMessage.Erased
            && ((e.RelatedId != null && (e.RelatedId == party.Id || documentIds.Contains(e.RelatedId.Value)))
                || (party.Email != null && e.To.ToLower() == party.Email.ToLower())));
        if (!tracked) query = query.AsNoTracking();
        return await query.OrderBy(e => e.CreatedAt).ToListAsync(ct);
    }

    /// <summary>
    /// Replaces the old and new values of the given fields with "[erased]" in the audit trail. The audit table is append-only;
    /// the database lets this one change through, and only when every value it changes becomes "[erased]".
    /// </summary>
    private async Task<int> RedactAuditAsync(string entityType, IEnumerable<Guid> ids, string[] fields, CancellationToken ct)
    {
        var keys = ids.Select(i => i.ToString()).ToArray();
        if (keys.Length == 0) return 0;
        return await db.Database.SqlQueryRaw<int>("SELECT finance_redact_audit({0}, {1}, {2}) AS \"Value\"", entityType, keys, fields).SingleAsync(ct);
    }

    private async Task<PrivacyRequest> RecordAsync(Guid companyId, PrivacySubject subject, string subjectRef, PrivacyAction action, string? reason,
        string summary, CancellationToken ct)
    {
        var entry = PrivacyRequest.Record(companyId, subject, subjectRef, action, reason, summary, user.UserId, clock.GetUtcNow());
        db.PrivacyRequests.Add(entry);
        await db.SaveChangesAsync(ct);
        return entry;
    }

    /// <summary>"1 email, 3 history entries." Only what there was; "Nothing held." when there was nothing.</summary>
    internal static string Counts(params (int Count, string One, string Many)[] items)
    {
        var parts = items.Where(i => i.Count > 0).Select(i => $"{i.Count} {(i.Count == 1 ? i.One : i.Many)}").ToList();
        return parts.Count == 0 ? "Nothing held." : string.Join(", ", parts) + ".";
    }

    private static string Required(string? value, string field, int max) =>
        string.IsNullOrWhiteSpace(value) ? throw new DomainException("validation", $"{field} is required.")
        : value.Trim().Length > max ? throw new DomainException("validation", $"{field} must be at most {max} characters.")
        : value.Trim();

    private async Task<Party> FindAsync(Guid companyId, Guid partyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.Parties.AsNoTracking().SingleOrDefaultAsync(p => p.Id == partyId && p.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Party", partyId);
    }
}
