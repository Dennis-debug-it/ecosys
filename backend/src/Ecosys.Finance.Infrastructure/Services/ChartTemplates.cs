using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Tax;

namespace Ecosys.Finance.Infrastructure.Services;

/// <summary>
/// Starter charts of accounts with tax codes and default account settings.
/// Tax rates are starting values that a tax adviser must confirm before production use.
/// </summary>
public static class ChartTemplates
{
    public const string KenyaSme = "kenya-sme";

    private sealed record A(string Code, string Name, AccountCategory Category, string? Parent = null, bool Header = false, bool Control = false, string? Currency = null);

    private static readonly A[] KenyaSmeAccounts =
    [
        new("1000", "Assets", AccountCategory.OtherCurrentAsset, Header: true),
        new("1100", "Cash and bank", AccountCategory.CashAndBank, "1000", Header: true),
        new("1110", "Bank - KES current account", AccountCategory.CashAndBank, "1100"),
        new("1120", "Bank - USD account", AccountCategory.CashAndBank, "1100", Currency: "USD"),
        new("1130", "M-Pesa Paybill", AccountCategory.CashAndBank, "1100"),
        new("1140", "Petty cash", AccountCategory.CashAndBank, "1100"),
        new("1200", "Trade receivables", AccountCategory.Receivables, "1000", Control: true),
        new("1210", "Withholding VAT recoverable", AccountCategory.OtherCurrentAsset, "1000"),
        new("1220", "Withholding income tax recoverable", AccountCategory.OtherCurrentAsset, "1000"),
        new("1230", "Input VAT", AccountCategory.OtherCurrentAsset, "1000"),
        new("1300", "Inventory", AccountCategory.Inventory, "1000"),
        new("1400", "Prepayments", AccountCategory.OtherCurrentAsset, "1000"),
        new("1500", "Property, plant and equipment", AccountCategory.PropertyPlantEquipment, "1000", Header: true),
        new("1510", "Motor vehicles", AccountCategory.PropertyPlantEquipment, "1500"),
        new("1520", "Computers and equipment", AccountCategory.PropertyPlantEquipment, "1500"),
        new("1530", "Furniture and fittings", AccountCategory.PropertyPlantEquipment, "1500"),
        new("1590", "Accumulated depreciation", AccountCategory.PropertyPlantEquipment, "1500"),

        new("2000", "Liabilities", AccountCategory.OtherCurrentLiability, Header: true),
        new("2100", "Trade payables", AccountCategory.Payables, "2000", Control: true),
        new("2110", "Goods received not invoiced", AccountCategory.OtherCurrentLiability, "2000"),
        new("2200", "Output VAT", AccountCategory.TaxLiability, "2000"),
        new("2205", "VAT payable to KRA", AccountCategory.TaxLiability, "2000"),
        new("2210", "Withholding VAT payable", AccountCategory.TaxLiability, "2000"),
        new("2220", "Withholding income tax payable", AccountCategory.TaxLiability, "2000"),
        new("2230", "PAYE payable", AccountCategory.TaxLiability, "2000"),
        new("2240", "Corporation tax payable", AccountCategory.TaxLiability, "2000"),
        new("2250", "Payroll statutory deductions payable (NSSF, SHIF, housing levy)", AccountCategory.OtherCurrentLiability, "2000"),
        new("2260", "Net salaries payable", AccountCategory.OtherCurrentLiability, "2000"),
        new("2300", "Accrued expenses", AccountCategory.OtherCurrentLiability, "2000"),
        new("2310", "Staff expense claims payable", AccountCategory.OtherCurrentLiability, "2000"),
        new("2400", "Customer deposits", AccountCategory.OtherCurrentLiability, "2000"),
        new("2500", "Bank loans", AccountCategory.Borrowings, "2000"),
        new("2900", "Suspense - unidentified receipts", AccountCategory.OtherCurrentLiability, "2000"),

        new("3000", "Equity", AccountCategory.OtherEquity, Header: true),
        new("3100", "Share capital", AccountCategory.ShareCapital, "3000"),
        new("3200", "Retained earnings", AccountCategory.RetainedEarnings, "3000"),
        new("3300", "Revaluation surplus", AccountCategory.OtherEquity, "3000"),

        new("4000", "Revenue", AccountCategory.Revenue, Header: true),
        new("4100", "Sales - goods", AccountCategory.Revenue, "4000"),
        new("4200", "Sales - services", AccountCategory.Revenue, "4000"),
        new("4900", "Other income", AccountCategory.OtherIncome, "4000"),
        new("4910", "Gain or loss on disposal of assets", AccountCategory.OtherIncome, "4000"),

        new("5000", "Cost of sales", AccountCategory.CostOfSales, Header: true),
        new("5100", "Cost of goods sold", AccountCategory.CostOfSales, "5000"),
        new("5200", "Direct labour and subcontractors", AccountCategory.CostOfSales, "5000"),

        new("6000", "Operating expenses", AccountCategory.OperatingExpense, Header: true),
        new("6100", "Salaries and wages", AccountCategory.OperatingExpense, "6000"),
        new("6110", "Employer statutory contributions", AccountCategory.OperatingExpense, "6000"),
        new("6200", "Rent and rates", AccountCategory.OperatingExpense, "6000"),
        new("6300", "Utilities", AccountCategory.OperatingExpense, "6000"),
        new("6400", "Professional fees", AccountCategory.OperatingExpense, "6000"),
        new("6500", "Bank and M-Pesa charges", AccountCategory.OperatingExpense, "6000"),
        new("6600", "Depreciation", AccountCategory.OperatingExpense, "6000"),
        new("6610", "Impairment of assets", AccountCategory.OperatingExpense, "6000"),
        new("6700", "Transport and travel", AccountCategory.OperatingExpense, "6000"),
        new("6800", "Repairs and maintenance", AccountCategory.OperatingExpense, "6000"),
        new("6850", "Foreign exchange (gain) or loss", AccountCategory.OperatingExpense, "6000"),
        new("6900", "Rounding differences", AccountCategory.OperatingExpense, "6000"),

        new("7000", "Finance costs", AccountCategory.FinanceCost, Header: true),
        new("7100", "Interest expense", AccountCategory.FinanceCost, "7000"),

        new("8000", "Income tax", AccountCategory.IncomeTaxExpense, Header: true),
        new("8100", "Income tax expense", AccountCategory.IncomeTaxExpense, "8000"),
    ];

