namespace Ecosys.Finance.Domain.Periods;

/// <summary>
/// The sub-ledgers that close before the general ledger for a period. Each is closed separately; closing the period
/// closes any still open, after their checks pass.
/// </summary>
[Flags]
public enum Subledger
{
    None = 0,
    Receivables = 1,

    /// <summary>Supplier documents and payments, and expense claims (which are built on payables).</summary>
    Payables = 2,

    /// <summary>Cashbook entries, transfers and M-Pesa receipts.</summary>
    Cash = 4,

    FixedAssets = 8,
    All = Receivables | Payables | Cash | FixedAssets,
}

public static class Subledgers
{
    public static readonly Subledger[] Each = [Subledger.Receivables, Subledger.Payables, Subledger.Cash, Subledger.FixedAssets];

    /// <summary>The sub-ledger a journal belongs to, from the source system that posted it. Manual and other journals belong to none.</summary>
    public static Subledger Of(string? sourceSystem) => sourceSystem switch
    {
        "AR" => Subledger.Receivables,
        "AP" or "EXP" => Subledger.Payables,
        "CASH" => Subledger.Cash,
        "FA" => Subledger.FixedAssets,
        _ => Subledger.None,
    };

    public static string Label(this Subledger ledger) => ledger switch
    {
        Subledger.Receivables => "Receivables",
        Subledger.Payables => "Payables",
        Subledger.Cash => "Cash and banking",
        Subledger.FixedAssets => "Fixed assets",
        _ => ledger.ToString(),
    };
}
