using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;

namespace Ecosys.Finance.Infrastructure.Exports;

/// <summary>What an export asks for. Each report reads the parameters it needs and ignores the rest.</summary>
public sealed record ExportRequest(DateOnly? From, DateOnly? To, DateOnly? AsOf, TradeLedger? Ledger, Guid? AccountId);

public sealed record ExportFile(string FileName, string ContentType, byte[] Content);

/// <summary>Turns the financial reports into <see cref="TabularReport"/>s and renders them as PDF or Excel.</summary>
public sealed class ReportExporter(
    CompanyContext companies,
    LedgerReports ledger,
    FinancialStatements statements,
    TradeReports trade,
    TaxReports tax)
{
    public static readonly IReadOnlyList<string> Reports =
        ["trial-balance", "profit-and-loss", "balance-sheet", "cash-flow", "ageing", "vat-return", "withholdings", "account-ledger"];

    public async Task<ExportFile> ExportAsync(Guid companyId, string report, string format, ExportRequest request, CancellationToken ct)
    {
        format = format.ToLowerInvariant();
        if (format is not (ExportFormats.Pdf or ExportFormats.Excel))
            throw new DomainException("validation", "Export as pdf or xlsx.");
        var table = await BuildAsync(companyId, report, request, ct);
        var content = format == ExportFormats.Pdf ? PdfReportRenderer.Render(table) : ExcelReportRenderer.Render(table);
        return new ExportFile(table.FileName(format), ExportFormats.ContentType(format), content);
    }

    public async Task<TabularReport> BuildAsync(Guid companyId, string report, ExportRequest r, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var name = company.Name;
        return report switch
        {
            "trial-balance" => TrialBalance(name, await ledger.TrialBalanceAsync(companyId, Required(r.AsOf, "asOf"), r.From, ct)),
            "profit-and-loss" => ProfitAndLoss(name, await statements.ProfitAndLossAsync(companyId, Required(r.From, "from"), Required(r.To, "to"), ct)),
            "balance-sheet" => BalanceSheet(name, await statements.BalanceSheetAsync(companyId, Required(r.AsOf, "asOf"), ct)),
            "cash-flow" => CashFlow(name, await statements.CashFlowAsync(companyId, Required(r.From, "from"), Required(r.To, "to"), ct)),
            "ageing" => Ageing(name, await trade.AgeingAsync(companyId, r.Ledger ?? TradeLedger.Receivables, Required(r.AsOf, "asOf"), null, ct)),
            "vat-return" => VatReturn(name, await tax.VatReturnAsync(companyId, Required(r.From, "from"), Required(r.To, "to"), ct)),
            "withholdings" => Withholdings(name, company.BaseCurrency, await tax.WithholdingRegisterAsync(companyId, Required(r.From, "from"), Required(r.To, "to"), ct)),
            "account-ledger" => AccountLedger(name, await ledger.FullAccountLedgerAsync(companyId,
                r.AccountId ?? throw new DomainException("validation", "accountId is required."), Required(r.From, "from"), Required(r.To, "to"),
                LedgerReports.MaxExportLines, ct)),
            _ => throw new NotFoundException("Report", report),
        };
    }

    private static DateOnly Required(DateOnly? value, string name) =>
        value ?? throw new DomainException("validation", $"{name} is required for this report.");

    private static string Range(DateOnly from, DateOnly to) => $"{Pdf.Date(from)} to {Pdf.Date(to)}";
    private static string AsOf(DateOnly asOf) => $"As at {Pdf.Date(asOf)}";

    private static TabularReport TrialBalance(string company, TrialBalance tb)
    {
        var rows = tb.Rows.Select(x => new ReportRow([x.Code, x.Name, x.PeriodDebit, x.PeriodCredit, x.Debit, x.Credit])).ToList();
        rows.Add(new ReportRow(["", "Total", tb.Rows.Sum(x => x.PeriodDebit), tb.Rows.Sum(x => x.PeriodCredit), tb.TotalDebit, tb.TotalCredit], RowStyle.Total));
        return new TabularReport($"trial-balance-{tb.AsOf:yyyyMMdd}", "Trial balance", company,
            tb.From is { } f ? Range(f, tb.AsOf) : AsOf(tb.AsOf), tb.Currency,
            [new("Code", Width: 1.6), new("Account", Width: 5), new("Period debit", ColumnKind.Money), new("Period credit", ColumnKind.Money),
             new("Debit", ColumnKind.Money), new("Credit", ColumnKind.Money)], rows, Landscape: true,
            Notes: tb.IsBalanced ? null : ["The trial balance does not balance."]);
    }

    private static IEnumerable<ReportRow> Section(StatementSection s)
    {
        if (s.Lines.Count == 0) yield break;
        yield return ReportRow.Heading(s.Title, 3);
        foreach (var l in s.Lines) yield return new ReportRow([l.Name, l.Code, l.Amount], Indent: 1);
        yield return new ReportRow([$"Total {s.Title.ToLowerInvariant()}", "", s.Total], RowStyle.Subtotal);
    }

    private static readonly ReportColumn[] StatementColumns = [new("", Width: 7), new("Code", Width: 1.5), new("Amount", ColumnKind.Money, 2.5)];

    private static TabularReport ProfitAndLoss(string company, ProfitAndLoss pl)
    {
        var rows = new List<ReportRow>();
        StatementSection S(Domain.Ledger.AccountCategory c) => pl.Sections.Single(x => x.Category == c);
        rows.AddRange(Section(S(Domain.Ledger.AccountCategory.Revenue)));
        rows.AddRange(Section(S(Domain.Ledger.AccountCategory.CostOfSales)));
        rows.Add(new(["Gross profit", "", pl.GrossProfit], RowStyle.Subtotal));
        rows.AddRange(Section(S(Domain.Ledger.AccountCategory.OtherIncome)));
        rows.AddRange(Section(S(Domain.Ledger.AccountCategory.OperatingExpense)));
        rows.Add(new(["Operating profit", "", pl.OperatingProfit], RowStyle.Subtotal));
        rows.AddRange(Section(S(Domain.Ledger.AccountCategory.FinanceCost)));
        rows.Add(new(["Profit before tax", "", pl.ProfitBeforeTax], RowStyle.Subtotal));
        rows.AddRange(Section(S(Domain.Ledger.AccountCategory.IncomeTaxExpense)));
        rows.Add(new(["Profit for the period", "", pl.ProfitForPeriod], RowStyle.Total));
        return new TabularReport($"profit-and-loss-{pl.From:yyyyMMdd}-{pl.To:yyyyMMdd}", "Statement of profit or loss", company,
            Range(pl.From, pl.To), pl.Currency, StatementColumns, rows);
    }

    private static TabularReport BalanceSheet(string company, BalanceSheet bs)
    {
        var rows = new List<ReportRow>();
        rows.AddRange(bs.Assets.SelectMany(Section));
        rows.Add(new(["Total assets", "", bs.TotalAssets], RowStyle.Total));
        rows.AddRange(bs.Liabilities.SelectMany(Section));
        rows.Add(new(["Total liabilities", "", bs.TotalLiabilities], RowStyle.Subtotal));
        rows.AddRange(bs.Equity.SelectMany(Section));
        if (bs.UnclosedProfit != 0) rows.Add(new(["Profit not yet closed to retained earnings", "", bs.UnclosedProfit], Indent: 1));
        rows.Add(new(["Total equity", "", bs.TotalEquity], RowStyle.Subtotal));
        rows.Add(new(["Total equity and liabilities", "", bs.TotalLiabilities + bs.TotalEquity], RowStyle.Total));
        return new TabularReport($"balance-sheet-{bs.AsOf:yyyyMMdd}", "Statement of financial position", company, AsOf(bs.AsOf),
            bs.Currency, StatementColumns, rows, Notes: bs.IsBalanced ? null : ["Assets do not equal liabilities and equity."]);
    }

    private static TabularReport CashFlow(string company, CashFlowStatement cf)
    {
        var rows = new List<ReportRow> { ReportRow.Heading("Cash flows from operating activities", 2), new(["Profit for the period", cf.ProfitForPeriod], Indent: 1) };
        rows.AddRange(cf.Operating.Select(l => new ReportRow([l.Description, l.Amount], Indent: 1)));
        rows.Add(new(["Net cash from operating activities", cf.NetOperating], RowStyle.Subtotal));
        rows.Add(ReportRow.Heading("Cash flows from investing activities", 2));
        rows.AddRange(cf.Investing.Select(l => new ReportRow([l.Description, l.Amount], Indent: 1)));
        rows.Add(new(["Net cash from investing activities", cf.NetInvesting], RowStyle.Subtotal));
        rows.Add(ReportRow.Heading("Cash flows from financing activities", 2));
        rows.AddRange(cf.Financing.Select(l => new ReportRow([l.Description, l.Amount], Indent: 1)));
        rows.Add(new(["Net cash from financing activities", cf.NetFinancing], RowStyle.Subtotal));
        rows.Add(new(["Net change in cash and cash equivalents", cf.NetChange - cf.ExchangeEffectOnCash], RowStyle.Subtotal));
        rows.Add(new(["Effect of exchange rate changes on cash", cf.ExchangeEffectOnCash]));
        rows.Add(new(["Cash and cash equivalents at the start", cf.OpeningCash]));
        rows.Add(new(["Cash and cash equivalents at the end", cf.ClosingCash], RowStyle.Total));
        return new TabularReport($"cash-flow-{cf.From:yyyyMMdd}-{cf.To:yyyyMMdd}", "Statement of cash flows", company,
            Range(cf.From, cf.To), cf.Currency, [new("", Width: 8), new("Amount", ColumnKind.Money, 2.5)], rows);
    }

    private static TabularReport Ageing(string company, AgeingReport a)
    {
        var title = a.Ledger == TradeLedger.Receivables ? "Aged receivables" : "Aged payables";
        var rows = a.Rows.Select(x => new ReportRow([x.Code, x.Name, x.CurrencyCode, x.Amounts.Current, x.Amounts.Days1To30,
            x.Amounts.Days31To60, x.Amounts.Days61To90, x.Amounts.Over90, x.Amounts.Unapplied, x.Amounts.Balance, x.BaseBalance])).ToList();
        var t = a.BaseTotals;
        rows.Add(new(["", $"Total ({a.BaseCurrency})", "", t.Current, t.Days1To30, t.Days31To60, t.Days61To90, t.Over90, t.Unapplied, t.Balance,
            a.Rows.Sum(x => x.BaseBalance)], RowStyle.Total));
        return new TabularReport($"{title.ToLowerInvariant().Replace(' ', '-')}-{a.AsOf:yyyyMMdd}", title, company, AsOf(a.AsOf), a.BaseCurrency,
            [new("Code", Width: 1.6), new("Name", Width: 4.5), new("Ccy", Width: 1), new("Current", ColumnKind.Money), new("1-30", ColumnKind.Money),
             new("31-60", ColumnKind.Money), new("61-90", ColumnKind.Money), new("Over 90", ColumnKind.Money), new("Unapplied", ColumnKind.Money),
             new("Balance", ColumnKind.Money), new($"Balance {a.BaseCurrency}", ColumnKind.Money)], rows, Landscape: true,
            Notes: ["Party rows are in the party's currency; the total row is in base currency."]);
    }

    private static TabularReport VatReturn(string company, VatReturn v)
    {
        var rows = new List<ReportRow> { ReportRow.Heading("Sales (output VAT)", 4) };
        rows.AddRange(v.Sales.Select(l => new ReportRow([l.Code, l.Name, l.TaxableValue, l.Vat], Indent: 1)));
        rows.Add(new(["", "Output VAT", v.Sales.Sum(l => l.TaxableValue), v.OutputVat], RowStyle.Subtotal));
        rows.Add(ReportRow.Heading("Purchases (input VAT)", 4));
        rows.AddRange(v.Purchases.Select(l => new ReportRow([l.Code, l.Name, l.TaxableValue, l.Vat], Indent: 1)));
        rows.Add(new(["", "Input VAT", v.Purchases.Sum(l => l.TaxableValue), v.InputVat], RowStyle.Subtotal));
        rows.Add(new(["", "Withholding VAT credits", null, v.WithholdingVatCredits]));
        rows.Add(new(["", "Net VAT payable", null, v.NetVatPayable], RowStyle.Total));
        return new TabularReport($"vat-return-{v.From:yyyyMMdd}-{v.To:yyyyMMdd}", "VAT return", company, Range(v.From, v.To), v.Currency,
            [new("Code", Width: 1.6), new("Tax code", Width: 5), new("Taxable value", ColumnKind.Money), new("VAT", ColumnKind.Money)], rows,
            Notes: [$"General ledger check: output VAT {Pdf.Money(v.LedgerOutputVat)}, input VAT {Pdf.Money(v.LedgerInputVat)}."]);
    }

    private static TabularReport Withholdings(string company, string currency, WithholdingRegister w)
    {
        var rows = w.Rows.Select(x => new ReportRow([x.Date, x.Direction, x.TaxCode, x.PartyName, x.PartyPin, x.SettlementNumber,
            x.Currency, x.Amount, x.BaseAmount, x.CertificateNumber ?? "Missing"])).ToList();
        return new TabularReport($"withholdings-{w.From:yyyyMMdd}-{w.To:yyyyMMdd}", "Withholding tax register", company, Range(w.From, w.To), currency,
            [new("Date", ColumnKind.Date), new("Direction", Width: 2), new("Code", Width: 1.8), new("Party", Width: 4), new("PIN", Width: 2.2),
             new("Payment", Width: 2), new("Ccy", Width: 1), new("Amount", ColumnKind.Money), new($"Amount {currency}", ColumnKind.Money), new("Certificate", Width: 2.5)],
            rows, Landscape: true,
            Notes: [$"Deducted from suppliers {Pdf.Money(w.DeductedFromSuppliers)}; deducted by customers {Pdf.Money(w.DeductedByCustomers)}; {w.MissingCertificates} certificates missing."]);
    }

    private static TabularReport AccountLedger(string company, AccountLedger l)
    {
        var rows = new List<ReportRow> { new([l.From, null, "Opening balance", null, null, null, l.OpeningBalance], RowStyle.Subtotal) };
        rows.AddRange(l.Lines.Select(x => new ReportRow([x.EntryDate, x.JournalNumber, x.Description, x.Reference, x.BaseDebit, x.BaseCredit, x.RunningBalance])));
        rows.Add(new([l.To, null, "Closing balance", null, l.Lines.Sum(x => x.BaseDebit), l.Lines.Sum(x => x.BaseCredit), l.ClosingBalance], RowStyle.Total));
        return new TabularReport($"ledger-{l.Code}-{l.From:yyyyMMdd}-{l.To:yyyyMMdd}", $"Account ledger: {l.Code} {l.Name}", company,
            Range(l.From, l.To), l.Currency,
            [new("Date", ColumnKind.Date), new("Journal", Width: 2), new("Description", Width: 6), new("Reference", Width: 2.5),
             new("Debit", ColumnKind.Money), new("Credit", ColumnKind.Money), new("Balance", ColumnKind.Money)], rows, Landscape: true);
    }
}
