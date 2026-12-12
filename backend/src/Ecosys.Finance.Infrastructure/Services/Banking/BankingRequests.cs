using Ecosys.Finance.Domain.Banking;

namespace Ecosys.Finance.Infrastructure.Services.Banking;

public sealed record CreateBankAccountRequest(string Code, string Name, BankAccountKind Kind, Guid GlAccountId,
    string? BankName = null, string? AccountNumber = null, string? BranchCode = null);

public sealed record UpdateBankAccountRequest(string Name, string? BankName, string? AccountNumber, string? BranchCode, bool IsActive = true);

/// <summary>Between currencies, give the amount received; rates default to the stored rates for the date.</summary>
public sealed record TransferRequest(Guid FromBankAccountId, Guid ToBankAccountId, DateOnly Date, decimal Amount,
    decimal? ToAmount = null, decimal? FromRate = null, decimal? ToRate = null, string? Reference = null, string? Description = null);

public sealed record CashbookLineRequest(Guid AccountId, string Description, decimal Amount, Guid? TaxCodeId = null, Guid? BranchId = null,
    Guid? CostCentreId = null, Guid? DepartmentId = null, Guid? ProjectId = null)
{
    public Domain.Ledger.LineDimensions Dimensions => new(CostCentreId, DepartmentId, ProjectId);
}

public sealed record CashbookEntryRequest(Guid BankAccountId, CashDirection Direction, DateOnly Date, string Description,
    IReadOnlyList<CashbookLineRequest> Lines, string? Reference = null, decimal? ExchangeRate = null);

public sealed record VoidCashRequest(string Reason, DateOnly? Date = null);

/// <summary>Give the ledger line, or for a migrated bank account an item that was uncleared at cut-over.</summary>
public sealed record MatchRequest(Guid? JournalLineId, Guid? OpeningItemId = null);

/// <summary>Books an unmatched statement line (bank charges, interest) straight to an account, and matches it.</summary>
public sealed record StatementLineEntryRequest(Guid AccountId, string? Description = null, Guid? BranchId = null);

public sealed record CompleteReconciliationRequest(DateOnly StatementDate, decimal StatementBalance);

public sealed record RegisterMpesaRequest(Guid BankAccountId, string ShortCode);

/// <summary>Receipts a suspense M-Pesa payment to a customer. Allocations default to the oldest open invoices.</summary>
public sealed record AssignMpesaRequest(Guid CustomerId, IReadOnlyList<Trade.AllocationLineRequest>? Allocations = null, DateOnly? Date = null);

/// <summary>The Daraja C2B confirmation payload.</summary>
public sealed record MpesaC2BRequest(
    string? TransactionType,
    string TransID,
    string TransTime,
    string TransAmount,
    string BusinessShortCode,
    string? BillRefNumber,
    string? InvoiceNumber,
    string? OrgAccountBalance,
    string? ThirdPartyTransID,
    string? MSISDN,
    string? FirstName,
    string? MiddleName,
    string? LastName);
