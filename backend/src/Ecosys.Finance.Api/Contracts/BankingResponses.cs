using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Infrastructure.Services.Banking;

namespace Ecosys.Finance.Api.Contracts;

public sealed record BankAccountResponse(
    Guid Id, string Code, string Name, BankAccountKind Kind, Guid GlAccountId, string CurrencyCode, string? BankName,
    string? AccountNumber, string? BranchCode, bool IsActive, DateOnly? ReconciledTo, decimal? ReconciledBalance)
{
    public static BankAccountResponse From(BankAccount b) => new(b.Id, b.Code, b.Name, b.Kind, b.GlAccountId, b.CurrencyCode, b.BankName,
        b.AccountNumber, b.BranchCode, b.IsActive, b.ReconciledTo, b.ReconciledBalance);
}

public sealed record CashPositionRow(Guid BankAccountId, string Code, string Name, string CurrencyCode, decimal Balance, decimal BaseBalance);

public sealed record CashPositionResponse(DateOnly AsOf, IReadOnlyList<CashPositionRow> Accounts, decimal TotalBase);

public sealed record TransferResponse(
    Guid Id, string? Number, Guid FromBankAccountId, Guid ToBankAccountId, DateOnly Date, decimal Amount, decimal ToAmount,
    decimal FromRate, decimal ToRate, string? Reference, string? Description, Guid? JournalId, DateOnly? VoidDate, string? VoidReason)
{
    public static TransferResponse From(BankTransfer t) => new(t.Id, t.Number, t.FromBankAccountId, t.ToBankAccountId, t.Date, t.Amount,
        t.ToAmount, t.FromRate, t.ToRate, t.Reference, t.Description, t.JournalId, t.VoidDate, t.VoidReason);
}

public sealed record CashbookLineResponse(int LineNumber, Guid AccountId, string Description, decimal Amount, Guid? TaxCodeId, decimal TaxAmount, Guid? BranchId,
    Guid? CostCentreId = null, Guid? DepartmentId = null, Guid? ProjectId = null);

public sealed record CashbookEntryResponse(
    Guid Id, string? Number, Guid BankAccountId, CashDirection Direction, DateOnly Date, string CurrencyCode, decimal ExchangeRate,
    string? Reference, string Description, decimal Total, Guid? JournalId, DateOnly? VoidDate, string? VoidReason, IReadOnlyList<CashbookLineResponse> Lines)
{
    public static CashbookEntryResponse From(CashbookEntry e) => new(e.Id, e.Number, e.BankAccountId, e.Direction, e.Date, e.CurrencyCode,
        e.ExchangeRate, e.Reference, e.Description, e.Total, e.JournalId, e.VoidDate, e.VoidReason,
        e.Lines.OrderBy(l => l.LineNumber).Select(l => new CashbookLineResponse(l.LineNumber, l.AccountId, l.Description, l.Amount, l.TaxCodeId, l.TaxAmount, l.BranchId,
            l.CostCentreId, l.DepartmentId, l.ProjectId)).ToList());
}

public sealed record StatementLineResponse(
    Guid Id, DateOnly Date, string? Description, string? Reference, decimal Amount, decimal? Balance,
    Guid? MatchedJournalLineId, string? MatchedBy, Guid? ReconciliationId, Guid? MatchedOpeningItemId)
{
    public static StatementLineResponse From(BankStatementLine l) => new(l.Id, l.Date, l.Description, l.Reference, l.Amount, l.Balance,
        l.MatchedJournalLineId, l.MatchedBy, l.ReconciliationId, l.MatchedOpeningItemId);
}

public sealed record BankOpeningItemResponse(Guid Id, int LineNumber, DateOnly Date, string? Reference, string Description, decimal Amount);

public sealed record BankOpeningPositionResponse(
    Guid Id, Guid BankAccountId, DateOnly CutOverDate, decimal StatementBalance, decimal BookBalance,
    IReadOnlyList<BankOpeningItemResponse> Items, string CreatedBy, DateTimeOffset CreatedAt)
{
    public static BankOpeningPositionResponse From(BankOpeningPosition p) => new(p.Id, p.BankAccountId, p.CutOverDate, p.StatementBalance,
        p.ExpectedBookBalance, p.Items.OrderBy(i => i.LineNumber).Select(i => new BankOpeningItemResponse(i.Id, i.LineNumber, i.Date, i.Reference, i.Description, i.Amount)).ToList(),
        p.CreatedBy, p.CreatedAt);
}

public sealed record StatementImportResponse(Guid Id, string FileName, int LineCount, int DuplicateCount, int Matched)
{
    public static StatementImportResponse From(ImportResult r) =>
        new(r.Import.Id, r.Import.FileName, r.Import.LineCount, r.Import.DuplicateCount, r.Matched);
}

public sealed record BankReconciliationResponse(
    Guid Id, Guid BankAccountId, DateOnly StatementDate, decimal StatementBalance, decimal BookBalance,
    decimal UnclearedReceipts, decimal UnclearedPayments, string CompletedBy, DateTimeOffset CompletedAt)
{
    public static BankReconciliationResponse From(BankReconciliation r) => new(r.Id, r.BankAccountId, r.StatementDate, r.StatementBalance,
        r.BookBalance, r.UnclearedReceipts, r.UnclearedPayments, r.CompletedBy, r.CompletedAt);
}

/// <summary>The secret appears only in the response to registration. Register the two URLs with Safaricom (Daraja C2B RegisterURL).</summary>
public sealed record MpesaEndpointResponse(Guid Id, Guid BankAccountId, string ShortCode, bool IsActive, DateTimeOffset CreatedAt,
    string? ConfirmationUrl = null, string? ValidationUrl = null)
{
    public static MpesaEndpointResponse From(MpesaEndpoint e) => new(e.Id, e.BankAccountId, e.ShortCode, e.IsActive, e.CreatedAt);
}

public sealed record MpesaTransactionResponse(
    Guid Id, string TransId, string? TransType, DateTimeOffset TransTime, decimal Amount, string? BillRefNumber, string? Msisdn,
    string? PayerName, MpesaStatus Status, Guid? CustomerId, Guid? SettlementId, Guid? SuspenseJournalId, int Attempts, string? LastError)
{
    public static MpesaTransactionResponse From(MpesaTransaction t) => new(t.Id, t.TransId, t.TransType, t.TransTime, t.Amount,
        t.BillRefNumber, Mask(t.Msisdn), t.PayerName, t.Status, t.CustomerId, t.SettlementId, t.SuspenseJournalId, t.Attempts, t.LastError);

    /// <summary>Phone numbers are personal data: show enough to recognise the payer, not the whole number.</summary>
    private static string? Mask(string? msisdn) =>
        msisdn is { Length: >= 10 } && msisdn.All(char.IsAsciiDigit) ? $"{msisdn[..4]}{new string('*', msisdn.Length - 7)}{msisdn[^3..]}" : msisdn;
}

/// <summary>Daraja expects ResultCode 0 to accept.</summary>
public sealed record MpesaAck(int ResultCode, string ResultDesc)
{
    public static readonly MpesaAck Accepted = new(0, "Accepted");
}
