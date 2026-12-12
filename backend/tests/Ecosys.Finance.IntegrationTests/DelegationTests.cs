using System.Net;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Approvals;
using Ecosys.Finance.Infrastructure.Services;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>Approval delegation: absence cover up to the delegator's limit, recorded, revocable, never self-approval.</summary>
public sealed class DelegationTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));

    private static async Task<JournalResponse> Draft(TemplateBooks b, HttpClient maker, decimal amount)
    {
        var draft = await maker.Post<JournalResponse>(b.Url("/journals"), new JournalDraftRequest(Jan10, "Accrued audit fee", null,
            [new JournalLineRequest(b.Account("6400"), amount, 0m), new JournalLineRequest(b.Account("2300"), 0m, amount)]), HttpStatusCode.Created);
        return await maker.Post<JournalResponse>(b.Url($"/journals/{draft.Id}/submit"), null);
    }

    [Fact]
    public async Task A_delegate_approves_up_to_the_delegators_limit_until_revoked()
    {
        var b = await TemplateBooks.Create(factory);
        var cover = factory.ClientFor(b.TenantId, "cover@example.test", Permissions.JournalsApprove, Permissions.JournalsCreate, Permissions.LedgerView);
        var checkerOwn = factory.ClientFor(b.TenantId, "checker@example.test", Permissions.JournalsApprove, Permissions.LedgerView);
        await b.Maker.Put(b.Url("/approval-limits"), new SetApprovalLimitRequest("checker@example.test", ApprovalDocumentType.ManualJournal, 100_000m));
        await b.Maker.Put(b.Url("/approval-limits"), new SetApprovalLimitRequest("cover@example.test", ApprovalDocumentType.ManualJournal, 10_000m));

        var big = await Draft(b, b.Maker, 50_000m);
        Assert.Equal("approval_limit", await cover.Fails(HttpMethod.Post, b.Url($"/journals/{big.Id}/post"), null, HttpStatusCode.UnprocessableEntity));

        // The checker, without setup rights, can delegate their own authority but not someone else's, nor to themselves.
        Assert.Equal("forbidden", await checkerOwn.Fails(HttpMethod.Post, b.Url("/approval-delegations"),
            new DelegationRequest("maker@example.test", "cover@example.test", null, Today, Today.AddDays(5), null), HttpStatusCode.Forbidden));
        Assert.Equal("validation", await checkerOwn.Fails(HttpMethod.Post, b.Url("/approval-delegations"),
            new DelegationRequest(null, "Checker@example.test", null, Today, Today.AddDays(5), null), HttpStatusCode.BadRequest));
        Assert.Equal("validation", await checkerOwn.Fails(HttpMethod.Post, b.Url("/approval-delegations"),
            new DelegationRequest(null, "cover@example.test", null, Today, Today.AddDays(120), null), HttpStatusCode.BadRequest));
        Assert.Equal("no_authority", await checkerOwn.Fails(HttpMethod.Post, b.Url("/approval-delegations"),
            new DelegationRequest(null, "cover@example.test", [ApprovalDocumentType.SupplierPayment], Today, Today.AddDays(5), null), HttpStatusCode.UnprocessableEntity));

        var delegation = await checkerOwn.Post<DelegationResponse>(b.Url("/approval-delegations"),
            new DelegationRequest(null, "cover@example.test", [ApprovalDocumentType.ManualJournal], Today.AddDays(-1), Today.AddDays(5), "Annual leave"),
            HttpStatusCode.Created);
        Assert.Equal("checker@example.test", delegation.DelegatorId);
        Assert.Contains((await cover.Get<NotificationList>("/api/v1/notifications")).Items, n => n.Title.Contains("checker@example.test"));

        await cover.Post<JournalResponse>(b.Url($"/journals/{big.Id}/post"), null);
        var used = await b.Maker.Get<List<DelegatedApprovalResponse>>(b.Url($"/approval-delegations/approvals?delegationId={delegation.Id}"));
        Assert.Equal((big.Id, 50_000m, "cover@example.test", "checker@example.test"), (used.Single().DocumentId, used.Single().Amount, used.Single().ApprovedBy, used.Single().OnBehalfOf));

        // Above the delegator's own limit, delegation does not help.
        var huge = await Draft(b, b.Maker, 150_000m);
        Assert.Equal("approval_limit", await cover.Fails(HttpMethod.Post, b.Url($"/journals/{huge.Id}/post"), null, HttpStatusCode.UnprocessableEntity));

        // The delegate still cannot approve their own journal.
        var own = await Draft(b, cover, 20_000m);
        Assert.Equal("segregation_of_duties", await cover.Fails(HttpMethod.Post, b.Url($"/journals/{own.Id}/post"), null, HttpStatusCode.UnprocessableEntity));

        var revoked = await cover.Post<DelegationResponse>(b.Url($"/approval-delegations/{delegation.Id}/revoke"), null);
        Assert.Equal("cover@example.test", revoked.RevokedBy);
        var after = await Draft(b, b.Maker, 50_000m);
        Assert.Equal("approval_limit", await cover.Fails(HttpMethod.Post, b.Url($"/journals/{after.Id}/post"), null, HttpStatusCode.UnprocessableEntity));
        Assert.Empty(await b.Maker.Get<List<DelegationResponse>>(b.Url("/approval-delegations?activeOnly=true")));
    }
}