    public static IReadOnlyList<string> Names { get; } = [KenyaSme];

    public sealed record Result(IReadOnlyList<Account> Accounts, IReadOnlyList<TaxCode> TaxCodes, CompanyAccounts Settings, Guid WithholdingVatTaxCodeId);

    public static Result Build(string template, Company company)
    {
        if (!string.Equals(template, KenyaSme, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("validation", $"Unknown chart template '{template}'. Available: {string.Join(", ", Names)}.");
        if (company.BaseCurrency != "KES")
            throw new DomainException("validation", "The Kenya SME template needs KES as the base currency.");

        var accounts = new Dictionary<string, Account>();
        foreach (var a in KenyaSmeAccounts)
        {
            accounts[a.Code] = Account.Create(company.Id, a.Code, a.Name, a.Category.TypeOf(),
                a.Parent is null ? null : accounts[a.Parent].Id, !a.Header, a.Control, a.Currency, a.Category);
        }

        Guid Id(string code) => accounts[code].Id;
        var from = new DateOnly(2021, 1, 1);
        var whvat = TaxCode.Create(company.Id, "WHVAT2", "Withholding VAT 2%", TaxKind.WithholdingVat, null, 2m, from, Id("1210"), Id("2210"), null);
        var taxes = new List<TaxCode>
        {
            TaxCode.Create(company.Id, "VAT16", "VAT standard rate 16%", TaxKind.Vat, VatTreatment.Standard, 16m, from, Id("2200"), Id("1230"), "B"),
            TaxCode.Create(company.Id, "VAT0", "VAT zero-rated", TaxKind.Vat, VatTreatment.ZeroRated, 0m, from, Id("2200"), Id("1230"), "C"),
            TaxCode.Create(company.Id, "VATEX", "VAT exempt", TaxKind.Vat, VatTreatment.Exempt, 0m, from, null, null, "A"),
            whvat,
            TaxCode.Create(company.Id, "WHT-PROF5", "Withholding tax 5% - professional and management fees (resident)", TaxKind.WithholdingIncomeTax, null, 5m, from, Id("1220"), Id("2220"), null),
            TaxCode.Create(company.Id, "WHT-CONT3", "Withholding tax 3% - contractual fees (resident)", TaxKind.WithholdingIncomeTax, null, 3m, from, Id("1220"), Id("2220"), null),
        };

        var settings = new CompanyAccounts(Id("1200"), Id("2100"), Id("3200"), Id("6850"), Id("2900"), Id("6900"));
        return new Result(accounts.Values.ToList(), taxes, settings, whvat.Id);
    }
}
