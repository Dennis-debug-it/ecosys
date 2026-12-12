using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Claims;

public enum ExpenseClaimStatus
{
    Draft,
    Submitted,

    /// <summary>Approved by the line manager; awaiting finance review.</summary>
    ManagerApproved,

    /// <summary>Approved by finance and posted: owed to the claimant.</summary>
    Posted,
    Paid,
    Rejected,
}

/// <summary>
/// One receipt. Amount is what was paid, including VAT. With a VAT tax code the input VAT is split out, which needs the
/// supplier's KRA PIN and the eTIMS invoice number from the receipt.
/// </summary>
public sealed record ExpenseClaimLine(
    DateOnly Date,
    Guid AccountId,
    string Description,
    decimal Amount,
    Guid? TaxCodeId = null,
    decimal TaxAmount = 0m,
    string? Merchant = null,
    string? SupplierPin = null,
    string? EtimsInvoiceNumber = null,
    Guid? BranchId = null,
    Guid? CostCentreId = null,
    Guid? DepartmentId = null,
    Guid? ProjectId = null)
{
    public decimal Net => Amount - TaxAmount;
}

/// <summary>
/// An employee's claim for business expenses paid personally. Approved first by a manager, then by finance, who
/// posts it as owed to the claimant and later records the reimbursement. Nobody approves their own claim, and the
/// two approvers are different people.
/// </summary>
public sealed class ExpenseClaim : ITenantOwned
{
    public const int MaxLines = 100;

    private ExpenseClaim() { }

