using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services;

public sealed class SetupService(FinanceDbContext db, CompanyContext companies, TimeProvider clock)
{
    public Task<List<Currency>> ListCurrenciesAsync(CancellationToken ct) =>
        db.Currencies.AsNoTracking().OrderBy(c => c.Code).ToListAsync(ct);

    public Task<List<Company>> ListCompaniesAsync(CancellationToken ct) =>
        db.Companies.AsNoTracking().OrderBy(c => c.Code).ToListAsync(ct);

    public Task<Company> GetCompanyAsync(Guid companyId, CancellationToken ct) => companies.GetAsync(companyId, ct);

    public async Task<Company> CreateCompanyAsync(CreateCompanyRequest request, CancellationToken ct)
    {
        var company = Company.Create(request.Code, request.Name, request.BaseCurrency, request.TaxPin, clock.GetUtcNow());
        if (!await db.Currencies.AnyAsync(c => c.Code == company.BaseCurrency, ct))
            throw new DomainException("unknown_currency", $"Currency {company.BaseCurrency} is not set up.");
        if (await db.Companies.AnyAsync(c => c.Code == company.Code, ct))
            throw new ConflictException("duplicate_code", $"A company with code {company.Code} already exists.");

        var template = string.IsNullOrWhiteSpace(request.Template) ? null : ChartTemplates.Build(request.Template, company);

        // The company and its accounts reference each other, so save in two steps inside one transaction.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.Companies.Add(company);
        if (template is not null)
        {
            db.Accounts.AddRange(template.Accounts);
            db.TaxCodes.AddRange(template.TaxCodes);
        }
        await db.SaveChangesAsync(ct);

        if (template is not null)
        {
            company.SetAccounts(template.Settings);
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return company;
    }

    /// <summary>Default accounts for sub-ledgers and closing, and withholding VAT agent status.</summary>
    public async Task<Company> UpdateSettingsAsync(Guid companyId, CompanySettingsRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var accounts = new Dictionary<string, (Guid? Id, Func<Account, bool> Ok, string Rule)>
        {
            ["Receivables"] = (request.ReceivablesAccountId, a => a.IsControlAccount && a.Type == AccountType.Asset, "a receivables control account (asset)"),
            ["Payables"] = (request.PayablesAccountId, a => a.IsControlAccount && a.Type == AccountType.Liability, "a payables control account (liability)"),
            ["Retained earnings"] = (request.RetainedEarningsAccountId, a => a.Type == AccountType.Equity && !a.IsControlAccount, "an equity account"),
            ["Exchange gain or loss"] = (request.ExchangeGainLossAccountId, a => a.Type is AccountType.Expense or AccountType.Revenue && !a.IsControlAccount, "a revenue or expense account"),
            ["Suspense"] = (request.SuspenseAccountId, a => !a.IsControlAccount, "a non-control account"),
            ["Rounding"] = (request.RoundingAccountId, a => !a.IsControlAccount, "a non-control account"),
        };
        foreach (var (label, (id, ok, rule)) in accounts)
        {
            if (id is null) continue;
            var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.CompanyId == companyId, ct)
                ?? throw new NotFoundException("Account", id);
            if (!account.IsPostable || !ok(account) || account.CurrencyCode is not null && account.CurrencyCode != company.BaseCurrency)
                throw new DomainException("validation", $"{label} account {account.Code} must be {rule}, postable, in the base currency.");
        }

        if (request.WithholdingVatTaxCodeId is { } taxId)
        {
            var tax = await db.TaxCodes.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taxId && t.CompanyId == companyId, ct)
                ?? throw new NotFoundException("Tax code", taxId);
            tax.EnsureUsable(Domain.Tax.TaxKind.WithholdingVat);
        }

        company.SetAccounts(new CompanyAccounts(request.ReceivablesAccountId, request.PayablesAccountId, request.RetainedEarningsAccountId,
            request.ExchangeGainLossAccountId, request.SuspenseAccountId, request.RoundingAccountId));
        company.SetWithholdingVatAgent(request.IsWithholdingVatAgent, request.WithholdingVatTaxCodeId);
        await db.SaveChangesAsync(ct);
        return company;
    }

    public async Task<Company> UpdateCompanyAsync(Guid companyId, UpdateCompanyRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        company.Rename(request.Name);
        company.SetTaxPin(request.TaxPin);

        if (request.RoundingAccountId is { } accountId)
        {
            var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId && a.CompanyId == companyId, ct)
                ?? throw new NotFoundException("Account", accountId);
            if (!account.IsPostable || account.IsControlAccount || account.CurrencyCode is not null && account.CurrencyCode != company.BaseCurrency)
                throw new DomainException("validation", "The rounding account must be a postable, non-control account in the base currency.");
        }
        company.SetRoundingAccount(request.RoundingAccountId);

        await db.SaveChangesAsync(ct);
        return company;
    }

    public async Task<List<Branch>> ListBranchesAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.Branches.AsNoTracking().Where(b => b.CompanyId == companyId).OrderBy(b => b.Code).ToListAsync(ct);
    }

    public async Task<Branch> CreateBranchAsync(Guid companyId, CreateBranchRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var branch = Branch.Create(companyId, request.Code, request.Name);
        if (await db.Branches.AnyAsync(b => b.CompanyId == companyId && b.Code == branch.Code, ct))
            throw new ConflictException("duplicate_code", $"A branch with code {branch.Code} already exists.");

        db.Branches.Add(branch);
        await db.SaveChangesAsync(ct);
        return branch;
    }

    public async Task<Branch> UpdateBranchAsync(Guid companyId, Guid branchId, UpdateBranchRequest request, CancellationToken ct)
    {
        var branch = await db.Branches.SingleOrDefaultAsync(b => b.Id == branchId && b.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Branch", branchId);
        branch.Update(request.Name, request.IsActive);
        await db.SaveChangesAsync(ct);
        return branch;
    }

    public async Task<List<ExchangeRate>> ListExchangeRatesAsync(Guid companyId, string? fromCurrency, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.ExchangeRates.AsNoTracking().Where(r => r.CompanyId == companyId);
        if (!string.IsNullOrWhiteSpace(fromCurrency))
            query = query.Where(r => r.FromCurrency == fromCurrency.ToUpperInvariant());
        return await query.OrderByDescending(r => r.RateDate).ThenBy(r => r.FromCurrency).Take(500).ToListAsync(ct);
    }

    public async Task<ExchangeRate> CreateExchangeRateAsync(Guid companyId, CreateExchangeRateRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var rate = ExchangeRate.Create(companyId, request.FromCurrency, company.BaseCurrency, request.RateDate, request.Rate, request.Source ?? "manual");
        if (!await db.Currencies.AnyAsync(c => c.Code == rate.FromCurrency, ct))
            throw new DomainException("unknown_currency", $"Currency {rate.FromCurrency} is not set up.");
        if (await db.ExchangeRates.AnyAsync(r => r.CompanyId == companyId && r.FromCurrency == rate.FromCurrency && r.ToCurrency == rate.ToCurrency && r.RateDate == rate.RateDate, ct))
            throw new ConflictException("duplicate_rate", $"A {rate.FromCurrency} rate for {rate.RateDate:yyyy-MM-dd} already exists.");

        db.ExchangeRates.Add(rate);
        await db.SaveChangesAsync(ct);
        return rate;
    }
}
