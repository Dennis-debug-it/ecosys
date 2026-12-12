using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Periods;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services;

/// <summary>
/// Gap-free numbers per company, series and fiscal year, for journals and every posted document.
/// Must run inside the posting transaction: the number is taken under a row lock and returned on rollback.
/// </summary>
public sealed class DocumentNumbering(FinanceDbContext db)
{
    public const string Journal = NumberSeries.Journal;
    public const string SalesInvoice = "INV";
    public const string SalesCreditNote = "SCN";
    public const string SalesDebitNote = "SDN";
    public const string CustomerReceipt = "RCT";
    public const string SupplierBill = "BILL";
    public const string SupplierCreditNote = "PCN";
    public const string SupplierDebitNote = "PDN";
    public const string SupplierPayment = "PAY";
    public const string BankTransfer = "TRF";
    public const string CashbookEntry = "CBK";
    public const string FixedAsset = "FA";
    public const string ExpenseClaim = "EXP";

    public async Task<string> NextAsync(Guid tenantId, Guid companyId, DateOnly date, string series, CancellationToken ct)
    {
        var year = await db.FiscalYears.AsNoTracking()
            .Where(y => y.CompanyId == companyId && y.StartDate <= date && y.EndDate >= date)
            .Select(y => new { y.Id, y.Name })
            .SingleOrDefaultAsync(ct)
            ?? throw new DomainException("no_period", $"No fiscal year covers {date:yyyy-MM-dd}. Create the fiscal year first.");

        var number = await db.Database.QuerySingleOrDefaultAsync(
            """
            INSERT INTO number_series (id, tenant_id, company_id, fiscal_year_id, code, prefix, next_number, padding)
            VALUES (@p0, @p1, @p2, @p3, @p4, @p5, 1, 6)
            ON CONFLICT (tenant_id, company_id, fiscal_year_id, code) DO NOTHING;
            UPDATE number_series SET next_number = next_number + 1
            WHERE tenant_id = @p1 AND company_id = @p2 AND fiscal_year_id = @p3 AND code = @p4
            RETURNING prefix, next_number - 1, padding
            """,
            r => NumberSeries.Format(r.GetString(0), r.GetInt64(1), r.GetInt32(2)),
            ct, Guid.NewGuid(), tenantId, companyId, year.Id, series, $"{series}-{year.Name}-");

        return number ?? throw new InvalidOperationException($"Could not take a number from series {series}.");
    }
}
