using Ecosys.Finance.Domain.Trade;

namespace Ecosys.Finance.Infrastructure.Services.Trade;

/// <summary>
/// A customer or supplier. Currency defaults to the base currency, the control account to the company's
/// receivables or payables account, and payment terms to 30 days.
/// </summary>
public sealed record CreatePartyRequest(
    string Code,
    string Name,
    string? CurrencyCode = null,
    Guid? ControlAccountId = null,
    int? PaymentTermsDays = null,
    string? TaxPin = null,
    string? Email = null,
    string? Phone = null,
    string? Address = null,
    decimal? CreditLimit = null,
    Guid? WithholdingVatTaxCodeId = null,
    Guid? WithholdingIncomeTaxCodeId = null,
    string? ExternalSystem = null,
    string? ExternalId = null);

public sealed record UpdatePartyRequest(
    string Name,
    Guid ControlAccountId,
    int PaymentTermsDays,
    string? TaxPin,
    string? Email,
    string? Phone,
    string? Address,
    decimal? CreditLimit,
    Guid? WithholdingVatTaxCodeId,
    Guid? WithholdingIncomeTaxCodeId,
    bool IsActive = true);

public sealed record BankDetailChangeRequest(string? BankName, string? BankAccountName, string? BankAccountNumber, string? BankBranchCode);

public sealed record TradeLineRequest(
    Guid AccountId,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal? DiscountPercent = null,
    Guid? TaxCodeId = null,
    Guid? WithholdingTaxCodeId = null,
    Guid? BranchId = null,
    Guid? CostCentreId = null,
    Guid? DepartmentId = null,
    Guid? ProjectId = null)
{
    public Domain.Ledger.LineDimensions Dimensions => new(CostCentreId, DepartmentId, ProjectId);
}

/// <summary>
/// An invoice, bill or credit note. The exchange rate defaults to the stored rate for the date. A sales
/// credit note must name the invoice it corrects (eTIMS requires it) and is allocated to it on posting.
/// </summary>
public sealed record TradeDocumentRequest(
    Guid PartyId,
    DateOnly Date,
    IReadOnlyList<TradeLineRequest> Lines,
    DateOnly? DueDate = null,
    decimal? ExchangeRate = null,
    string? Reference = null,
    string? Description = null,
    Guid? OriginalDocumentId = null);

/// <summary>Voids a posted document with a reversing journal, dated the document date unless given.</summary>
public sealed record VoidRequest(string Reason, DateOnly? Date = null);

public sealed record WithholdingRequest(Guid TaxCodeId, decimal Amount, string? CertificateNumber = null);

public sealed record AllocationLineRequest(Guid DocumentId, decimal Amount);

/// <summary>
/// A customer receipt or supplier payment. With no withholdings given, the default withholding for the
/// allocated documents is calculated. With no cash amount, cash is the allocations less withholding.
/// </summary>
public sealed record SettlementRequest(
    Guid PartyId,
    DateOnly Date,
    Guid BankAccountId,
    PaymentMethod Method,
    decimal? CashAmount = null,
    decimal? ExchangeRate = null,
    string? Reference = null,
    string? Description = null,
    IReadOnlyList<WithholdingRequest>? Withholdings = null,
    IReadOnlyList<AllocationLineRequest>? Allocations = null);

public sealed record AllocateRequest(Guid TargetDocumentId, decimal Amount, DateOnly? Date = null);

public sealed record ReverseAllocationRequest(DateOnly? Date = null);

/// <summary>Drafts one payment per supplier for posted bills due on or before a date.</summary>
public sealed record PaymentRunRequest(
    Guid BankAccountId,
    DateOnly PaymentDate,
    DateOnly DueOnOrBefore,
    PaymentMethod Method,
    IReadOnlyList<Guid>? SupplierIds = null);
