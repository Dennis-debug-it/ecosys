using System.Globalization;
using System.IO.Compression;
using System.Text;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Ledger;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Reporting;

/// <summary>A posting to a tax account that did not come from the documents behind the return: a payment to KRA, a manual adjustment, VAT on a cashbook entry.</summary>
public sealed record TaxReconcilingItem(Guid JournalId, string? JournalNumber, DateOnly Date, string Description, decimal Amount, string? Source, string? Link);

/// <summary>
/// One tax account over the period, in its credit direction (a liability grows positive). The ledger movement splits into
/// what the documents behind the return posted and other postings. What the documents posted should equal what the return
/// and withholding register declare; any difference is shown and needs investigating.
/// </summary>
public sealed record TaxAccountReconciliation(
    Guid AccountId, string Code, string Name, IReadOnlyList<string> Roles,
    decimal OpeningBalance, decimal Movement, decimal ClosingBalance,
    decimal FromDocuments, decimal Declared, decimal Difference,
    IReadOnlyList<TaxReconcilingItem> OtherPostings, decimal OtherTotal);

public sealed record TaxReconciliation(Guid CompanyId, DateOnly From, DateOnly To, string Currency, IReadOnlyList<TaxAccountReconciliation> Accounts, bool Reconciled);

/// <summary>Tax control-account reconciliation and the iTax VAT3 upload files.</summary>
public sealed class TaxFiling(FinanceDbContext db, CompanyContext companies, TaxReports reports, JournalSourceLocator sources)
{
    public async Task<TaxReconciliation> ReconcileAsync(Guid companyId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var vat = await reports.VatReturnAsync(companyId, from, to, ct);
        var withholdings = await reports.WithholdingRegisterAsync(companyId, from, to, ct);
        var codes = await db.TaxCodes.AsNoTracking().Where(t => t.CompanyId == companyId).ToListAsync(ct);
        var byCode = codes.ToDictionary(t => t.Code);

        // What the return and register declare, per account, as a credit (liability) amount.
        var declared = new Dictionary<Guid, decimal>();
        var roles = new Dictionary<Guid, SortedSet<string>>();
        void Declare(Guid? account, decimal amount, string role)
        {
            if (account is not { } id) return;
            declared[id] = declared.GetValueOrDefault(id) + amount;
            (roles.TryGetValue(id, out var set) ? set : roles[id] = []).Add(role);
        }
        foreach (var t in codes)
        {
            var role = t.Kind switch { TaxKind.Vat => "VAT", TaxKind.WithholdingVat => "Withholding VAT", _ => "Withholding income tax" };
            Declare(t.SalesAccountId, 0, t.Kind == TaxKind.Vat ? "Output VAT" : $"{role} recoverable");
            Declare(t.PurchaseAccountId, 0, t.Kind == TaxKind.Vat ? "Input VAT" : $"{role} payable");
        }
        foreach (var l in vat.Sales) Declare(codes.Single(t => t.Id == l.TaxCodeId).SalesAccountId, l.Vat, "Output VAT");
        foreach (var l in vat.Purchases.Where(l => l.Treatment != VatTreatment.Exempt))
            Declare(codes.Single(t => t.Id == l.TaxCodeId).PurchaseAccountId, -l.Vat, "Input VAT");
        foreach (var w in withholdings.Rows)
        {
            var code = byCode[w.TaxCode];
            if (w.Ledger == TradeLedger.Receivables) Declare(code.SalesAccountId, -w.BaseAmount, "");
            else Declare(code.PurchaseAccountId, w.BaseAmount, "");
        }

        var accountIds = declared.Keys.ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var lines = await (
                from line in db.JournalLines.AsNoTracking()
                join journal in db.JournalEntries on line.JournalEntryId equals journal.Id
                where line.CompanyId == companyId && line.IsPosted && line.EntryDate <= to && journal.CompanyId == companyId
                      && journal.Type != JournalType.Closing && accountIds.Contains(line.AccountId)
                select new { line.AccountId, JournalId = journal.Id, journal.Number, journal.EntryDate, journal.Description, Credit = line.BaseCredit - line.BaseDebit })
            .ToListAsync(ct);
        var inPeriod = lines.Where(l => l.EntryDate >= from).ToList();
        var explained = await DocumentJournalsAsync(companyId, inPeriod.Select(l => l.JournalId).Distinct().ToList(), from, to, ct);

        var result = new List<TaxAccountReconciliation>();
        foreach (var id in accountIds.OrderBy(a => accounts[a].Code))
        {
            var account = accounts[id];
            var opening = lines.Where(l => l.AccountId == id && l.EntryDate < from).Sum(l => l.Credit);
            var mine = inPeriod.Where(l => l.AccountId == id).ToList();
            var movement = mine.Sum(l => l.Credit);
            var fromDocuments = mine.Where(l => explained.Contains(l.JournalId)).Sum(l => l.Credit);
            var other = new List<TaxReconcilingItem>();
            foreach (var g in mine.Where(l => !explained.Contains(l.JournalId)).GroupBy(l => l.JournalId))
            {
                var first = g.First();
                var source = await sources.FindAsync(companyId, g.Key, ct);
                other.Add(new TaxReconcilingItem(g.Key, first.Number, first.EntryDate, first.Description, g.Sum(l => l.Credit), source?.Label, source?.Link));
            }
            var declaredAmount = declared[id];
            result.Add(new TaxAccountReconciliation(id, account.Code, account.Name, roles[id].Where(r => r != "").ToList(),
                opening, movement, opening + movement, fromDocuments, declaredAmount, fromDocuments - declaredAmount,
                other.OrderBy(o => o.Date).ThenBy(o => o.JournalNumber, StringComparer.Ordinal).ToList(), other.Sum(o => o.Amount)));
        }
        return new TaxReconciliation(companyId, from, to, company.BaseCurrency, result, result.All(r => r.Difference == 0));
    }

