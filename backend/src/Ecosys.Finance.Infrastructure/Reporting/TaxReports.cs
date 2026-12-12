using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Migration;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Reporting;

/// <summary>Taxable value and VAT for one tax code, in base currency. Credit notes are already netted off.</summary>
public sealed record VatReturnLine(Guid TaxCodeId, string Code, string Name, VatTreatment Treatment, decimal TaxableValue, decimal Vat);

/// <summary>
/// The VAT return for a period (KRA VAT3), from posted documents dated in it. Documents voided after the period stay in it;
/// a document voided in the period that was dated earlier comes off as an adjustment. Migrated opening items are excluded,
/// as they were declared under the old system. The general ledger movement on the VAT accounts is shown as a check; it leaves
/// out VAT settlements, which clear the accounts, and the migrated opening balances.
/// </summary>
public sealed record VatReturn(
    Guid CompanyId,
    string Currency,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<VatReturnLine> Sales,
    IReadOnlyList<VatReturnLine> Purchases,
    decimal OutputVat,
    decimal InputVat,
    decimal WithholdingVatCredits,
    decimal NetVatPayable,
    decimal LedgerOutputVat,
    decimal LedgerInputVat);

/// <summary>One invoice or credit note line in the iTax VAT3 schedules (sales section B, purchases section F).</summary>
public sealed record VatScheduleRow(
    Guid DocumentId,
    string Type,
    string? PartyPin,
    string PartyName,
    string? Number,
    DateOnly Date,
    string TaxCode,
    decimal TaxableValue,
    decimal Vat,
    string? OriginalNumber,
    DateOnly? OriginalDate);

public sealed record WithholdingRow(
    Guid WithholdingId,
    Guid SettlementId,
    TradeLedger Ledger,
    string Direction,
    TaxKind Kind,
    string TaxCode,
    string PartyName,
    string? PartyPin,
    string? SettlementNumber,
    DateOnly Date,
    decimal Amount,
    decimal BaseAmount,
    string Currency,
    string? CertificateNumber);

/// <summary>
/// Withholding certificates: issued to suppliers for tax the company deducted (payable to KRA), and received from customers
/// for tax they deducted (a credit the company claims). A row without a certificate number is still to be issued or chased.
/// </summary>
public sealed record WithholdingRegister(
    Guid CompanyId,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<WithholdingRow> Rows,
    decimal DeductedFromSuppliers,
    decimal DeductedByCustomers,
    int MissingCertificates);

public sealed class TaxReports(FinanceDbContext db, CompanyContext companies)
{
    public async Task<VatReturn> VatReturnAsync(Guid companyId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var rows = await ScheduleAsync(companyId, from, to, null, ct);
        var taxes = await db.TaxCodes.AsNoTracking().Where(t => t.CompanyId == companyId && t.Kind == TaxKind.Vat).ToDictionaryAsync(t => t.Id, ct);

        List<VatReturnLine> Summarise(TradeLedger ledger) => rows
            .Where(r => r.Ledger == ledger)
            .GroupBy(r => r.TaxCodeId)
            .Select(g => new VatReturnLine(g.Key, taxes[g.Key].Code, taxes[g.Key].Name, taxes[g.Key].VatTreatment!.Value,
                g.Sum(r => r.Row.TaxableValue), g.Sum(r => r.Row.Vat)))
            .OrderBy(l => l.Treatment).ThenBy(l => l.Code)
            .ToList();
        var sales = Summarise(TradeLedger.Receivables);
        var purchases = Summarise(TradeLedger.Payables);
        var output = sales.Sum(l => l.Vat);
        // Exempt purchases carry no claimable VAT.
        var input = purchases.Where(l => l.Treatment != VatTreatment.Exempt).Sum(l => l.Vat);

        var credits = (await WithholdingRowsAsync(companyId, from, to, ct))
            .Where(w => w.Ledger == TradeLedger.Receivables && w.Kind == TaxKind.WithholdingVat)
            .Sum(w => w.BaseAmount);

        var outputAccounts = taxes.Values.Select(t => t.SalesAccountId).OfType<Guid>().Distinct().ToList();
        var inputAccounts = taxes.Values.Select(t => t.PurchaseAccountId).OfType<Guid>().Distinct().ToList();
        var balances = await LedgerMovementAsync(companyId, from, to, outputAccounts.Concat(inputAccounts).Distinct().ToList(), ct);
        return new VatReturn(companyId, company.BaseCurrency, from, to, sales, purchases, output, input, credits, output - input - credits,
            -outputAccounts.Sum(a => balances.GetValueOrDefault(a)), inputAccounts.Sum(a => balances.GetValueOrDefault(a)));
    }

