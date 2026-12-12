using Ecosys.Finance.Domain.Claims;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Documents;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Claims;

/// <summary>Amount is the receipt total including VAT; with a VAT code the VAT is worked out from it.</summary>
public sealed record ExpenseClaimLineRequest(
    DateOnly Date,
    Guid AccountId,
    string Description,
    decimal Amount,
    Guid? TaxCodeId = null,
    string? Merchant = null,
    string? SupplierPin = null,
    string? EtimsInvoiceNumber = null,
    Guid? BranchId = null,
    Guid? CostCentreId = null,
    Guid? DepartmentId = null,
    Guid? ProjectId = null);

public sealed record ExpenseClaimRequest(string Purpose, IReadOnlyList<ExpenseClaimLineRequest> Lines, string? ClaimantName = null);

public sealed record ExpenseClaimSettingsRequest(Guid PayableAccountId, decimal? ReceiptRequiredAbove);

public sealed record ClaimReasonRequest(string Reason);

public sealed record ClaimFinanceApproveRequest(DateOnly? PostingDate = null);

public sealed record ClaimPaymentRequest(Guid BankAccountId, DateOnly Date, string? Reference = null);

/// <summary>Who may see and act on claims: claimants see their own; approvers and finance see all.</summary>
public sealed record ClaimAccess(bool SeesAll);

