using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Infrastructure.Services;

namespace Ecosys.Finance.IntegrationTests;

public static class Api
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static async Task<T> Send<T>(this HttpClient client, HttpMethod method, string url, object? body, HttpStatusCode expected)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body, options: Json);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{method} {url}: expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<T>(text, Json)!;
    }

    public static Task<T> Get<T>(this HttpClient client, string url) => client.Send<T>(HttpMethod.Get, url, null, HttpStatusCode.OK);

    public static Task<T> Post<T>(this HttpClient client, string url, object? body, HttpStatusCode expected = HttpStatusCode.OK) =>
        client.Send<T>(HttpMethod.Post, url, body, expected);

    public static Task<System.Text.Json.JsonElement> Put(this HttpClient client, string url, object? body, HttpStatusCode expected = HttpStatusCode.OK) =>
        client.Send<System.Text.Json.JsonElement>(HttpMethod.Put, url, body, expected);

    /// <summary>Sends a request expected to fail and returns the problem "code".</summary>
    public static async Task<string> Fails(this HttpClient client, HttpMethod method, string url, object? body, HttpStatusCode expected)
    {
        var problem = await client.Send<JsonElement>(method, url, body, expected);
        return problem.TryGetProperty("code", out var code) ? code.GetString()! : "";
    }
}

/// <summary>A company of its own tenant, with a small chart of accounts and fiscal year 2026 (January to December).</summary>
public sealed class Books
{
    public required Guid TenantId { get; init; }
    public required Guid CompanyId { get; init; }
    public required HttpClient Maker { get; init; }
    public required HttpClient Checker { get; init; }
    public required FiscalYearResponse Year { get; init; }
    public required Dictionary<string, AccountResponse> Accounts { get; init; }

    public Guid Cash => Accounts["1010"].Id;
    public Guid UsdBank => Accounts["1110"].Id;
    public Guid Receivables => Accounts["1200"].Id;
    public Guid Sales => Accounts["4000"].Id;
    public Guid Rent => Accounts["6100"].Id;
    public Guid Rounding => Accounts["6900"].Id;

    public string Url(string path = "") => $"/api/v1/companies/{CompanyId}{path}";

    public PeriodResponse Period(int month) => Year.Periods.Single(p => p.Number == month);

    public static async Task<Books> Create(FinanceApiFactory factory)
    {
        var tenantId = Guid.NewGuid();
        var maker = factory.ClientFor(tenantId, "maker@example.test");
        var checker = factory.ClientFor(tenantId, "checker@example.test");

        var company = await maker.Post<CompanyResponse>("/api/v1/companies",
            new CreateCompanyRequest("ACME", "Acme Kenya Ltd", "KES", "P051234567X"), HttpStatusCode.Created);
        var url = $"/api/v1/companies/{company.Id}";

        var accounts = new Dictionary<string, AccountResponse>();
        async Task Add(string code, string name, AccountType type, string? parent = null, bool postable = true, bool control = false, string? currency = null) =>
            accounts[code] = await maker.Post<AccountResponse>($"{url}/accounts",
                new CreateAccountRequest(code, name, type, parent is null ? null : accounts[parent].Id, postable, control, currency), HttpStatusCode.Created);

        await Add("1000", "Current assets", AccountType.Asset, postable: false);
        await Add("1010", "Cash at bank KES", AccountType.Asset, "1000");
        await Add("1110", "Cash at bank USD", AccountType.Asset, "1000", currency: "USD");
        await Add("1200", "Trade receivables", AccountType.Asset, "1000", control: true);
        await Add("4000", "Sales", AccountType.Revenue);
        await Add("6100", "Rent", AccountType.Expense);
        await Add("6900", "Rounding differences", AccountType.Expense);

        await maker.Send<CompanyResponse>(HttpMethod.Put, url,
            new UpdateCompanyRequest("Acme Kenya Ltd", "P051234567X", accounts["6900"].Id), HttpStatusCode.OK);
        var year = await maker.Post<FiscalYearResponse>($"{url}/fiscal-years",
            new CreateFiscalYearRequest("FY2026", new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)), HttpStatusCode.Created);

        return new Books { TenantId = tenantId, CompanyId = company.Id, Maker = maker, Checker = checker, Year = year, Accounts = accounts };
    }

    public static JournalDraftRequest Journal(DateOnly date, string description, params JournalLineRequest[] lines) =>
        new(date, description, null, lines);

    public static JournalLineRequest Dr(Guid account, decimal amount, string? currency = null, decimal? rate = null) =>
        new(account, amount, 0m, currency, rate);

    public static JournalLineRequest Cr(Guid account, decimal amount, string? currency = null, decimal? rate = null) =>
        new(account, 0m, amount, currency, rate);

    public SystemPostingRequest SystemPosting(string key, DateOnly date, decimal amount, string source = "ServiceOps") =>
        new(key, source, $"INV-{key}", date, $"Invoice {key}", null, [Dr(Receivables, amount), Cr(Sales, amount)]);

    /// <summary>Creates, submits (maker) and posts (checker) a manual journal.</summary>
    public async Task<JournalResponse> PostManual(JournalDraftRequest request)
    {
        var draft = await Maker.Post<JournalResponse>(Url("/journals"), request, HttpStatusCode.Created);
        await Maker.Post<JournalResponse>(Url($"/journals/{draft.Id}/submit"), null);
        return await Checker.Post<JournalResponse>(Url($"/journals/{draft.Id}/post"), null);
    }
}
