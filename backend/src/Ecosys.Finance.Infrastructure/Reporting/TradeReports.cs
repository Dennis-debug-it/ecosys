using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Reporting;

/// <summary>Amounts by days past due. Unapplied credits (credit notes, unallocated receipts or payments) are shown apart.</summary>
public sealed record AgeingBuckets(decimal Current, decimal Days1To30, decimal Days31To60, decimal Days61To90, decimal Over90, decimal Unapplied)
{
    public static readonly AgeingBuckets Zero = new(0, 0, 0, 0, 0, 0);
    public decimal Balance => Current + Days1To30 + Days31To60 + Days61To90 + Over90 - Unapplied;

    public AgeingBuckets Add(AgeingBuckets o) => new(Current + o.Current, Days1To30 + o.Days1To30, Days31To60 + o.Days31To60,
        Days61To90 + o.Days61To90, Over90 + o.Over90, Unapplied + o.Unapplied);

    public static AgeingBuckets For(int daysOverdue, decimal amount) => daysOverdue switch
    {
        <= 0 => Zero with { Current = amount },
        <= 30 => Zero with { Days1To30 = amount },
        <= 60 => Zero with { Days31To60 = amount },
        <= 90 => Zero with { Days61To90 = amount },
        _ => Zero with { Over90 = amount },
    };
}

public sealed record AgeingItem(Guid Id, string Type, string? Number, string? Reference, DateOnly Date, DateOnly DueDate, int DaysOverdue, decimal Outstanding, decimal BaseOutstanding);

public sealed record AgeingRow(Guid PartyId, string Code, string Name, string CurrencyCode, AgeingBuckets Amounts, decimal BaseBalance, IReadOnlyList<AgeingItem>? Items);

public sealed record AgeingReport(Guid CompanyId, TradeLedger Ledger, DateOnly AsOf, string BaseCurrency, IReadOnlyList<AgeingRow> Rows, AgeingBuckets BaseTotals);

public sealed record PartyStatementLine(DateOnly Date, string Type, string? Number, string? Reference, decimal Debit, decimal Credit, decimal Balance);

public sealed record PartyStatement(Guid PartyId, string Code, string Name, string CurrencyCode, DateOnly From, DateOnly To,
    decimal OpeningBalance, IReadOnlyList<PartyStatementLine> Lines, decimal ClosingBalance, AgeingBuckets Ageing);

/// <summary>
/// Revaluation is the unrealised exchange adjustment posted to the control account at a period end (and reversed the
/// next day). It explains part of the general ledger balance that the sub-ledger, at historical rates, does not carry.
/// </summary>
public sealed record ControlReconciliationRow(Guid AccountId, string AccountCode, string AccountName, decimal SubLedger, decimal GeneralLedger, decimal Difference, decimal Revaluation = 0m);

public sealed record ControlReconciliation(Guid CompanyId, TradeLedger Ledger, DateOnly AsOf, IReadOnlyList<ControlReconciliationRow> Rows, bool IsReconciled);

/// <summary>
/// Ageing, party statements and the sub-ledger to control account reconciliation, all as at any date: a
/// document voided or an allocation reversed after that date still counts as it stood on it.
/// </summary>
public sealed class TradeReports(FinanceDbContext db, CompanyContext companies, FinancialStatements statements)
{
    public async Task<AgeingReport> AgeingAsync(Guid companyId, TradeLedger ledger, DateOnly asOf, Guid? partyId, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var snapshot = await SnapshotAsync(companyId, ledger, asOf, partyId, ct);
        var parties = await db.Parties.AsNoTracking().Where(p => p.CompanyId == companyId && p.Ledger == ledger)
            .Where(p => partyId == null || p.Id == partyId).ToDictionaryAsync(p => p.Id, ct);

        var rows = new List<AgeingRow>();
        var totals = AgeingBuckets.Zero;
        foreach (var group in snapshot.GroupBy(i => i.PartyId))
        {
            var party = parties[group.Key];
            var amounts = AgeingBuckets.Zero;
            foreach (var item in group)
            {
                amounts = amounts.Add(item.Buckets(asOf, i => i.Outstanding));
                totals = totals.Add(item.Buckets(asOf, i => i.BaseOutstanding));
            }
            var items = partyId is null ? null : group.OrderBy(i => i.DueDate).Select(i => i.ToItem(asOf)).ToList();
            rows.Add(new AgeingRow(party.Id, party.Code, party.Name, party.CurrencyCode, amounts, group.Sum(i => i.SignedBase), items));
        }

        return new AgeingReport(companyId, ledger, asOf, company.BaseCurrency, rows.OrderBy(r => r.Code).ToList(), totals);
    }

