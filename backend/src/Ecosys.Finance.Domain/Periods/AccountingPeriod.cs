using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Periods;

public sealed class AccountingPeriod : ITenantOwned
{
    private AccountingPeriod() { }

    internal static AccountingPeriod Create(FiscalYear year, int number, DateOnly start, DateOnly end) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = year.CompanyId,
        FiscalYearId = year.Id,
        Number = number,
        Name = $"{year.Name}-P{number:00}",
        StartDate = start,
        EndDate = end,
        Status = PeriodStatus.Open,
    };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid FiscalYearId { get; private set; }
    public int Number { get; private set; }
    public string Name { get; private set; } = null!;
    public DateOnly StartDate { get; private set; }
    public DateOnly EndDate { get; private set; }
    public PeriodStatus Status { get; private set; }

    /// <summary>Sub-ledgers closed for this period. They close before the general ledger; a closed period has all of them closed.</summary>
    public Subledger ClosedSubledgers { get; private set; }

    public bool IsClosedFor(Subledger ledger) => ledger != Subledger.None && ClosedSubledgers.HasFlag(ledger);

    /// <summary>Optimistic concurrency token (PostgreSQL xmin).</summary>
    public uint Version { get; private set; }

    public bool Contains(DateOnly date) => date >= StartDate && date <= EndDate;

    public PeriodStatusChange Close(string userId, string? reason, DateTimeOffset now)
    {
        if (Status == PeriodStatus.Closed)
            throw new DomainException("period_closed", $"Period {Name} is already closed.");
        Status = PeriodStatus.Closed;
        ClosedSubledgers = Subledger.All;
        return PeriodStatusChange.Record(this, PeriodStatus.Open, PeriodStatus.Closed, userId, reason, now);
    }

    /// <summary>Stops the sub-ledger's postings in this period. The general ledger stays open for adjustments.</summary>
    public PeriodStatusChange CloseSubledger(Subledger ledger, string userId, string? reason, DateTimeOffset now)
    {
        EnsureSingle(ledger);
        if (IsClosedFor(ledger))
            throw new DomainException("subledger_closed", $"{ledger.Label()} is already closed for {Name}.");
        ClosedSubledgers |= ledger;
        return PeriodStatusChange.Record(this, PeriodStatus.Open, PeriodStatus.Closed, userId, reason, now, ledger);
    }

    /// <summary>Reopens one sub-ledger. The period itself must be open: reopen it first.</summary>
    public PeriodStatusChange ReopenSubledger(Subledger ledger, string userId, string reason, DateTimeOffset now)
    {
        EnsureSingle(ledger);
        if (Status == PeriodStatus.Closed)
            throw new DomainException("period_closed", $"Period {Name} is closed. Reopen the period before reopening {ledger.Label().ToLowerInvariant()}.");
        if (!IsClosedFor(ledger))
            throw new DomainException("subledger_open", $"{ledger.Label()} is already open for {Name}.");
        var why = Guard.Required(reason, "Reason for reopening", 500);
        ClosedSubledgers &= ~ledger;
        return PeriodStatusChange.Record(this, PeriodStatus.Closed, PeriodStatus.Open, userId, why, now, ledger);
    }

    private static void EnsureSingle(Subledger ledger)
    {
        if (!Subledgers.Each.Contains(ledger))
            throw new DomainException("validation", "Choose one sub-ledger: Receivables, Payables, Cash or FixedAssets.");
    }

    /// <summary>
    /// Reopening is a controlled exception: it always needs a reason, which is kept with the audit record.
    /// The sub-ledgers stay closed, so an adjustment does not reopen invoicing or payments; reopen those separately.
    /// </summary>
    public PeriodStatusChange Reopen(string userId, string reason, DateTimeOffset now)
    {
        if (Status == PeriodStatus.Open)
            throw new DomainException("period_open", $"Period {Name} is already open.");
        var why = Guard.Required(reason, "Reason for reopening", 500);
        Status = PeriodStatus.Open;
        return PeriodStatusChange.Record(this, PeriodStatus.Closed, PeriodStatus.Open, userId, why, now);
    }
}