    public static ExpenseClaim Create(Guid companyId, string claimantId, string claimantName, string purpose, DateTimeOffset now)
    {
        var claim = new ExpenseClaim
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            ClaimantId = Guard.Required(claimantId, "Claimant", 100),
            ClaimantName = Guard.Required(claimantName, "Claimant name", 200),
            Status = ExpenseClaimStatus.Draft,
            CreatedAt = now,
        };
        claim.Purpose = Guard.Required(purpose, "Purpose", 500);
        return claim;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }

    /// <summary>Assigned when posted.</summary>
    public string? Number { get; private set; }

    public string ClaimantId { get; private set; } = null!;
    public string ClaimantName { get; private set; } = null!;
    public string Purpose { get; private set; } = null!;
    public ExpenseClaimStatus Status { get; private set; }
    public List<ExpenseClaimLine> Lines { get; private set; } = [];
    public decimal Total { get; private set; }
    public decimal TaxTotal { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? SubmittedAt { get; private set; }
    public string? ManagerApprovedBy { get; private set; }
    public DateTimeOffset? ManagerApprovedAt { get; private set; }
    public string? FinanceApprovedBy { get; private set; }
    public DateTimeOffset? FinanceApprovedAt { get; private set; }
    public DateOnly? PostingDate { get; private set; }
    public Guid? JournalEntryId { get; private set; }
    public string? ReturnReason { get; private set; }
    public string? RejectionReason { get; private set; }
    public DateOnly? PaidOn { get; private set; }
    public Guid? PaymentJournalId { get; private set; }
    public string? PaymentReference { get; private set; }
    public uint Version { get; private set; }

    public void Update(string purpose, IReadOnlyList<ExpenseClaimLine> lines, int decimals)
    {
        EnsureStatus(ExpenseClaimStatus.Draft, "Only a draft claim can be changed.");
        if (lines.Count > MaxLines) throw new DomainException("validation", $"A claim has at most {MaxLines} lines.");
        foreach (var (line, i) in lines.Select((l, i) => (l, i + 1)))
        {
            if (line.Amount <= 0 || !Money.HasAtMostDecimals(line.Amount, decimals))
                throw new DomainException("validation", $"Line {i}: the amount must be positive, with at most {decimals} decimals.");
            if (line.TaxAmount < 0 || line.TaxAmount >= line.Amount) throw new DomainException("validation", $"Line {i}: the VAT must be below the amount.");
            Guard.Required(line.Description, "Description", 500);
            if (line.TaxCodeId is not null && (string.IsNullOrWhiteSpace(line.SupplierPin) || string.IsNullOrWhiteSpace(line.EtimsInvoiceNumber)))
                throw new DomainException("validation", $"Line {i}: to claim input VAT, give the supplier's KRA PIN and the eTIMS invoice number.");
        }
        Purpose = Guard.Required(purpose, "Purpose", 500);
        Lines = [.. lines];
        Total = lines.Sum(l => l.Amount);
        TaxTotal = lines.Sum(l => l.TaxAmount);
    }

    public void Submit(string userId, DateTimeOffset now)
    {
        EnsureStatus(ExpenseClaimStatus.Draft, "The claim has already been submitted.");
        if (!string.Equals(userId, ClaimantId, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("not_claimant", "Only the claimant submits their claim.");
        if (Lines.Count == 0) throw new DomainException("validation", "Add at least one receipt line.");
        Status = ExpenseClaimStatus.Submitted;
        SubmittedAt = now;
        ReturnReason = null;
    }

    public void ApproveAsManager(string userId, DateTimeOffset now)
    {
        EnsureStatus(ExpenseClaimStatus.Submitted, "Only a submitted claim awaits manager approval.");
        EnsureNotClaimant(userId);
        Status = ExpenseClaimStatus.ManagerApproved;
        ManagerApprovedBy = userId;
        ManagerApprovedAt = now;
    }

    public void ApproveAsFinance(string userId, DateOnly postingDate, string number, Guid journalId, DateTimeOffset now)
    {
        EnsureFinanceCanAct(userId);
        Status = ExpenseClaimStatus.Posted;
        FinanceApprovedBy = userId;
        FinanceApprovedAt = now;
        PostingDate = postingDate;
        Number = number;
        JournalEntryId = journalId;
    }

    public void EnsureFinanceCanAct(string userId)
    {
        EnsureStatus(ExpenseClaimStatus.ManagerApproved, "The claim needs manager approval before finance review.");
        EnsureNotClaimant(userId);
        if (string.Equals(userId, ManagerApprovedBy, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("segregation_of_duties", "Finance review must be by someone other than the approving manager.");
    }

    /// <summary>Sends it back to the claimant as a draft to correct.</summary>
    public void Return(string userId, string reason)
    {
        if (Status is not (ExpenseClaimStatus.Submitted or ExpenseClaimStatus.ManagerApproved))
            throw new DomainException("not_submitted", "Only a claim awaiting approval can be returned.");
        EnsureNotClaimant(userId);
        ReturnReason = Guard.Required(reason, "Reason", 500);
        Status = ExpenseClaimStatus.Draft;
        ManagerApprovedBy = null;
        ManagerApprovedAt = null;
    }

    public void Reject(string userId, string reason)
    {
        if (Status is not (ExpenseClaimStatus.Submitted or ExpenseClaimStatus.ManagerApproved))
            throw new DomainException("not_submitted", "Only a claim awaiting approval can be rejected.");
        EnsureNotClaimant(userId);
        RejectionReason = Guard.Required(reason, "Reason", 500);
        Status = ExpenseClaimStatus.Rejected;
    }

    public void MarkPaid(DateOnly date, Guid journalId, string? reference)
    {
        EnsureStatus(ExpenseClaimStatus.Posted, "Only a posted, unpaid claim can be paid.");
        if (date < PostingDate) throw new DomainException("validation", "Payment cannot be dated before the claim was posted.");
        Status = ExpenseClaimStatus.Paid;
        PaidOn = date;
        PaymentJournalId = journalId;
        PaymentReference = Guard.Optional(reference, "Reference", 100);
    }

    public void EnsureDraft() => EnsureStatus(ExpenseClaimStatus.Draft, "Only a draft claim can be changed or deleted.");

    private void EnsureNotClaimant(string userId)
    {
        if (string.Equals(userId, ClaimantId, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("segregation_of_duties", "Nobody approves their own expense claim.");
    }

    private void EnsureStatus(ExpenseClaimStatus status, string message)
    {
        if (Status != status) throw new DomainException("claim_state", message);
    }
}

/// <summary>Company settings for expense claims.</summary>
public sealed class ExpenseClaimSettings : ITenantOwned
{
    private ExpenseClaimSettings() { }

    public static ExpenseClaimSettings Create(Guid companyId, Guid? payableAccountId) =>
        new() { Id = Guid.NewGuid(), CompanyId = companyId, PayableAccountId = payableAccountId };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }

    /// <summary>Liability for claims approved and not yet reimbursed.</summary>
    public Guid? PayableAccountId { get; private set; }

    /// <summary>Lines above this amount need a receipt attached to the claim before it can be submitted.</summary>
    public decimal? ReceiptRequiredAbove { get; private set; }

    public uint Version { get; private set; }

    public void Configure(Guid payableAccountId, decimal? receiptRequiredAbove)
    {
        if (receiptRequiredAbove is < 0) throw new DomainException("validation", "The receipt threshold cannot be negative.");
        PayableAccountId = payableAccountId;
        ReceiptRequiredAbove = receiptRequiredAbove;
    }
}
