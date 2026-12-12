using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;

namespace Ecosys.Finance.Domain.Trade;

public enum AllocationSource
{
    Settlement,
    CreditNote,
}

/// <summary>
/// Settles part of an invoice or bill with a receipt, payment or credit note. When the two were posted at
/// different exchange rates, the base-currency difference is a realised exchange gain or loss.
/// </summary>
public sealed class Allocation : ITenantOwned
{
    private Allocation() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public TradeLedger Ledger { get; private set; }
    public Guid PartyId { get; private set; }
    public AllocationSource SourceType { get; private set; }
    public Guid SourceId { get; private set; }
    public Guid TargetDocumentId { get; private set; }
    public DateOnly Date { get; private set; }
    public decimal Amount { get; private set; }
    public decimal TargetBase { get; private set; }
    public decimal SourceBase { get; private set; }

    /// <summary>Net debit left on the control account by this allocation; cleared to exchange gain or loss.</summary>
    public decimal ExchangeDifference { get; private set; }

    public Guid? ExchangeJournalId { get; private set; }
    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Set when the allocation is undone. The row stays, so the history is complete.</summary>
    public DateOnly? ReversedDate { get; private set; }

    public string? ReversedBy { get; private set; }
    public DateTimeOffset? ReversedAt { get; private set; }
    public bool IsReversed => ReversedDate is not null;

    public static Allocation Apply(Settlement source, TradeDocument target, decimal amount, DateOnly date, int baseDecimals, string userId, DateTimeOffset now)
    {
        EnsureMatch(source.Ledger, source.PartyId, source.CurrencyCode, target);
        if (!target.Kind.IsCharge())
            throw new DomainException("validation", "Receipts and payments settle invoices, bills and debit notes, not credit notes.");
        EnsureSameControl(source.ControlAccountId, target);
        var targetBase = target.Allocate(amount, baseDecimals);
        var sourceBase = source.Allocate(amount, baseDecimals);
        return Create(source.CompanyId, source.Ledger, source.PartyId, AllocationSource.Settlement, source.Id, target, amount, date, targetBase, sourceBase, userId, now);
    }

    public static Allocation Apply(TradeDocument creditNote, TradeDocument target, decimal amount, DateOnly date, int baseDecimals, string userId, DateTimeOffset now)
    {
        if (creditNote.Kind != TradeDocumentKind.CreditNote)
            throw new DomainException("validation", "Only a credit note can be allocated to an invoice.");
        EnsureMatch(creditNote.Ledger, creditNote.PartyId, creditNote.CurrencyCode, target);
        if (!target.Kind.IsCharge())
            throw new DomainException("validation", "A credit note settles an invoice, bill or debit note.");
        EnsureSameControl(creditNote.ControlAccountId, target);
        var targetBase = target.Allocate(amount, baseDecimals);
        var sourceBase = creditNote.Allocate(amount, baseDecimals);
        return Create(creditNote.CompanyId, creditNote.Ledger, creditNote.PartyId, AllocationSource.CreditNote, creditNote.Id, target, amount, date, targetBase, sourceBase, userId, now);
    }

    /// <summary>
    /// The journal that clears a realised exchange difference from the control account, or none when the
    /// rates were equal. All lines are in base currency.
    /// </summary>
    public IReadOnlyList<JournalLineSpec> ExchangeJournal(Guid controlAccountId, Guid exchangeAccountId, string baseCurrency)
    {
        var d = ExchangeDifference;
        if (d == 0) return [];
        var amount = Math.Abs(d);
        // d > 0: the control account still holds a debit, so credit it and take the loss (or reduced gain) to exchange.
        return d > 0
            ?
            [
                new JournalLineSpec(controlAccountId, 0m, amount, baseCurrency, 1m, null, "Realised exchange difference"),
                new JournalLineSpec(exchangeAccountId, amount, 0m, baseCurrency, 1m, null, "Realised exchange difference"),
            ]
            :
            [
                new JournalLineSpec(controlAccountId, amount, 0m, baseCurrency, 1m, null, "Realised exchange difference"),
                new JournalLineSpec(exchangeAccountId, 0m, amount, baseCurrency, 1m, null, "Realised exchange difference"),
            ];
    }

    public void SetExchangeJournal(Guid journalId) => ExchangeJournalId = journalId;

    /// <summary>Undoes a receipt or payment allocation, so either side can be reallocated or voided.</summary>
    public void Reverse(Settlement source, TradeDocument target, DateOnly date, string userId, DateTimeOffset now)
    {
        if (SourceType != AllocationSource.Settlement || source.Id != SourceId || target.Id != TargetDocumentId)
            throw new InvalidOperationException("The documents do not match this allocation.");
        ReverseCore(date, userId, now);
        source.Deallocate(Amount, SourceBase);
        target.Deallocate(Amount, TargetBase);
    }

    /// <summary>Undoes a credit note allocation.</summary>
    public void Reverse(TradeDocument creditNote, TradeDocument target, DateOnly date, string userId, DateTimeOffset now)
    {
        if (SourceType != AllocationSource.CreditNote || creditNote.Id != SourceId || target.Id != TargetDocumentId)
            throw new InvalidOperationException("The documents do not match this allocation.");
        ReverseCore(date, userId, now);
        creditNote.Deallocate(Amount, SourceBase);
        target.Deallocate(Amount, TargetBase);
    }

    private void ReverseCore(DateOnly date, string userId, DateTimeOffset now)
    {
        if (IsReversed)
            throw new ConflictException("already_reversed", "This allocation has already been reversed.");
        if (date < Date)
            throw new DomainException("validation", "An allocation cannot be reversed before its own date.");
        ReversedDate = date;
        ReversedBy = userId;
        ReversedAt = now;
    }

    private static Allocation Create(Guid companyId, TradeLedger ledger, Guid partyId, AllocationSource sourceType, Guid sourceId,
        TradeDocument target, decimal amount, DateOnly date, decimal targetBase, decimal sourceBase, string userId, DateTimeOffset now)
    {
        if (date < target.Date)
            throw new DomainException("validation", "An allocation cannot be dated before the document it settles.");

        // Receivables: the invoice put targetBase on the control account as a debit; the receipt took sourceBase off.
        // Payables: the bill put targetBase on as a credit; the payment took sourceBase off.
        var residual = targetBase - sourceBase;
        return new Allocation
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Ledger = ledger,
            PartyId = partyId,
            SourceType = sourceType,
            SourceId = sourceId,
            TargetDocumentId = target.Id,
            Date = date,
            Amount = amount,
            TargetBase = targetBase,
            SourceBase = sourceBase,
            ExchangeDifference = ledger == TradeLedger.Receivables ? residual : -residual,
            CreatedBy = userId,
            CreatedAt = now,
        };
    }

    private static void EnsureSameControl(Guid? sourceControl, TradeDocument target)
    {
        if (sourceControl != target.ControlAccountId)
            throw new DomainException("control_account_mismatch", $"Document {target.Number} was posted to a different control account.");
    }

    private static void EnsureMatch(TradeLedger ledger, Guid partyId, string currency, TradeDocument target)
    {
        if (target.Ledger != ledger || target.PartyId != partyId)
            throw new DomainException("validation", $"Document {target.Number} belongs to a different {ledger.PartyName().ToLowerInvariant()}.");
        if (target.CurrencyCode != currency)
            throw new DomainException("validation", $"Document {target.Number} is in {target.CurrencyCode}, not {currency}.");
    }
}
