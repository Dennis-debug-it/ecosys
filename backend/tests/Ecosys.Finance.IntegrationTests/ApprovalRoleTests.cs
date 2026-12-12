using System.Net;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Approvals;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Trade;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>Approval limits set for a role apply to everyone whose sign-in carries it (plan, security: limits by role).</summary>
public sealed class ApprovalRoleTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static async Task<TradeDocumentResponse> SubmittedBill(TemplateBooks b, PartyResponse supplier, string reference, decimal net)
    {
        var draft = await b.Maker.Post<TradeDocumentResponse>(b.Url("/bills"),
            new TradeDocumentRequest(supplier.Id, Jan10, [Line(b.Account("6400"), 1, net)], Reference: reference), HttpStatusCode.Created);
        return await b.Maker.Post<TradeDocumentResponse>(b.Url($"/bills/{draft.Id}/submit"), null);
    }

    [Fact]
    public async Task Role_limit_applies_to_its_holders_and_a_users_own_limit_takes_precedence()
    {
        var b = await TemplateBooks.Create(factory);
        var manager = factory.ClientWithRoles(b.TenantId, "amina@example.test", "finance-manager");
        var director = factory.ClientWithRoles(b.TenantId, "otieno@example.test", "finance-manager", "director");
        var clerk = factory.ClientWithRoles(b.TenantId, "clerk@example.test", "accounts-clerk");
        var supplier = await b.Supplier("S100");

        var managers = await b.Maker.Send<ApprovalLimitResponse>(HttpMethod.Put, b.Url("/approval-limits"),
            new SetApprovalLimitRequest(null, ApprovalDocumentType.SupplierBill, 500_000m, Role: "finance-manager"), HttpStatusCode.OK);
        await b.Maker.Put(b.Url("/approval-limits"), new SetApprovalLimitRequest(null, ApprovalDocumentType.SupplierBill, 5_000_000m, Role: "director"));
        Assert.Equal((null, "finance-manager", 500_000m), (managers.UserId, managers.Role, managers.MaxAmount));

        // Within the role's limit; above it, refused with the role named; a second role with a higher limit covers it.
        var small = await SubmittedBill(b, supplier, "B-1", 400_000m);
        await manager.Post<TradeDocumentResponse>(b.Url($"/bills/{small.Id}/post"), null);
        var large = await SubmittedBill(b, supplier, "B-2", 900_000m);
        using (var refused = await manager.PostAsync(b.Url($"/bills/{large.Id}/post"), null))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Contains("the approval limit of your role finance-manager", await refused.Content.ReadAsStringAsync());
        }
        Assert.Equal("approval_limit", await clerk.Fails(HttpMethod.Post, b.Url($"/bills/{large.Id}/post"), null, HttpStatusCode.UnprocessableEntity));
        await director.Post<TradeDocumentResponse>(b.Url($"/bills/{large.Id}/post"), null);

        // A user's own limit replaces their roles' limits, lower or higher.
        await b.Maker.Put(b.Url("/approval-limits"), new SetApprovalLimitRequest("amina@example.test", ApprovalDocumentType.SupplierBill, 100_000m));
        var medium = await SubmittedBill(b, supplier, "B-3", 300_000m);
        Assert.Equal("approval_limit", await manager.Fails(HttpMethod.Post, b.Url($"/bills/{medium.Id}/post"), null, HttpStatusCode.UnprocessableEntity));
        await b.Maker.Put(b.Url("/approval-limits"), new SetApprovalLimitRequest("amina@example.test", ApprovalDocumentType.SupplierBill, 1_000_000m));
        await manager.Post<TradeDocumentResponse>(b.Url($"/bills/{medium.Id}/post"), null);

        // Setting the same role again changes its limit; the list shows roles and users.
        await b.Maker.Put(b.Url("/approval-limits"), new SetApprovalLimitRequest(null, ApprovalDocumentType.SupplierBill, 750_000m, Role: "finance-manager"));
        var limits = await b.Maker.Get<List<ApprovalLimitResponse>>(b.Url("/approval-limits"));
        Assert.Equal([("director", null, 5_000_000m), ("finance-manager", null, 750_000m), (null, "amina@example.test", 1_000_000m)],
            limits.Select(l => (l.Role, l.UserId, l.MaxAmount)).OrderBy(l => l.Role is null).ThenBy(l => l.Role, StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_limit_names_a_user_or_a_role_not_both()
    {
        var b = await TemplateBooks.Create(factory);
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Put, b.Url("/approval-limits"),
            new SetApprovalLimitRequest("amina@example.test", ApprovalDocumentType.ManualJournal, 1m, Role: "finance-manager"), HttpStatusCode.BadRequest));
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Put, b.Url("/approval-limits"),
            new SetApprovalLimitRequest(null, ApprovalDocumentType.ManualJournal, 1m), HttpStatusCode.BadRequest));
    }
}