    /// <summary>
    /// The iTax VAT3 schedules as CSV files in a zip, laid out as the sheets of the KRA VAT3 Excel template: section B (sales
    /// to registered customers), section C (sales to unregistered customers), section F (local purchases), and a summary by
    /// rate for the return's value boxes. Paste each into the template and validate it there before uploading.
    /// </summary>
    public async Task<byte[]> Vat3FilesAsync(Guid companyId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var vat = await reports.VatReturnAsync(companyId, from, to, ct);
        var sales = await reports.VatScheduleAsync(companyId, TradeLedger.Receivables, from, to, ct);
        var purchases = await reports.VatScheduleAsync(companyId, TradeLedger.Payables, from, to, ct);
        var treatments = await db.TaxCodes.AsNoTracking().Where(t => t.CompanyId == companyId && t.Kind == TaxKind.Vat)
            .ToDictionaryAsync(t => t.Code, t => t.VatTreatment ?? VatTreatment.Standard, ct);
        bool Standard(VatScheduleRow r) => treatments.GetValueOrDefault(r.TaxCode) == VatTreatment.Standard;

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "B_sales_registered.csv",
                "PIN of Purchaser,Name of Purchaser,ETR Serial Number,Invoice Date,Invoice Number,Description of Goods / Services,Taxable Value (Ksh),Amount of VAT (Ksh),Relevant Invoice Number,Relevant Invoice Date",
                sales.Where(r => Standard(r) && !string.IsNullOrWhiteSpace(r.PartyPin)).Select(r => new[]
                {
                    r.PartyPin, r.PartyName, "", Date(r.Date), r.Number, r.Type, Amount(r.TaxableValue), Amount(r.Vat), r.OriginalNumber, Date(r.OriginalDate),
                }));
            Add(zip, "C_sales_unregistered.csv",
                "Name of Purchaser,ETR Serial Number,Invoice Date,Invoice Number,Description of Goods / Services,Taxable Value (Ksh),Amount of VAT (Ksh),Relevant Invoice Number,Relevant Invoice Date",
                sales.Where(r => Standard(r) && string.IsNullOrWhiteSpace(r.PartyPin)).Select(r => new[]
                {
                    r.PartyName, "", Date(r.Date), r.Number, r.Type, Amount(r.TaxableValue), Amount(r.Vat), r.OriginalNumber, Date(r.OriginalDate),
                }));
            Add(zip, "F_purchases.csv",
                "Type of Purchase,PIN of Supplier,Name of Supplier,ETR Serial Number,Invoice Date,Invoice Number,Description of Goods / Services,Custom Entry Number,Taxable Value (Ksh),Amount of VAT (Ksh),Relevant Invoice Number,Relevant Invoice Date",
                purchases.Where(Standard).Select(r => new[]
                {
                    "Local", r.PartyPin, r.PartyName, "", Date(r.Date), r.Number, r.Type, "", Amount(r.TaxableValue), Amount(r.Vat), r.OriginalNumber, Date(r.OriginalDate),
                }));
            Add(zip, "summary.csv", "Section,Treatment,Tax code,Taxable Value (Ksh),Amount of VAT (Ksh)",
                vat.Sales.Select(l => new[] { "Sales", l.Treatment.ToString(), l.Code, Amount(l.TaxableValue), Amount(l.Vat) })
                    .Concat(vat.Purchases.Select(l => new[] { "Purchases", l.Treatment.ToString(), l.Code, Amount(l.TaxableValue), Amount(l.Vat) }))
                    .Append(["Withholding VAT credits", "", "", "", Amount(vat.WithholdingVatCredits)])
                    .Append(["Net VAT payable", "", "", "", Amount(vat.NetVatPayable)]));
            Add(zip, "README.txt", null,
            [
                [$"VAT3 schedules for {from:dd/MM/yyyy} to {to:dd/MM/yyyy}."],
                ["Paste each CSV into the matching sheet of the current KRA iTax VAT3 Excel template, validate it with the template, and upload the zip the template produces."],
                ["Sections B and C hold standard-rated sales; zero-rated and exempt values are totalled in summary.csv for the return's value boxes."],
                ["Purchases without a supplier PIN cannot be claimed; check section F before filing."],
                ["Column layout follows the VAT3 template as published by KRA; confirm it against the template version in use."],
            ], raw: true);
        }
        return buffer.ToArray();
    }

    private static void Add(ZipArchive zip, string name, string? header, IEnumerable<string?[]> rows, bool raw = false)
    {
        var text = new StringBuilder();
        if (header is not null) text.AppendLine(header);
        foreach (var row in rows) text.AppendLine(raw ? row[0] : string.Join(',', row.Select(Csv)));
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        stream.Write(Encoding.UTF8.GetBytes(text.ToString()));
    }

    private static string Date(DateOnly? date) => date?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";

    private static string Amount(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Quotes a CSV field and neutralises leading characters spreadsheets would run as formulas (not negative numbers).</summary>
    private static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value[0] is '=' or '+' or '@' or '\t' or '\r' || (value[0] == '-' && !decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _)))
            value = "'" + value;
        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : value;
    }

    /// <summary>
    /// Journals posted in the period by the records the return and register are built from: invoices, bills and notes
    /// (and the reversals when they were voided), expense claims, and receipts and payments with tax withheld.
    /// </summary>
    private async Task<HashSet<Guid>> DocumentJournalsAsync(Guid companyId, List<Guid> journalIds, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var set = new HashSet<Guid>();
        set.UnionWith(await db.TradeDocuments.AsNoTracking()
            .Where(d => d.CompanyId == companyId && d.ImportBatchId == null && d.JournalId != null && journalIds.Contains(d.JournalId.Value))
            .Select(d => d.JournalId!.Value).ToListAsync(ct));
        set.UnionWith(await db.ExpenseClaims.AsNoTracking()
            .Where(c => c.CompanyId == companyId && c.JournalEntryId != null && journalIds.Contains(c.JournalEntryId.Value))
            .Select(c => c.JournalEntryId!.Value).ToListAsync(ct));
        set.UnionWith(await (
                from s in db.Settlements
                where s.CompanyId == companyId && s.JournalId != null && journalIds.Contains(s.JournalId.Value)
                      && db.SettlementWithholdings.Any(w => w.SettlementId == s.Id)
                select s.JournalId!.Value)
            .ToListAsync(ct));
        // Reversals of those (voided documents and settlements).
        var reversals = await db.JournalEntries.AsNoTracking()
            .Where(j => j.CompanyId == companyId && j.ReversesJournalId != null && journalIds.Contains(j.Id))
            .Select(j => new { j.Id, Original = j.ReversesJournalId!.Value })
            .ToListAsync(ct);
        var originals = reversals.Select(r => r.Original).ToList();
        var documentOriginals = (await db.TradeDocuments.AsNoTracking()
                .Where(d => d.CompanyId == companyId && d.ImportBatchId == null && d.JournalId != null && originals.Contains(d.JournalId.Value))
                .Select(d => d.JournalId!.Value).ToListAsync(ct))
            // A settlement voided in the period counts only if it was also dated in it: the register then leaves it out
            // altogether. One dated earlier stays in that earlier register, so its reversal here is a reconciling item.
            .Concat(await db.Settlements.AsNoTracking()
                .Where(s => s.CompanyId == companyId && s.JournalId != null && originals.Contains(s.JournalId.Value) && s.Date >= from && s.Date <= to
                            && db.SettlementWithholdings.Any(w => w.SettlementId == s.Id))
                .Select(s => s.JournalId!.Value).ToListAsync(ct))
            .ToHashSet();
        foreach (var r in reversals.Where(r => documentOriginals.Contains(r.Original))) set.Add(r.Id);
        return set;
    }
}