    public async Task<PartyStatement> StatementAsync(Guid companyId, TradeLedger ledger, Guid partyId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from) throw new DomainException("validation", "The statement end date is before its start.");
        var party = await db.Parties.AsNoTracking().SingleOrDefaultAsync(p => p.Id == partyId && p.CompanyId == companyId && p.Ledger == ledger, ct)
            ?? throw new NotFoundException(ledger.PartyName(), partyId);

        var documents = await db.TradeDocuments.AsNoTracking()
            .Where(d => d.PartyId == partyId && d.Number != null && d.Date <= to && (d.Status == DocumentStatus.Posted || d.Status == DocumentStatus.Voided))
            .ToListAsync(ct);
        var settlements = await db.Settlements.AsNoTracking()
            .Where(s => s.PartyId == partyId && s.Number != null && s.Date <= to && (s.Status == DocumentStatus.Posted || s.Status == DocumentStatus.Voided))
            .ToListAsync(ct);

        // Each event raises (+) or lowers (-) what the party owes us, or what we owe the supplier.
        var events = new List<(DateOnly Date, string Type, string? Number, string? Reference, decimal Amount)>();
        foreach (var d in documents)
        {
            var sign = d.Kind.IsCharge() ? 1m : -1m;
            var name = DocumentType(ledger, d.Kind);
            events.Add((d.Date, name, d.Number, d.Reference, sign * d.Total));
            if (d.VoidDate is { } v && v <= to) events.Add((v, $"{name} voided", d.Number, d.VoidReason, -sign * d.Total));
        }
        foreach (var s in settlements)
        {
            var name = ledger == TradeLedger.Receivables ? "Receipt" : "Payment";
            events.Add((s.Date, name, s.Number, s.Reference, -s.Total));
            if (s.VoidDate is { } v && v <= to) events.Add((v, $"{name} voided", s.Number, s.VoidReason, s.Total));
        }

        var opening = events.Where(e => e.Date < from).Sum(e => e.Amount);
        var running = opening;
        var lines = new List<PartyStatementLine>();
        foreach (var e in events.Where(e => e.Date >= from).OrderBy(e => e.Date).ThenBy(e => e.Number, StringComparer.Ordinal))
        {
            running += e.Amount;
            lines.Add(new PartyStatementLine(e.Date, e.Type, e.Number, e.Reference, Math.Max(e.Amount, 0), Math.Max(-e.Amount, 0), running));
        }

