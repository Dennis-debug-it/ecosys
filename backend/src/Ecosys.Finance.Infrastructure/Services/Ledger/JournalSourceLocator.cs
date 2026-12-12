using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services.Trade;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Ledger;

/// <summary>The record a journal came from. Link is the web app route under the company, for drill-down.</summary>
public sealed record JournalSource(string EntityType, Guid EntityId, string Label, string Link);

/// <summary>
/// Finds the source record of a journal by following the journal references every sub-ledger keeps, so the general
/// ledger drills down to the invoice, payment, asset or claim behind each entry. A reversal leads to the source of
/// the journal it reverses.
/// </summary>
public sealed class JournalSourceLocator(FinanceDbContext db)
{
    public async Task<JournalSource?> FindAsync(Guid companyId, Guid journalId, CancellationToken ct)
    {
        var journal = await db.JournalEntries.AsNoTracking().Where(j => j.Id == journalId && j.CompanyId == companyId)
            .Select(j => new { j.Id, j.ReversesJournalId }).SingleOrDefaultAsync(ct)
            ?? throw new Domain.Common.NotFoundException("Journal", journalId);
        return await LocateAsync(companyId, journal.Id, ct)
               ?? (journal.ReversesJournalId is { } reversed ? await LocateAsync(companyId, reversed, ct) : null);
    }

    private async Task<JournalSource?> LocateAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        if (await db.TradeDocuments.AsNoTracking().Where(d => d.CompanyId == companyId && d.JournalId == id).SingleOrDefaultAsync(ct) is { } d)
            return new("document", d.Id, $"{TradeNaming.DocumentName(d.Ledger, d.Kind)} {d.Number}", TradeDocumentService.Link(d));
        if (await db.Settlements.AsNoTracking().Where(s => s.CompanyId == companyId && s.JournalId == id).SingleOrDefaultAsync(ct) is { } s)
            return new("settlement", s.Id, $"{TradeNaming.SettlementName(s.Ledger)} {s.Number}",
                s.Ledger == Domain.Trade.TradeLedger.Receivables ? $"/receipts/{s.Id}" : $"/payments/{s.Id}");
        if (await db.Allocations.AsNoTracking().Where(a => a.CompanyId == companyId && a.ExchangeJournalId == id)
                .Join(db.TradeDocuments, a => a.TargetDocumentId, t => t.Id, (a, t) => t).FirstOrDefaultAsync(ct) is { } target)
            return new("document", target.Id, $"Exchange difference on {target.Number}", TradeDocumentService.Link(target));
        if (await db.BankTransfers.AsNoTracking().Where(t => t.CompanyId == companyId && t.JournalId == id).SingleOrDefaultAsync(ct) is { } t)
            return new("bank-transfer", t.Id, $"Bank transfer {t.Number}", "/bank-transfers");
        if (await db.CashbookEntries.AsNoTracking().Where(c => c.CompanyId == companyId && c.JournalId == id).SingleOrDefaultAsync(ct) is { } c)
            return new("cashbook-entry", c.Id, $"Cashbook entry {c.Number}", $"/cashbook/{c.Id}");
        if (await db.MpesaTransactions.AsNoTracking().Where(m => m.CompanyId == companyId && m.SuspenseJournalId == id).SingleOrDefaultAsync(ct) is { } m)
            return new("mpesa-transaction", m.Id, $"M-Pesa receipt {m.TransId}", "/mpesa");
        if (await db.FixedAssets.AsNoTracking().Where(a => a.CompanyId == companyId && a.AcquisitionJournalId == id).SingleOrDefaultAsync(ct) is { } asset)
            return new("fixed-asset", asset.Id, $"Capitalisation of {asset.Number} {asset.Name}", $"/fixed-assets/{asset.Id}");
        var assetEvent = await (from e in db.AssetEvents.AsNoTracking()
                                join a in db.FixedAssets.AsNoTracking() on e.AssetId equals a.Id
                                where a.CompanyId == companyId && e.JournalEntryId == id
                                select new { a.Id, a.Number, a.Name, e.Type }).ToListAsync(ct);
        if (assetEvent.Count == 1)
            return new("fixed-asset", assetEvent[0].Id, $"{assetEvent[0].Type} of {assetEvent[0].Number} {assetEvent[0].Name}", $"/fixed-assets/{assetEvent[0].Id}");
        if (assetEvent.Count > 1)
            return new("depreciation-run", id, $"Depreciation of {assetEvent.Count} assets", "/fixed-assets/depreciation");
        if (await db.ExpenseClaims.AsNoTracking().Where(x => x.CompanyId == companyId && (x.JournalEntryId == id || x.PaymentJournalId == id))
                .SingleOrDefaultAsync(ct) is { } claim)
            return new("expense-claim", claim.Id, $"Expense claim {claim.Number}", $"/expense-claims/{claim.Id}");
        if (await db.IntegrationEvents.AsNoTracking().Where(e => e.CompanyId == companyId && e.JournalEntryId == id).SingleOrDefaultAsync(ct) is { } ev)
            return new("integration-event", ev.Id, $"{ev.Source} {ev.EventType} {ev.EventId}", $"/integration/events/{ev.Id}");
        if (await db.IntercompanyTransactions.AsNoTracking().Where(x => x.SourceJournalId == id || x.TargetJournalId == id).SingleOrDefaultAsync(ct) is { } ic)
            return new("intercompany", ic.Id, $"Intercompany {ic.Number}", $"/intercompany/{ic.Id}");
        if (await db.AllocationRuns.AsNoTracking().Where(r => r.CompanyId == companyId && (r.JournalId == id || r.ReversalJournalId == id)).SingleOrDefaultAsync(ct) is { } run)
            return new("allocation", run.RuleId, $"Overhead allocation {run.From:dd MMM} to {run.To:dd MMM yyyy}", $"/allocations/{run.RuleId}");
        if (await db.VatSettlements.AsNoTracking().Where(v => v.CompanyId == companyId && (v.JournalId == id || v.ReversalJournalId == id)).SingleOrDefaultAsync(ct) is { } vat)
            return new("vat-settlement", vat.Id, $"VAT settlement {vat.PeriodFrom:dd MMM} to {vat.PeriodTo:dd MMM yyyy}", "/tax/vat-return");
        if (await db.FiscalYears.AsNoTracking().Where(y => y.CompanyId == companyId && y.ClosingJournalId == id).SingleOrDefaultAsync(ct) is { } year)
            return new("fiscal-year", year.Id, $"Year-end close of {year.Name}", "/periods");
        return null;
    }
}
