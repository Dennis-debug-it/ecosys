namespace Ecosys.Finance.Domain.Setup;

/// <summary>Accounts the sub-ledgers and closing routines post to by default.</summary>
public sealed record CompanyAccounts(
    Guid? Receivables,
    Guid? Payables,
    Guid? RetainedEarnings,
    Guid? ExchangeGainLoss,
    Guid? Suspense,
    Guid? Rounding);
