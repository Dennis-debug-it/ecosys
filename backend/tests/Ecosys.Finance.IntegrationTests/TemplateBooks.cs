using System.Net;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Infrastructure.Services;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>A company created from the Kenya SME template, with fiscal year 2026.</summary>
public sealed class TemplateBooks
{
    public required Guid TenantId { get; init; }
    public required CompanyResponse Company { get; init; }
    public required HttpClient Maker { get; init; }
    public required HttpClient Checker { get; init; }
    public required FiscalYearResponse Year { get; init; }
    public required Dictionary<string, AccountResponse> Accounts { get; init; }
    public required Dictionary<string, TaxCodeResponse> Taxes { get; init; }

    public Guid CompanyId => Company.Id;
    public Guid Account(string code) => Accounts[code].Id;
    public Guid Tax(string code) => Taxes[code].Id;
    public string Url(string path = "") => $"/api/v1/companies/{CompanyId}{path}";

    /// <summary>A new tenant, or another company in an existing one.</summary>
    public static async Task<TemplateBooks> Create(FinanceApiFactory factory, string code = "KE01", Guid? tenant = null)
    {
        var tenantId = tenant ?? Guid.NewGuid();
        var maker = factory.ClientFor(tenantId, "maker@example.test");
        var checker = factory.ClientFor(tenantId, "checker@example.test");

        var company = await maker.Post<CompanyResponse>("/api/v1/companies",
            new CreateCompanyRequest(code, "Savanna Services Ltd", "KES", "P051111111A", "kenya-sme"), HttpStatusCode.Created);
        var url = $"/api/v1/companies/{company.Id}";
        var year = await maker.Post<FiscalYearResponse>($"{url}/fiscal-years",
            new CreateFiscalYearRequest("FY2026", new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)), HttpStatusCode.Created);
        var accounts = (await maker.Get<List<AccountResponse>>($"{url}/accounts")).ToDictionary(a => a.Code);
        var taxes = (await maker.Get<List<TaxCodeResponse>>($"{url}/tax-codes")).ToDictionary(t => t.Code);

        return new TemplateBooks
        {
            TenantId = tenantId, Company = company, Maker = maker, Checker = checker, Year = year, Accounts = accounts, Taxes = taxes,
        };
    }

    public Task<JournalResponse> Post(string key, DateOnly date, params JournalLineRequest[] lines) =>
        Maker.Post<JournalResponse>(Url("/postings"),
            new SystemPostingRequest(key, "Test", key, date, key, null, lines), HttpStatusCode.Created);
}
