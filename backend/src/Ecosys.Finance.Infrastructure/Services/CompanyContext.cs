using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services;

/// <summary>Loads a company of the current tenant, and the currency rules that apply to it.</summary>
public sealed class CompanyContext(FinanceDbContext db)
{
    public async Task<Company> GetAsync(Guid companyId, CancellationToken ct) =>
        await db.Companies.SingleOrDefaultAsync(c => c.Id == companyId, ct)
        ?? throw new NotFoundException("Company", companyId);

    public async Task EnsureExistsAsync(Guid companyId, CancellationToken ct)
    {
        if (!await db.Companies.AnyAsync(c => c.Id == companyId, ct))
            throw new NotFoundException("Company", companyId);
    }

    public async Task<CurrencyContext> CurrenciesAsync(Company company, CancellationToken ct)
    {
        var decimals = await db.Currencies.AsNoTracking().ToDictionaryAsync(c => c.Code, c => c.DecimalPlaces, ct);
        return new CurrencyContext(company.BaseCurrency, decimals);
    }
}