        var ageing = (await SnapshotAsync(companyId, ledger, to, partyId, ct))
            .Aggregate(AgeingBuckets.Zero, (a, i) => a.Add(i.Buckets(to, x => x.Outstanding)));
        return new PartyStatement(party.Id, party.Code, party.Name, party.CurrencyCode, from, to, opening, lines, running, ageing);
    }

    /// <summary>
    /// Open items in base currency per control account against that account's general ledger balance.
    /// They agree unless something was posted to the control account outside the sub-ledger.
    /// </summary>
    public async Task<ControlReconciliation> ReconcileAsync(Guid companyId, TradeLedger ledger, DateOnly asOf, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var snapshot = await SnapshotAsync(companyId, ledger, asOf, null, ct);
        var subLedger = snapshot.GroupBy(i => i.ControlAccountId).ToDictionary(g => g.Key, g => g.Sum(i => i.SignedBase));

        var partyControls = await db.Parties.AsNoTracking().Where(p => p.CompanyId == companyId && p.Ledger == ledger)
            .Select(p => p.ControlAccountId).Distinct().ToListAsync(ct);
        var accountIds = subLedger.Keys.Union(partyControls).ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var balances = await statements.BalancesAsync(companyId, null, asOf, excludeClosing: false, ct);
        var revaluation = await RevaluationBalancesAsync(companyId, accountIds, asOf, ct);

        // Receivables are debit balances; payables are credit balances, shown positive.
        var sign = ledger == TradeLedger.Receivables ? 1m : -1m;
        var rows = accountIds.Select(id =>
        {
            var sub = subLedger.GetValueOrDefault(id);
            var gl = sign * balances.GetValueOrDefault(id);
            var reval = sign * revaluation.GetValueOrDefault(id);
            return new ControlReconciliationRow(id, accounts[id].Code, accounts[id].Name, sub, gl, gl - sub - reval, reval);
        }).OrderBy(r => r.AccountCode).ToList();
        return new ControlReconciliation(companyId, ledger, asOf, rows, rows.All(r => r.Difference == 0));
    }

    /// <summary>Net debit posted to each account by revaluation journals and their reversals up to the date.</summary>
    private async Task<Dictionary<Guid, decimal>> RevaluationBalancesAsync(Guid companyId, List<Guid> accountIds, DateOnly asOf, CancellationToken ct)
    {
        var prefix = Services.Ledger.RevaluationService.KeyPrefix;
        // Start from the few revaluation journals (found by their idempotency key) and their reversals, then read only their
        // lines; the control accounts themselves hold a line for every document and settlement.
        var revaluations = db.JournalEntries.Where(j => j.CompanyId == companyId && j.IdempotencyKey != null && j.IdempotencyKey.StartsWith(prefix))
            .Select(j => j.Id);
        var journalIds = await db.JournalEntries
            .Where(j => j.CompanyId == companyId && j.Status == Domain.Journals.JournalStatus.Posted && j.EntryDate <= asOf
                && (revaluations.Contains(j.Id) || (j.ReversesJournalId != null && revaluations.Contains(j.ReversesJournalId.Value))))
            .Select(j => j.Id)
            .ToListAsync(ct);
        if (journalIds.Count == 0) return [];
        return await (
                from line in db.JournalLines
                where journalIds.Contains(line.JournalEntryId) && line.CompanyId == companyId && accountIds.Contains(line.AccountId)
                group line by line.AccountId into g
                select new { g.Key, Net = g.Sum(l => l.BaseDebit - l.BaseCredit) })
            .ToDictionaryAsync(x => x.Key, x => x.Net, ct);
    }

    private static string DocumentType(TradeLedger ledger, TradeDocumentKind kind) => (ledger, kind) switch
    {
        (TradeLedger.Receivables, TradeDocumentKind.Invoice) => "Invoice",
        (TradeLedger.Payables, TradeDocumentKind.Invoice) => "Bill",
        (_, TradeDocumentKind.DebitNote) => "Debit note",
        _ => "Credit note",
    };

    /// <summary>Every item open at the date, with what was outstanding on it then.</summary>
    internal async Task<List<OpenItem>> SnapshotAsync(Guid companyId, TradeLedger ledger, DateOnly asOf, Guid? partyId, CancellationToken ct)
    {
        var documents = await db.TradeDocuments.AsNoTracking()
            .Where(d => d.CompanyId == companyId && d.Ledger == ledger && d.Date <= asOf && (partyId == null || d.PartyId == partyId)
                && (d.Status == DocumentStatus.Posted || (d.Status == DocumentStatus.Voided && d.VoidDate > asOf)))
            .Select(d => new { d.Id, d.PartyId, d.Kind, d.Number, d.Reference, d.Date, d.DueDate, d.Total, d.BaseTotal, d.CurrencyCode, ControlAccountId = d.ControlAccountId!.Value })
            .ToListAsync(ct);
        var settlements = await db.Settlements.AsNoTracking()
            .Where(s => s.CompanyId == companyId && s.Ledger == ledger && s.Date <= asOf && (partyId == null || s.PartyId == partyId)
                && (s.Status == DocumentStatus.Posted || (s.Status == DocumentStatus.Voided && s.VoidDate > asOf)))
            .Select(s => new { s.Id, s.PartyId, s.Number, s.Reference, s.Date, Total = s.CashAmount + s.WithholdingAmount, s.BaseTotal, s.CurrencyCode, ControlAccountId = s.ControlAccountId!.Value })
            .ToListAsync(ct);
        var allocations = await db.Allocations.AsNoTracking()
            .Where(a => a.CompanyId == companyId && a.Ledger == ledger && a.Date <= asOf && (partyId == null || a.PartyId == partyId)
                && (a.ReversedDate == null || a.ReversedDate > asOf))
            .Select(a => new { a.SourceId, a.TargetDocumentId, a.Amount, a.SourceBase, a.TargetBase })
            .ToListAsync(ct);

        var applied = new Dictionary<Guid, (decimal Amount, decimal Base)>();
        void Apply(Guid id, decimal amount, decimal baseAmount)
        {
            var (a, b) = applied.GetValueOrDefault(id);
            applied[id] = (a + amount, b + baseAmount);
        }
        foreach (var a in allocations)
        {
            Apply(a.TargetDocumentId, a.Amount, a.TargetBase);
            Apply(a.SourceId, a.Amount, a.SourceBase);
        }

        var items = new List<OpenItem>();
        foreach (var d in documents)
        {
            var (amount, baseAmount) = applied.GetValueOrDefault(d.Id);
            if (d.Total == amount && d.BaseTotal == baseAmount) continue;
            items.Add(new OpenItem(d.Id, d.PartyId, d.ControlAccountId, DocumentType(ledger, d.Kind),
                d.Kind == TradeDocumentKind.CreditNote, d.Number, d.Reference, d.Date, d.DueDate, d.Total - amount, d.BaseTotal - baseAmount, d.CurrencyCode));
        }
        foreach (var s in settlements)
        {
            var (amount, baseAmount) = applied.GetValueOrDefault(s.Id);
            if (s.Total == amount && s.BaseTotal == baseAmount) continue;
            items.Add(new OpenItem(s.Id, s.PartyId, s.ControlAccountId, ledger == TradeLedger.Receivables ? "Receipt" : "Payment",
                true, s.Number, s.Reference, s.Date, s.Date, s.Total - amount, s.BaseTotal - baseAmount, s.CurrencyCode));
        }
        return items;
    }

    internal sealed record OpenItem(Guid Id, Guid PartyId, Guid ControlAccountId, string Type, bool IsCredit, string? Number, string? Reference,
        DateOnly Date, DateOnly DueDate, decimal Outstanding, decimal BaseOutstanding, string CurrencyCode)
    {
        public decimal SignedBase => IsCredit ? -BaseOutstanding : BaseOutstanding;
        public decimal SignedOutstanding => IsCredit ? -Outstanding : Outstanding;

        public AgeingBuckets Buckets(DateOnly asOf, Func<OpenItem, decimal> amount) =>
            IsCredit ? AgeingBuckets.Zero with { Unapplied = amount(this) } : AgeingBuckets.For(asOf.DayNumber - DueDate.DayNumber, amount(this));

        public AgeingItem ToItem(DateOnly asOf) => new(Id, Type, Number, Reference, Date, DueDate, Math.Max(asOf.DayNumber - DueDate.DayNumber, 0),
            IsCredit ? -Outstanding : Outstanding, SignedBase);
    }
}
