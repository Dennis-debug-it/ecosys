using System.Net.Http.Json;
using System.Net;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Periods;
using Ecosys.Finance.Infrastructure.Services;
using static Ecosys.Finance.IntegrationTests.Books;

namespace Ecosys.Finance.IntegrationTests;

public sealed class PeriodTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    [Fact]
    public async Task Closed_period_refuses_postings_until_reopened_with_a_reason()
    {
        var books = await Create(factory);
        var march = books.Period(3);
        var closed = await books.Checker.Post<PeriodResponse>(books.Url($"/periods/{march.Id}/close"), new PeriodStatusRequest("Month end"));
        Assert.Equal(PeriodStatus.Closed, closed.Status);

        var refused = await books.Maker.Fails(HttpMethod.Post, books.Url("/postings"),
            books.SystemPosting("m-1", new DateOnly(2026, 3, 31), 10m), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("period_closed", refused);

        await books.Checker.Fails(HttpMethod.Post, books.Url($"/periods/{march.Id}/reopen"), new PeriodStatusRequest(""), HttpStatusCode.BadRequest);
        await books.Checker.Post<PeriodResponse>(books.Url($"/periods/{march.Id}/reopen"), new PeriodStatusRequest("Late supplier invoice"));
        await books.Maker.Post<JournalResponse>(books.Url("/postings"), books.SystemPosting("m-1", new DateOnly(2026, 3, 31), 10m), HttpStatusCode.Created);

        // The sub-ledgers closed with the period, each with its own entry, and stay closed for the adjustment.
        var all = await books.Maker.Get<List<PeriodStatusChangeResponse>>(books.Url($"/periods/{march.Id}/history"));
        Assert.Equal(4, all.Count(c => c.Subledger is not null && c.ToStatus == PeriodStatus.Closed));
        var history = all.Where(c => c.Subledger is null).ToList();
        Assert.Collection(history,
            c => Assert.Equal((PeriodStatus.Closed, "Month end", "checker@example.test"), (c.ToStatus, c.Reason, c.ChangedBy)),
            c => Assert.Equal((PeriodStatus.Open, "Late supplier invoice"), (c.ToStatus, c.Reason)));
    }

    [Fact]
    public async Task Reopening_needs_its_own_permission()
    {
        var books = await Create(factory);
        var closer = factory.ClientFor(books.TenantId, "accountant@example.test", Permissions.PeriodsClose);
        await closer.Post<PeriodResponse>(books.Url($"/periods/{books.Period(1).Id}/close"), new PeriodStatusRequest(null));

        using var response = await closer.PostAsJsonAsync(books.Url($"/periods/{books.Period(1).Id}/reopen"), new PeriodStatusRequest("Fix"), Api.Json);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Period_with_journals_awaiting_approval_cannot_close()
    {
        var books = await Create(factory);
        var draft = await books.Maker.Post<JournalResponse>(books.Url("/journals"),
            Journal(new DateOnly(2026, 2, 10), "Rent", Dr(books.Rent, 10m), Cr(books.Cash, 10m)), HttpStatusCode.Created);
        await books.Maker.Post<JournalResponse>(books.Url($"/journals/{draft.Id}/submit"), null);

        var code = await books.Checker.Fails(HttpMethod.Post, books.Url($"/periods/{books.Period(2).Id}/close"), new PeriodStatusRequest(null), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("pending_journals", code);
    }

    [Fact]
    public async Task Overlapping_fiscal_year_is_refused()
    {
        var books = await Create(factory);
        var code = await books.Maker.Fails(HttpMethod.Post, books.Url("/fiscal-years"),
            new CreateFiscalYearRequest("FY2026B", new DateOnly(2026, 7, 1), new DateOnly(2027, 6, 30)), HttpStatusCode.Conflict);
        Assert.Equal("overlapping_year", code);
    }
}
