using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Tax;

/// <summary>
/// Clears a VAT period's output VAT, input VAT and withholding VAT credits, as the return declares them, into the
/// amount owed to (or claimable from) KRA on one liability account. Paying KRA is then an ordinary payment from that
/// account. One live settlement per period: reversing it frees the period to be settled again.
/// </summary>
public sealed class VatSettlement : ITenantOwned
{
    private VatSettlement() { }

    public VatSettlement(Guid companyId, DateOnly from, DateOnly to, DateOnly date, decimal outputVat, decimal inputVat,
        decimal withholdingVatCredits, Guid payableAccountId, string userId, DateTimeOffset now)
    {
        from = Guard.Date(from, "The start of the period");
        to = Guard.Date(to, "The end of the period");
        date = Guard.Date(date, "The settlement date");
        if (from > to) throw new DomainException("validation", "The start date must not be after the end date.");
        if (date < to) throw new DomainException("validation", "VAT can be settled only on or after the last day of the period.");
        Id = Guid.NewGuid();
        CompanyId = companyId;
        PeriodFrom = from;
        PeriodTo = to;
        Date = date;
        OutputVat = outputVat;
        InputVat = inputVat;
        WithholdingVatCredits = withholdingVatCredits;
        NetVatPayable = outputVat - inputVat - withholdingVatCredits;
        PayableAccountId = payableAccountId;
        SettledBy = userId;
        SettledAt = now;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public DateOnly PeriodFrom { get; private set; }
    public DateOnly PeriodTo { get; private set; }
    public DateOnly Date { get; private set; }
    public decimal OutputVat { get; private set; }
    public decimal InputVat { get; private set; }
    public decimal WithholdingVatCredits { get; private set; }

    /// <summary>Owed to KRA when positive; a credit to carry forward when negative.</summary>
    public decimal NetVatPayable { get; private set; }

    public Guid PayableAccountId { get; private set; }
    public Guid? JournalId { get; private set; }
    public Guid? ReversalJournalId { get; private set; }
    public string? ReversalReason { get; private set; }
    public string SettledBy { get; private set; } = null!;
    public DateTimeOffset SettledAt { get; private set; }

    public bool IsReversed => ReversalJournalId is not null;

    public bool Overlaps(DateOnly from, DateOnly to) => PeriodFrom <= to && from <= PeriodTo;

    public void Posted(Guid journalId) => JournalId = journalId;

    public void Reversed(Guid reversalJournalId, string reason)
    {
        if (IsReversed) throw new ConflictException("already_reversed", "This VAT settlement has already been reversed.");
        ReversalJournalId = reversalJournalId;
        ReversalReason = Guard.Required(reason, "A reason", 500);
    }
}
