using System.Net;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Infrastructure.Services;
using static Ecosys.Finance.IntegrationTests.Books;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>Privileged actions need a multi-factor sign-in (development plan, section 8).</summary>
public sealed class MultiFactorTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static readonly DateOnly July15 = new(2026, 7, 15);

    [Fact]
    public async Task Posting_a_journal_needs_a_second_factor_but_preparing_one_does_not()
    {
        var books = await Create(factory);
        var checker = factory.SingleFactorClientFor(books.TenantId, "checker@example.test");

        // Entering, submitting and reading need no second factor.
        var draft = await books.Maker.Post<JournalResponse>(books.Url("/journals"),
            Journal(July15, "Rent", Dr(books.Rent, 100m), Cr(books.Cash, 100m)), HttpStatusCode.Created);
        await books.Maker.Post<JournalResponse>(books.Url($"/journals/{draft.Id}/submit"), null);
        await checker.Get<JournalResponse>(books.Url($"/journals/{draft.Id}"));

        Assert.Equal(MultiFactor.FailureCode,
            await checker.Fails(HttpMethod.Post, books.Url($"/journals/{draft.Id}/post"), null, HttpStatusCode.Forbidden));
        Assert.Equal(MultiFactor.FailureCode, await checker.Fails(HttpMethod.Post, books.Url($"/periods/{books.Period(7).Id}/close"),
            null, HttpStatusCode.Forbidden));

        var posted = await books.Checker.Post<JournalResponse>(books.Url($"/journals/{draft.Id}/post"), null);
        Assert.Equal(JournalStatus.Posted, posted.Status);
    }

    [Fact]
    public async Task Without_the_permission_the_refusal_is_not_about_the_second_factor()
    {
        var books = await Create(factory);
        var clerk = factory.SingleFactorClientFor(books.TenantId, "clerk@example.test", Permissions.JournalsCreate, Permissions.LedgerView);
        var draft = await clerk.Post<JournalResponse>(books.Url("/journals"),
            Journal(July15, "Rent", Dr(books.Rent, 100m), Cr(books.Cash, 100m)), HttpStatusCode.Created);
        await clerk.Post<JournalResponse>(books.Url($"/journals/{draft.Id}/submit"), null);

        Assert.NotEqual(MultiFactor.FailureCode,
            await clerk.Fails(HttpMethod.Post, books.Url($"/journals/{draft.Id}/post"), null, HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task Approving_a_supplier_bill_needs_a_second_factor()
    {
        var books = await TemplateBooks.Create(factory);
        var approver = factory.SingleFactorClientFor(books.TenantId, "checker@example.test");
        var supplier = await books.Supplier("S100");
        var draft = await books.Maker.Post<TradeDocumentResponse>(books.Url("/bills"),
            new Ecosys.Finance.Infrastructure.Services.Trade.TradeDocumentRequest(supplier.Id, July15,
                [Line(books.Account("6400"), 1, 10_000m)], Reference: "INV-1"), HttpStatusCode.Created);
        await books.Maker.Post<TradeDocumentResponse>(books.Url($"/bills/{draft.Id}/submit"), null);

        Assert.Equal(MultiFactor.FailureCode,
            await approver.Fails(HttpMethod.Post, books.Url($"/bills/{draft.Id}/post"), null, HttpStatusCode.Forbidden));
        await books.Checker.Post<TradeDocumentResponse>(books.Url($"/bills/{draft.Id}/post"), null);
    }

    [Fact]
    public async Task System_postings_from_integrations_need_no_second_factor()
    {
        var books = await Create(factory);
        var service = factory.SingleFactorClientFor(books.TenantId, "hrmis-service", Permissions.PostingsSystem);
        await service.Post<JournalResponse>(books.Url("/postings"),
            new SystemPostingRequest("payroll-2026-07", "HRMIS", "PR-07", July15, "July payroll", null,
                [Dr(books.Rent, 500m), Cr(books.Cash, 500m)]), HttpStatusCode.Created);
    }
}
