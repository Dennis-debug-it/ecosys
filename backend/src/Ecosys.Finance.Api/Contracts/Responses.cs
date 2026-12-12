using Ecosys.Finance.Domain.Audit;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Periods;
using Ecosys.Finance.Domain.Setup;

namespace Ecosys.Finance.Api.Contracts;

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

public sealed record CurrencyResponse(string Code, string Name, int DecimalPlaces)
{
    public static CurrencyResponse From(Currency c) => new(c.Code, c.Name, c.DecimalPlaces);
}

public sealed record CompanyResponse(
    Guid Id, string Code, string Name, string BaseCurrency, string? TaxPin, DateTimeOffset CreatedAt,
    Guid? ReceivablesAccountId, Guid? PayablesAccountId, Guid? RetainedEarningsAccountId, Guid? ExchangeGainLossAccountId,
    Guid? SuspenseAccountId, Guid? RoundingAccountId, bool IsWithholdingVatAgent, Guid? WithholdingVatTaxCodeId)
{
    public static CompanyResponse From(Company c) => new(c.Id, c.Code, c.Name, c.BaseCurrency, c.TaxPin, c.CreatedAt,
        c.ReceivablesAccountId, c.PayablesAccountId, c.RetainedEarningsAccountId, c.ExchangeGainLossAccountId,
        c.SuspenseAccountId, c.RoundingAccountId, c.IsWithholdingVatAgent, c.WithholdingVatTaxCodeId);
}

public sealed record TaxRateResponse(DateOnly EffectiveFrom, decimal RatePercent);

public sealed record TaxCodeResponse(
    Guid Id, string Code, string Name, Domain.Tax.TaxKind Kind, Domain.Tax.VatTreatment? VatTreatment,
    Guid? SalesAccountId, Guid? PurchaseAccountId, string? EtimsTaxType, bool IsActive, IReadOnlyList<TaxRateResponse> Rates)
{
    public static TaxCodeResponse From(Domain.Tax.TaxCode t) => new(t.Id, t.Code, t.Name, t.Kind, t.VatTreatment,
        t.SalesAccountId, t.PurchaseAccountId, t.EtimsTaxType, t.IsActive,
        t.Rates.OrderBy(r => r.EffectiveFrom).Select(r => new TaxRateResponse(r.EffectiveFrom, r.RatePercent)).ToList());
}

public sealed record ApprovalLimitResponse(Guid Id, string? UserId, Domain.Approvals.ApprovalDocumentType DocumentType, decimal MaxAmount, string? Role)
{
    public static ApprovalLimitResponse From(Domain.Approvals.ApprovalLimit l) => new(l.Id, l.UserId, l.DocumentType, l.MaxAmount, l.Role);
}

public sealed record BranchResponse(Guid Id, string Code, string Name, bool IsActive)
{
    public static BranchResponse From(Branch b) => new(b.Id, b.Code, b.Name, b.IsActive);
}

public sealed record ExchangeRateResponse(Guid Id, string FromCurrency, string ToCurrency, DateOnly RateDate, decimal Rate, string Source)
{
    public static ExchangeRateResponse From(ExchangeRate r) => new(r.Id, r.FromCurrency, r.ToCurrency, r.RateDate, r.Rate, r.Source);
}

public sealed record AccountResponse(
    Guid Id, string Code, string Name, AccountType Type, AccountCategory Category, Guid? ParentId,
    bool IsPostable, bool IsControlAccount, string? CurrencyCode, bool IsActive, CostType? CostType = null)
{
    public static AccountResponse From(Account a) =>
        new(a.Id, a.Code, a.Name, a.Type, a.Category, a.ParentId, a.IsPostable, a.IsControlAccount, a.CurrencyCode, a.IsActive, a.CostType);
}

public sealed record PeriodResponse(Guid Id, int Number, string Name, DateOnly StartDate, DateOnly EndDate, PeriodStatus Status,
    IReadOnlyList<Subledger> ClosedSubledgers)
{
    public static PeriodResponse From(AccountingPeriod p) => new(p.Id, p.Number, p.Name, p.StartDate, p.EndDate, p.Status,
        Subledgers.Each.Where(p.IsClosedFor).ToList());
}

public sealed record FiscalYearResponse(Guid Id, string Name, DateOnly StartDate, DateOnly EndDate, bool IsClosed, Guid? ClosingJournalId, IReadOnlyList<PeriodResponse> Periods)
{
    public static FiscalYearResponse From(FiscalYear y) =>
        new(y.Id, y.Name, y.StartDate, y.EndDate, y.IsClosed, y.ClosingJournalId, y.Periods.OrderBy(p => p.Number).Select(PeriodResponse.From).ToList());
}

public sealed record PeriodStatusChangeResponse(Guid Id, PeriodStatus FromStatus, PeriodStatus ToStatus, string? Reason, string ChangedBy, DateTimeOffset ChangedAt,
    Subledger? Subledger)
{
    public static PeriodStatusChangeResponse From(PeriodStatusChange c) => new(c.Id, c.FromStatus, c.ToStatus, c.Reason, c.ChangedBy, c.ChangedAt, c.Subledger);
}

public sealed record JournalLineResponse(
    Guid Id, int LineNumber, Guid AccountId, Guid? BranchId, string? Description, string CurrencyCode,
    decimal ExchangeRate, decimal Debit, decimal Credit, decimal BaseDebit, decimal BaseCredit, bool IsBaseOnly = false,
    Guid? CostCentreId = null, Guid? DepartmentId = null, Guid? ProjectId = null)
{
    public static JournalLineResponse From(JournalLine l) =>
        new(l.Id, l.LineNumber, l.AccountId, l.BranchId, l.Description, l.CurrencyCode, l.ExchangeRate, l.Debit, l.Credit, l.BaseDebit, l.BaseCredit, l.IsBaseOnly,
            l.CostCentreId, l.DepartmentId, l.ProjectId);
}

public sealed record JournalResponse(
    Guid Id,
    string? Number,
    JournalType Type,
    JournalStatus Status,
    DateOnly EntryDate,
    Guid? PeriodId,
    string Description,
    string? Reference,
    string? SourceSystem,
    string? SourceReference,
    string? IdempotencyKey,
    Guid? ReversesJournalId,
    string? ReversalReason,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    string? SubmittedBy,
    DateTimeOffset? SubmittedAt,
    string? PostedBy,
    DateTimeOffset? PostedAt,
    decimal TotalBaseDebit,
    decimal TotalBaseCredit,
    IReadOnlyList<JournalLineResponse> Lines,
    DateOnly? AutoReverseOn = null)
{
    public static JournalResponse From(JournalEntry j) => new(
        j.Id, j.Number, j.Type, j.Status, j.EntryDate, j.PeriodId, j.Description, j.Reference,
        j.SourceSystem, j.SourceReference, j.IdempotencyKey, j.ReversesJournalId, j.ReversalReason,
        j.CreatedBy, j.CreatedAt, j.SubmittedBy, j.SubmittedAt, j.PostedBy, j.PostedAt,
        j.Balance.BaseDebit, j.Balance.BaseCredit,
        j.Lines.OrderBy(l => l.LineNumber).Select(JournalLineResponse.From).ToList(),
        j.AutoReverseOn);
}

public sealed record AuditEntryResponse(Guid Id, string EntityType, string EntityId, string Action, string Changes, string UserId, DateTimeOffset OccurredAt)
{
    public static AuditEntryResponse From(AuditEntry a) => new(a.Id, a.EntityType, a.EntityId, a.Action, a.Changes, a.UserId, a.OccurredAt);
}