    /// <summary>
    /// Net debit movement on the VAT accounts in the period, leaving out what is not the period's own VAT: VAT settlements
    /// (and their reversals), which clear the accounts, the migration's opening balances, and year-end closing.
    /// </summary>
    private async Task<Dictionary<Guid, decimal>> LedgerMovementAsync(Guid companyId, DateOnly start, DateOnly end, List<Guid> accounts, CancellationToken ct)
    {
        var openingKey = ImportService.OpeningBalancesKey(companyId);
        var settlementJournals = db.VatSettlements.Where(s => s.CompanyId == companyId && s.JournalId != null).Select(s => s.JournalId!.Value)
            .Concat(db.VatSettlements.Where(s => s.CompanyId == companyId && s.ReversalJournalId != null).Select(s => s.ReversalJournalId!.Value));
        return await (
                from line in db.JournalLines.AsNoTracking()
                join journal in db.JournalEntries on line.JournalEntryId equals journal.Id
                where line.CompanyId == companyId && journal.CompanyId == companyId && line.IsPosted
                      && line.EntryDate >= start && line.EntryDate <= end && accounts.Contains(line.AccountId)
                      && journal.Type != JournalType.Closing
                      && (journal.IdempotencyKey == null || journal.IdempotencyKey != openingKey)
                      && !settlementJournals.Contains(journal.Id)
                group line by line.AccountId into g
                select new { AccountId = g.Key, Movement = g.Sum(l => l.BaseDebit - l.BaseCredit) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Movement, ct);
    }

    /// <summary>The sales or purchases schedule for iTax, one row per document and VAT code.</summary>
    public async Task<List<VatScheduleRow>> VatScheduleAsync(Guid companyId, TradeLedger ledger, DateOnly from, DateOnly to, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return (await ScheduleAsync(companyId, from, to, ledger, ct)).Select(r => r.Row).ToList();
    }

    public async Task<WithholdingRegister> WithholdingRegisterAsync(Guid companyId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var rows = await WithholdingRowsAsync(companyId, from, to, ct);
        return new WithholdingRegister(companyId, from, to, rows,
            rows.Where(r => r.Ledger == TradeLedger.Payables).Sum(r => r.BaseAmount),
            rows.Where(r => r.Ledger == TradeLedger.Receivables).Sum(r => r.BaseAmount),
            rows.Count(r => r.CertificateNumber is null));
    }

    /// <summary>Records the KRA certificate number for a withholding, once it is issued or received.</summary>
    public async Task<WithholdingRow> RecordCertificateAsync(Guid companyId, Guid withholdingId, string certificateNumber, CancellationToken ct)
    {
        var withholding = await (
                from w in db.SettlementWithholdings
                join s in db.Settlements on w.SettlementId equals s.Id
                where w.Id == withholdingId && s.CompanyId == companyId
                select w)
            .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException("Withholding", withholdingId);
        withholding.RecordCertificate(certificateNumber);
        await db.SaveChangesAsync(ct);
        var row = (await WithholdingRowsAsync(companyId, null, null, ct, withholdingId)).Single();
        return row;
    }

    private sealed record Scheduled(TradeLedger Ledger, Guid TaxCodeId, VatScheduleRow Row);

    private async Task<List<Scheduled>> ScheduleAsync(Guid companyId, DateOnly from, DateOnly to, TradeLedger? ledger, CancellationToken ct)
    {
        if (from > to) throw new DomainException("validation", "The start date must not be after the end date.");
        var company = await companies.GetAsync(companyId, ct);
        var currencies = await companies.CurrenciesAsync(company, ct);

        // In the period: posted (or voided only after it) and dated in it. Adjustment: dated earlier but voided in it.
        var documents = await db.TradeDocuments.AsNoTracking()
            .Include(d => d.Lines)
            .Where(d => d.CompanyId == companyId && d.ImportBatchId == null && (ledger == null || d.Ledger == ledger)
                && ((d.Date >= from && d.Date <= to && (d.Status == DocumentStatus.Posted || (d.Status == DocumentStatus.Voided && d.VoidDate > to)))
                    || (d.Status == DocumentStatus.Voided && d.Date < from && d.VoidDate >= from && d.VoidDate <= to)))
            .AsSplitQuery()
            .ToListAsync(ct);
        var partyIds = documents.Select(d => d.PartyId).Distinct().ToList();
        var parties = await db.Parties.AsNoTracking().Where(p => partyIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var originalIds = documents.Where(d => d.OriginalDocumentId != null).Select(d => d.OriginalDocumentId!.Value).Distinct().ToList();
        var originals = await db.TradeDocuments.AsNoTracking().Where(d => originalIds.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id, d => new { d.Number, d.Reference, d.Date }, ct);
        var vatCodes = await db.TaxCodes.AsNoTracking().Where(t => t.CompanyId == companyId && t.Kind == TaxKind.Vat)
            .ToDictionaryAsync(t => t.Id, t => t.Code, ct);

        var result = new List<Scheduled>();
        foreach (var d in documents.OrderBy(d => d.Date).ThenBy(d => d.Number, StringComparer.Ordinal))
        {
            var reversed = d.Status == DocumentStatus.Voided && d.Date < from;
            var sign = (d.Kind == TradeDocumentKind.CreditNote ? -1m : 1m) * (reversed ? -1m : 1m);
            var party = parties[d.PartyId];
            // A bill is identified by the supplier's own invoice number.
            var number = d.Ledger == TradeLedger.Payables ? d.Reference ?? d.Number : d.Number;
            var original = d.OriginalDocumentId is { } o && originals.TryGetValue(o, out var orig) ? orig : null;
            var type = (d.Ledger, d.Kind) switch
            {
                (TradeLedger.Receivables, TradeDocumentKind.Invoice) => "Invoice",
                (TradeLedger.Payables, TradeDocumentKind.Invoice) => "Bill",
                (_, TradeDocumentKind.DebitNote) => "Debit note",
                _ => "Credit note",
            };
            if (reversed) type += " (voided)";

            foreach (var g in d.Lines.Where(l => l.TaxCodeId is { } t && vatCodes.ContainsKey(t)).GroupBy(l => l.TaxCodeId!.Value))
            {
                var taxable = Money.Round(g.Sum(l => l.NetAmount) * d.ExchangeRate, currencies.BaseDecimals);
                var vat = Money.Round(g.Sum(l => l.TaxAmount) * d.ExchangeRate, currencies.BaseDecimals);
                result.Add(new Scheduled(d.Ledger, g.Key, new VatScheduleRow(d.Id, type, party.TaxPin, party.Name, number, d.Date,
                    vatCodes[g.Key], sign * taxable, sign * vat,
                    original is null ? null : d.Ledger == TradeLedger.Payables ? original.Reference ?? original.Number : original.Number,
                    original?.Date)));
            }
        }
        if (ledger is null or TradeLedger.Payables)
        {
            // Input VAT on staff expense claims, by eTIMS receipt, in the period the claim was posted.
            var claims = await db.ExpenseClaims.AsNoTracking()
                .Where(c => c.CompanyId == companyId && c.PostingDate >= from && c.PostingDate <= to
                            && (c.Status == Domain.Claims.ExpenseClaimStatus.Posted || c.Status == Domain.Claims.ExpenseClaimStatus.Paid))
                .ToListAsync(ct);
            foreach (var c in claims.OrderBy(c => c.PostingDate).ThenBy(c => c.Number, StringComparer.Ordinal))
            {
                foreach (var l in c.Lines.Where(l => l.TaxCodeId is { } t && vatCodes.ContainsKey(t)))
                {
                    result.Add(new Scheduled(TradeLedger.Payables, l.TaxCodeId!.Value, new VatScheduleRow(c.Id, "Expense claim", l.SupplierPin,
                        l.Merchant ?? c.ClaimantName, l.EtimsInvoiceNumber, l.Date, vatCodes[l.TaxCodeId.Value], l.Net, l.TaxAmount, null, null)));
                }
            }
        }
        return result;
    }

    private async Task<List<WithholdingRow>> WithholdingRowsAsync(Guid companyId, DateOnly? from, DateOnly? to, CancellationToken ct, Guid? onlyId = null)
    {
        var company = await companies.GetAsync(companyId, ct);
        var currencies = await companies.CurrenciesAsync(company, ct);
        var rows = await (
                from w in db.SettlementWithholdings
                join s in db.Settlements on w.SettlementId equals s.Id
                join t in db.TaxCodes on w.TaxCodeId equals t.Id
                join p in db.Parties on s.PartyId equals p.Id
                where s.CompanyId == companyId && (s.Status == DocumentStatus.Posted || (s.Status == DocumentStatus.Voided && to != null && s.VoidDate > to))
                    && (@from == null || s.Date >= @from) && (to == null || s.Date <= to) && (onlyId == null || w.Id == onlyId)
                orderby s.Date, s.Number
                select new { w.Id, SettlementId = s.Id, s.Ledger, t.Kind, t.Code, p.Name, p.TaxPin, s.Number, s.Date, w.Amount, s.ExchangeRate, s.CurrencyCode, w.CertificateNumber })
            .ToListAsync(ct);
        return rows.Select(r => new WithholdingRow(r.Id, r.SettlementId, r.Ledger,
            r.Ledger == TradeLedger.Payables ? "Issued to supplier" : "Received from customer",
            r.Kind, r.Code, r.Name, r.TaxPin, r.Number, r.Date, r.Amount, Money.Round(r.Amount * r.ExchangeRate, currencies.BaseDecimals),
            r.CurrencyCode, r.CertificateNumber)).ToList();
    }
}
