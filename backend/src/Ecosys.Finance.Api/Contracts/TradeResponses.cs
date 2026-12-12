using Ecosys.Finance.Domain.Trade;

namespace Ecosys.Finance.Api.Contracts;

public sealed record PartyResponse(
    Guid Id, TradeLedger Ledger, string Code, string Name, string? TaxPin, string? Email, string? Phone, string? Address,
    string CurrencyCode, Guid ControlAccountId, int PaymentTermsDays, decimal? CreditLimit,
    Guid? WithholdingVatTaxCodeId, Guid? WithholdingIncomeTaxCodeId,
    string? BankName, string? BankAccountName, string? BankAccountNumber, string? BankBranchCode,
    string? ExternalSystem, string? ExternalId, bool IsActive, DateTimeOffset? AnonymisedAt = null)
{
    public static PartyResponse From(Party p) => new(p.Id, p.Ledger, p.Code, p.Name, p.TaxPin, p.Email, p.Phone, p.Address,
        p.CurrencyCode, p.ControlAccountId, p.PaymentTermsDays, p.CreditLimit, p.WithholdingVatTaxCodeId, p.WithholdingIncomeTaxCodeId,
        p.BankName, p.BankAccountName, p.BankAccountNumber, p.BankBranchCode, p.ExternalSystem, p.ExternalId, p.IsActive, p.AnonymisedAt);
}

public sealed record BankDetailChangeResponse(
    Guid Id, Guid SupplierId, string? BankName, string? BankAccountName, string? BankAccountNumber, string? BankBranchCode,
    string RequestedBy, DateTimeOffset RequestedAt, string? ApprovedBy, DateTimeOffset? ApprovedAt)
{
    public static BankDetailChangeResponse From(BankDetailChange c) => new(c.Id, c.PartyId, c.BankName, c.BankAccountName,
        c.BankAccountNumber, c.BankBranchCode, c.RequestedBy, c.RequestedAt, c.ApprovedBy, c.ApprovedAt);
}

public sealed record TradeLineResponse(
    Guid Id, int LineNumber, Guid AccountId, string Description, decimal Quantity, decimal UnitPrice, decimal DiscountPercent,
    Guid? TaxCodeId, Guid? WithholdingTaxCodeId, Guid? BranchId, decimal NetAmount, decimal TaxAmount, decimal LineTotal,
    Guid? CostCentreId = null, Guid? DepartmentId = null, Guid? ProjectId = null)
{
    public static TradeLineResponse From(TradeDocumentLine l) => new(l.Id, l.LineNumber, l.AccountId, l.Description, l.Quantity,
        l.UnitPrice, l.DiscountPercent, l.TaxCodeId, l.WithholdingTaxCodeId, l.BranchId, l.NetAmount, l.TaxAmount, l.LineTotal,
        l.CostCentreId, l.DepartmentId, l.ProjectId);
}

public sealed record TradeDocumentResponse(
    Guid Id, TradeLedger Ledger, TradeDocumentKind Kind, Guid PartyId, DocumentStatus Status, string? Number,
    DateOnly Date, DateOnly DueDate, string CurrencyCode, decimal ExchangeRate, string? Reference, string? Description,
    Guid? OriginalDocumentId, decimal NetAmount, decimal TaxAmount, decimal Total, decimal BaseTotal, decimal AllocatedAmount,
    decimal Outstanding, Guid? JournalId, string CreatedBy, DateTimeOffset CreatedAt, string? SubmittedBy, DateTimeOffset? SubmittedAt,
    string? PostedBy, DateTimeOffset? PostedAt, string? VoidedBy, DateTimeOffset? VoidedAt, DateOnly? VoidDate, string? VoidReason,
    Domain.Tax.EtimsStatus EtimsStatus, long? EtimsInvoiceNumber, string? EtimsReceiptNumber, string? EtimsSignature,
    Guid? ImportBatchId, IReadOnlyList<TradeLineResponse> Lines)
{
    public static TradeDocumentResponse From(TradeDocument d) => new(d.Id, d.Ledger, d.Kind, d.PartyId, d.Status, d.Number,
        d.Date, d.DueDate, d.CurrencyCode, d.ExchangeRate, d.Reference, d.Description, d.OriginalDocumentId, d.NetAmount, d.TaxAmount,
        d.Total, d.BaseTotal, d.AllocatedAmount, d.Outstanding, d.JournalId, d.CreatedBy, d.CreatedAt, d.SubmittedBy, d.SubmittedAt,
        d.PostedBy, d.PostedAt, d.VoidedBy, d.VoidedAt, d.VoidDate, d.VoidReason,
        d.EtimsStatus, d.EtimsInvoiceNumber, d.EtimsReceiptNumber, d.EtimsSignature,
        d.ImportBatchId, d.Lines.OrderBy(l => l.LineNumber).Select(TradeLineResponse.From).ToList());
}

public sealed record WithholdingResponse(Guid TaxCodeId, decimal Amount, string? CertificateNumber);

public sealed record PlannedAllocationResponse(Guid DocumentId, decimal Amount);

public sealed record SettlementResponse(
    Guid Id, TradeLedger Ledger, Guid PartyId, DocumentStatus Status, string? Number, DateOnly Date, Guid BankAccountId,
    PaymentMethod Method, string CurrencyCode, decimal ExchangeRate, decimal CashAmount, decimal WithholdingAmount, decimal Total,
    decimal BaseTotal, decimal AllocatedAmount, decimal Unallocated, string? Reference, string? Description, Guid? JournalId,
    string CreatedBy, DateTimeOffset CreatedAt, string? SubmittedBy, string? PostedBy, DateTimeOffset? PostedAt,
    DateOnly? VoidDate, string? VoidReason, IReadOnlyList<WithholdingResponse> Withholdings, IReadOnlyList<PlannedAllocationResponse> Allocations)
{
    public static SettlementResponse From(Settlement s) => new(s.Id, s.Ledger, s.PartyId, s.Status, s.Number, s.Date, s.BankAccountId,
        s.Method, s.CurrencyCode, s.ExchangeRate, s.CashAmount, s.WithholdingAmount, s.Total, s.BaseTotal, s.AllocatedAmount, s.Unallocated,
        s.Reference, s.Description, s.JournalId, s.CreatedBy, s.CreatedAt, s.SubmittedBy, s.PostedBy, s.PostedAt, s.VoidDate, s.VoidReason,
        s.Withholdings.Select(w => new WithholdingResponse(w.TaxCodeId, w.Amount, w.CertificateNumber)).ToList(),
        s.Lines.OrderBy(l => l.LineNumber).Select(l => new PlannedAllocationResponse(l.DocumentId, l.Amount)).ToList());
}

public sealed record AllocationResponse(
    Guid Id, TradeLedger Ledger, Guid PartyId, AllocationSource SourceType, Guid SourceId, Guid TargetDocumentId, DateOnly Date,
    decimal Amount, decimal TargetBase, decimal SourceBase, decimal ExchangeDifference, Guid? ExchangeJournalId,
    string CreatedBy, DateTimeOffset CreatedAt, DateOnly? ReversedDate, string? ReversedBy)
{
    public static AllocationResponse From(Allocation a) => new(a.Id, a.Ledger, a.PartyId, a.SourceType, a.SourceId, a.TargetDocumentId,
        a.Date, a.Amount, a.TargetBase, a.SourceBase, a.ExchangeDifference, a.ExchangeJournalId, a.CreatedBy, a.CreatedAt,
        a.ReversedDate, a.ReversedBy);
}