public sealed class ExpenseClaimService(
    FinanceDbContext db,
    CompanyContext companies,
    PostingEngine posting,
    DocumentNumbering numbering,
    ICurrentUser user,
    TimeProvider clock,
    Messaging.Notifier notifier)
{
    public const string SourceSystem = "EXP";
    public const string NumberSeries = "EXP";
    public const string ClaimsPayableCode = "2310";

    public async Task<ExpenseClaimSettings> SettingsAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.ExpenseClaimSettings.SingleOrDefaultAsync(s => s.CompanyId == companyId, ct)
            ?? ExpenseClaimSettings.Create(companyId, await db.Accounts.Where(a => a.CompanyId == companyId && a.Code == ClaimsPayableCode).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct));
    }

    public async Task<ExpenseClaimSettings> UpdateSettingsAsync(Guid companyId, ExpenseClaimSettingsRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == request.PayableAccountId && a.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Account", request.PayableAccountId);
        if (account.Type != AccountType.Liability || !account.IsPostable || account.IsControlAccount)
            throw new DomainException("validation", "Claims payable must be a postable liability account that is not a control account.");
        var settings = await db.ExpenseClaimSettings.SingleOrDefaultAsync(s => s.CompanyId == companyId, ct);
        if (settings is null)
        {
            settings = ExpenseClaimSettings.Create(companyId, null);
            db.ExpenseClaimSettings.Add(settings);
        }
        settings.Configure(request.PayableAccountId, request.ReceiptRequiredAbove);
        await db.SaveChangesAsync(ct);
        return settings;
    }

    public async Task<List<ExpenseClaim>> ListAsync(Guid companyId, ClaimAccess access, ExpenseClaimStatus? status, bool mine, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.ExpenseClaims.AsNoTracking().Where(c => c.CompanyId == companyId);
        if (!access.SeesAll || mine) query = query.Where(c => c.ClaimantId == user.UserId);
        if (status is { } s) query = query.Where(c => c.Status == s);
        return await query.OrderByDescending(c => c.CreatedAt).Take(500).ToListAsync(ct);
    }

    public async Task<ExpenseClaim> GetAsync(Guid companyId, Guid id, ClaimAccess access, CancellationToken ct)
    {
        var claim = await db.ExpenseClaims.SingleOrDefaultAsync(c => c.Id == id && c.CompanyId == companyId, ct);
        // Someone else's claim reads as not found, so ids cannot be probed.
        if (claim is null || (!access.SeesAll && !IsClaimant(claim))) throw new NotFoundException("Expense claim", id);
        return claim;
    }

    public async Task<ExpenseClaim> CreateAsync(Guid companyId, ExpenseClaimRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var claim = ExpenseClaim.Create(companyId, user.UserId, request.ClaimantName ?? user.UserId, request.Purpose, clock.GetUtcNow());
        claim.Update(request.Purpose, await ResolveLinesAsync(companyId, request.Lines, ct), (await companies.CurrenciesAsync(company, ct)).BaseDecimals);
        db.ExpenseClaims.Add(claim);
        await db.SaveChangesAsync(ct);
        return claim;
    }

    public async Task<ExpenseClaim> UpdateAsync(Guid companyId, Guid id, ExpenseClaimRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var claim = await OwnAsync(companyId, id, ct);
        claim.Update(request.Purpose, await ResolveLinesAsync(companyId, request.Lines, ct), (await companies.CurrenciesAsync(company, ct)).BaseDecimals);
        await db.SaveChangesAsync(ct);
        return claim;
    }

    public async Task DeleteAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var claim = await OwnAsync(companyId, id, ct);
        claim.EnsureDraft();
        db.ExpenseClaims.Remove(claim);
        await db.SaveChangesAsync(ct);
    }

    public async Task<ExpenseClaim> SubmitAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var claim = await OwnAsync(companyId, id, ct);
        var settings = await SettingsAsync(companyId, ct);
        if (settings.ReceiptRequiredAbove is { } threshold && claim.Lines.Any(l => l.Amount > threshold)
            && !await db.Attachments.AnyAsync(a => a.EntityType == AttachmentTargets.ExpenseClaim && a.EntityId == id && a.RemovedAt == null, ct))
            throw new DomainException("receipt_required", $"Attach the receipts: lines above {threshold:N2} need one.");
        claim.Submit(user.UserId, clock.GetUtcNow());
        notifier.ToAudience(companyId, Messaging.Audiences.ClaimApprovers, "Expense claim", "Expense claim awaiting approval",
            $"{claim.ClaimantName}: {claim.Purpose} ({claim.Total:N2})", Link(claim));
        await db.SaveChangesAsync(ct);
        return claim;
    }

    public async Task<ExpenseClaim> ApproveAsManagerAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var claim = await GetAsync(companyId, id, new ClaimAccess(true), ct);
        claim.ApproveAsManager(user.UserId, clock.GetUtcNow());
        notifier.ToAudience(companyId, Messaging.Audiences.ClaimsFinance, "Expense claim", "Expense claim awaiting finance review",
            $"{claim.ClaimantName}: {claim.Purpose} ({claim.Total:N2})", Link(claim));
        await db.SaveChangesAsync(ct);
        return claim;
    }

    /// <summary>Finance approval: posts the expenses and input VAT against claims payable.</summary>
    public async Task<ExpenseClaim> ApproveAsFinanceAsync(Guid companyId, Guid id, ClaimFinanceApproveRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var claim = await GetAsync(companyId, id, new ClaimAccess(true), ct);
        claim.EnsureFinanceCanAct(user.UserId);
        var payable = (await SettingsAsync(companyId, ct)).PayableAccountId
            ?? throw new DomainException("claims_account_missing", "Set the claims payable account in expense claim settings first.");
        var date = request.PostingDate ?? BusinessDate.Today(clock);
        var taxIds = claim.Lines.Select(l => l.TaxCodeId).OfType<Guid>().Distinct().ToList();
        var taxes = await db.TaxCodes.AsNoTracking().Where(t => taxIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);

        await posting.ExecuteInTransactionAsync(async () =>
        {
            var number = await numbering.NextAsync(company.TenantId, companyId, date, NumberSeries, ct);
            var lines = new List<JournalLineSpec>();
            foreach (var l in claim.Lines)
            {
                var text = $"{number} {claim.ClaimantName}: {(l.Merchant is null ? "" : l.Merchant + " - ")}{l.Description}";
                var dims = new LineDimensions(l.CostCentreId, l.DepartmentId, l.ProjectId);
                lines.Add(new JournalLineSpec(l.AccountId, l.Net, 0m, company.BaseCurrency, 1m, l.BranchId, text, false, dims));
                if (l.TaxAmount > 0)
                    lines.Add(new JournalLineSpec(taxes[l.TaxCodeId!.Value].PurchaseAccountId!.Value, l.TaxAmount, 0m, company.BaseCurrency, 1m, l.BranchId,
                        $"Input VAT {l.EtimsInvoiceNumber} {l.Merchant}"));
            }
            lines.Add(new JournalLineSpec(payable, 0m, claim.Total, company.BaseCurrency, 1m, null, $"{number} owed to {claim.ClaimantName}"));
            var journal = await posting.PostDocumentAsync(company, new DocumentPosting(SourceSystem, number, $"claims:{claim.Id}", date,
                $"Expense claim {number} {claim.ClaimantName}: {claim.Purpose}", number, lines), ct);
            claim.ApproveAsFinance(user.UserId, date, number, journal.Id, clock.GetUtcNow());
            notifier.ToUser(companyId, claim.ClaimantId, "Expense claim", $"Expense claim {number} approved", $"{claim.Total:N2} will be reimbursed.", Link(claim));
            await db.SaveChangesAsync(ct);
        }, ct);
        return claim;
    }

    public async Task<ExpenseClaim> ReturnAsync(Guid companyId, Guid id, string reason, CancellationToken ct)
    {
        var claim = await GetAsync(companyId, id, new ClaimAccess(true), ct);
        claim.Return(user.UserId, reason);
        notifier.ToUser(companyId, claim.ClaimantId, "Expense claim", "Expense claim returned", reason, Link(claim));
        await db.SaveChangesAsync(ct);
        return claim;
    }

    public async Task<ExpenseClaim> RejectAsync(Guid companyId, Guid id, string reason, CancellationToken ct)
    {
        var claim = await GetAsync(companyId, id, new ClaimAccess(true), ct);
        claim.Reject(user.UserId, reason);
        notifier.ToUser(companyId, claim.ClaimantId, "Expense claim", "Expense claim rejected", reason, Link(claim));
        await db.SaveChangesAsync(ct);
        return claim;
    }

    /// <summary>Records the reimbursement from a bank or cash account.</summary>
    public async Task<ExpenseClaim> PayAsync(Guid companyId, Guid id, ClaimPaymentRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var claim = await GetAsync(companyId, id, new ClaimAccess(true), ct);
        var bank = await db.BankAccounts.AsNoTracking().SingleOrDefaultAsync(b => b.Id == request.BankAccountId && b.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Bank account", request.BankAccountId);
        bank.EnsureActive();
        bank.EnsureNotReconciled(request.Date);
        if (bank.CurrencyCode != company.BaseCurrency) throw new DomainException("validation", $"Reimburse from a {company.BaseCurrency} account.");
        var payable = (await SettingsAsync(companyId, ct)).PayableAccountId
            ?? throw new DomainException("claims_account_missing", "Set the claims payable account in expense claim settings first.");
        if (claim.Status != ExpenseClaimStatus.Posted) throw new DomainException("claim_state", "Only a posted, unpaid claim can be paid.");

        await posting.ExecuteInTransactionAsync(async () =>
        {
            var text = $"Reimbursement of {claim.Number} to {claim.ClaimantName}";
            var journal = await posting.PostDocumentAsync(company, new DocumentPosting(SourceSystem, claim.Number!, $"claims:{claim.Id}:payment", request.Date,
                text, request.Reference ?? claim.Number,
                [
                    new JournalLineSpec(payable, claim.Total, 0m, company.BaseCurrency, 1m, null, text),
                    new JournalLineSpec(bank.GlAccountId, 0m, claim.Total, company.BaseCurrency, 1m, null, text),
                ]), ct);
            claim.MarkPaid(request.Date, journal.Id, request.Reference);
            notifier.ToUser(companyId, claim.ClaimantId, "Expense claim", $"Expense claim {claim.Number} paid", $"{claim.Total:N2} paid on {request.Date:d MMM yyyy}.", Link(claim));
            await db.SaveChangesAsync(ct);
        }, ct);
        return claim;
    }

    private bool IsClaimant(ExpenseClaim claim) => string.Equals(claim.ClaimantId, user.UserId, StringComparison.OrdinalIgnoreCase);

    private async Task<ExpenseClaim> OwnAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var claim = await GetAsync(companyId, id, new ClaimAccess(false), ct);
        if (!IsClaimant(claim)) throw new NotFoundException("Expense claim", id);
        return claim;
    }

    private static string Link(ExpenseClaim c) => $"/expense-claims/{c.Id}";

    private async Task<List<ExpenseClaimLine>> ResolveLinesAsync(Guid companyId, IReadOnlyList<ExpenseClaimLineRequest> requests, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var decimals = (await companies.CurrenciesAsync(company, ct)).BaseDecimals;
        var accountIds = requests.Select(r => r.AccountId).Distinct().ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == companyId && accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var taxIds = requests.Select(r => r.TaxCodeId).OfType<Guid>().Distinct().ToList();
        var taxes = await db.TaxCodes.AsNoTracking().Where(t => t.CompanyId == companyId && taxIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var today = BusinessDate.Today(clock);

        return requests.Select((r, i) =>
        {
            var n = i + 1;
            if (!accounts.TryGetValue(r.AccountId, out var account)) throw new NotFoundException("Account", r.AccountId);
            if (!account.IsPostable || account.IsControlAccount || account.Type is not (AccountType.Expense or AccountType.Asset))
                throw new DomainException("validation", $"Line {n}: claim to a postable expense or asset account; {account.Code} cannot take claims.");
            if (r.Date > today) throw new DomainException("validation", $"Line {n}: the receipt date is in the future.");
            decimal tax = 0;
            if (r.TaxCodeId is { } taxId)
            {
                if (!taxes.TryGetValue(taxId, out var code)) throw new NotFoundException("Tax code", taxId);
                code.EnsureUsable(TaxKind.Vat);
                if (code.PurchaseAccountId is null) throw new DomainException("validation", $"Tax code {code.Code} has no input VAT account.");
                var rate = code.RateOn(r.Date);
                tax = Money.Round(r.Amount * rate / (100m + rate), decimals);
            }
            return new ExpenseClaimLine(r.Date, r.AccountId, r.Description, r.Amount, r.TaxCodeId, tax, r.Merchant?.Trim(), r.SupplierPin?.Trim().ToUpperInvariant(),
                r.EtimsInvoiceNumber?.Trim(), r.BranchId, r.CostCentreId, r.DepartmentId, r.ProjectId);
        }).ToList();
    }
}
