using System.Net.Http.Json;
using System.Net;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using static Ecosys.Finance.IntegrationTests.Books;

namespace Ecosys.Finance.IntegrationTests;

public sealed class PostingApiTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static readonly DateOnly Aug10 = new(2026, 8, 10);

    [Fact]
    public async Task System_posting_is_idempotent_by_key()
    {
        var books = await Create(factory);
        var request = books.SystemPosting("so-1001", Aug10, 11_600m);

        var first = await books.Maker.Post<JournalResponse>(books.Url("/postings"), request, HttpStatusCode.Created);
        var retry = await books.Maker.Post<JournalResponse>(books.Url("/postings"), request with { Lines = [Dr(books.Receivables, 11_600.00m), Cr(books.Sales, 11_600.0m)] }, HttpStatusCode.OK);

        Assert.Equal(first.Id, retry.Id);
        Assert.Equal("ServiceOps", first.SourceSystem);
        Assert.Equal("INV-so-1001", first.SourceReference);
        var journals = await books.Maker.Get<PagedResponse<JournalResponse>>(books.Url("/journals"));
        Assert.Equal(1, journals.Total);
    }

    [Fact]
    public async Task Reusing_a_key_for_a_different_posting_is_refused()
    {
        var books = await Create(factory);
        await books.Maker.Post<JournalResponse>(books.Url("/postings"), books.SystemPosting("so-1", Aug10, 100m), HttpStatusCode.Created);

        var code = await books.Maker.Fails(HttpMethod.Post, books.Url("/postings"), books.SystemPosting("so-1", Aug10, 200m), HttpStatusCode.Conflict);
        Assert.Equal("idempotency_key_reused", code);
    }

    [Fact]
    public async Task Concurrent_retries_of_one_posting_create_exactly_one_journal()
    {
        var books = await Create(factory);
        var request = books.SystemPosting("payroll-2026-08", Aug10, 1_000m, "HRMIS");

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            using var response = await books.Maker.PostAsJsonAsync(books.Url("/postings"), request, Api.Json);
            return (response.StatusCode, Body: await response.Content.ReadFromJsonAsync<JournalResponse>(Api.Json));
        }));

        Assert.All(results, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, r.StatusCode.ToString()));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Single(results.Select(r => r.Body!.Id).Distinct());

        var tb = await books.Maker.Get<TrialBalance>(books.Url("/reports/trial-balance?asOf=2026-12-31"));
        Assert.Equal(1_000m, tb.TotalDebit);
    }

    [Fact]
    public async Task Concurrent_postings_get_gap_free_unique_numbers()
    {
        var books = await Create(factory);
        const int count = 25;

        var posted = await Task.WhenAll(Enumerable.Range(1, count).Select(i =>
            books.Maker.Post<JournalResponse>(books.Url("/postings"), books.SystemPosting($"inv-{i}", Aug10, i), HttpStatusCode.Created)));

        var numbers = posted.Select(p => p.Number!).Order().ToList();
        var expected = Enumerable.Range(1, count).Select(i => $"JV-FY2026-{i:000000}").ToList();
        Assert.Equal(expected, numbers);
    }

    [Fact]
    public async Task Failed_posting_does_not_consume_a_number()
    {
        var books = await Create(factory);
        await books.Maker.Post<JournalResponse>(books.Url("/postings"), books.SystemPosting("a", Aug10, 10m), HttpStatusCode.Created);

        // Close August, then try to post into it: the posting fails after the period check.
        await books.Checker.Post<PeriodResponse>(books.Url($"/periods/{books.Period(8).Id}/close"), new PeriodStatusRequest(null));
        await books.Maker.Fails(HttpMethod.Post, books.Url("/postings"), books.SystemPosting("b", Aug10, 10m), HttpStatusCode.UnprocessableEntity);

        var next = await books.Maker.Post<JournalResponse>(books.Url("/postings"), books.SystemPosting("c", new DateOnly(2026, 9, 1), 10m), HttpStatusCode.Created);
        Assert.Equal("JV-FY2026-000002", next.Number);
    }

    [Fact]
    public async Task System_posting_may_use_control_accounts()
    {
        var books = await Create(factory);
        var journal = await books.Maker.Post<JournalResponse>(books.Url("/postings"), books.SystemPosting("x", Aug10, 500m), HttpStatusCode.Created);

        Assert.Contains(journal.Lines, l => l.AccountId == books.Receivables && l.BaseDebit == 500m);
    }
}
