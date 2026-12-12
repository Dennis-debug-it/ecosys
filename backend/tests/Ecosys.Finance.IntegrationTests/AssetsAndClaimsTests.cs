using System.Net;
using System.Net.Http.Headers;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Assets;
using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Claims;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Assets;
using Ecosys.Finance.Infrastructure.Services.Banking;
using Ecosys.Finance.Infrastructure.Services.Claims;

namespace Ecosys.Finance.IntegrationTests;

public sealed class AssetsAndClaimsTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static Task<AssetCategoryResponse> Category(TemplateBooks b, string code = "IT", int life = 36) =>
        b.Maker.Post<AssetCategoryResponse>(b.Url("/asset-categories"), new AssetCategoryRequest(code, new AssetCategorySettings(
            "Computers", b.Account("1520"), b.Account("1590"), b.Account("6600"), b.Account("4910"), b.Account("6610"), b.Account("3300"),
            DepreciationMethod.StraightLine, life, 0m, 0m, 25m, DepreciationMethod.StraightLine)), HttpStatusCode.Created);

    private static async Task<FixedAssetResponse> Capitalised(TemplateBooks b, AssetCategoryResponse category, decimal cost, DateOnly date)
    {
        var asset = await b.Maker.Post<FixedAssetResponse>(b.Url("/fixed-assets"),
            new FixedAssetRequest(category.Id, "Dell laptop", date, date, cost, SerialNumber: "SN-1"), HttpStatusCode.Created);
        return await b.Maker.Post<FixedAssetResponse>(b.Url($"/fixed-assets/{asset.Id}/capitalise"), new CapitaliseRequest(b.Account("1110")));
    }

    [Fact]
    public async Task Asset_lifecycle_posts_depreciation_and_disposal_and_reconciles_to_the_ledger()
    {
        var b = await TemplateBooks.Create(factory);
        var category = await Category(b);
        // An expense account cannot hold the cost.
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url("/asset-categories"), new AssetCategoryRequest("BAD", new AssetCategorySettings(
            "Bad", b.Account("6200"), b.Account("1590"), b.Account("6600"), b.Account("4910"), b.Account("6610"), null,
            DepreciationMethod.StraightLine, 12, 0m, 0m, 25m, DepreciationMethod.StraightLine)), HttpStatusCode.BadRequest));

        var asset = await Capitalised(b, category, 36_000m, new DateOnly(2026, 1, 10));
        Assert.Equal(AssetStatus.Active, asset.Status);
        Assert.NotNull(asset.Number);
        Assert.Equal(36_000m, await b.Net("1520"));

        var preview = await b.Maker.Get<DepreciationPreview>(b.Url("/fixed-assets/depreciation/preview?monthEnd=2026-01-31"));
        Assert.Equal(1_000m, preview.Total);
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url("/fixed-assets/depreciation"), new DepreciationRunRequest(new DateOnly(2026, 1, 30)), HttpStatusCode.BadRequest));
        await b.Maker.Post<DepreciationRun>(b.Url("/fixed-assets/depreciation"), new DepreciationRunRequest(new DateOnly(2026, 1, 31)));
        Assert.Equal("nothing_to_depreciate", await b.Maker.Fails(HttpMethod.Post, b.Url("/fixed-assets/depreciation"),
            new DepreciationRunRequest(new DateOnly(2026, 1, 31)), HttpStatusCode.UnprocessableEntity));

        // March catches up February.
        var march = await b.Maker.Post<DepreciationRun>(b.Url("/fixed-assets/depreciation"), new DepreciationRunRequest(new DateOnly(2026, 3, 31)));
        Assert.Equal(2_000m, march.Total);
        Assert.Equal(3_000m, await b.Net("6600"));
        Assert.Equal(-3_000m, await b.Net("1590"));
        var rec = await b.Maker.Get<AssetReconciliation>(b.Url("/reports/fixed-assets/reconciliation?asOf=2026-03-31"));
        Assert.True(rec.Reconciled, string.Join("; ", rec.Accounts.Select(a => $"{a.Code} {a.Register} {a.Ledger}")));

        // Sold mid-May: April is charged, May is not.
        var sold = await b.Maker.Post<FixedAssetResponse>(b.Url($"/fixed-assets/{asset.Id}/dispose"),
            new DisposeRequest(new DateOnly(2026, 5, 15), 30_000m, b.Account("1110"), "Sold to staff"));
        Assert.Equal((AssetStatus.Disposed, -2_000m, 4_000m), (sold.Status, sold.DisposalGain, sold.AccumulatedDepreciation));
        Assert.Equal((0m, 0m, 2_000m), (await b.Net("1520"), await b.Net("1590"), await b.Net("4910")));
        Assert.Equal("asset_disposed", await b.Maker.Fails(HttpMethod.Post, b.Url($"/fixed-assets/{asset.Id}/impair"),
            new ImpairRequest(new DateOnly(2026, 6, 1), 1m, "x"), HttpStatusCode.UnprocessableEntity));

        Assert.Single((await b.Maker.Get<AssetRegister>(b.Url("/reports/fixed-assets/register?asOf=2026-04-30"))).Assets);
        Assert.Empty((await b.Maker.Get<AssetRegister>(b.Url("/reports/fixed-assets/register?asOf=2026-05-31"))).Assets);

        var movements = await b.Maker.Get<AssetMovementSchedule>(b.Url("/reports/fixed-assets/movements?from=2026-01-01&to=2026-12-31"));
        var t = movements.Total;
        Assert.Equal((36_000m, -36_000m, 0m), (t.Additions, t.DisposalsCost, t.ClosingCost));
        Assert.Equal((4_000m, -4_000m, 0m), (t.Charge, t.DisposalsDepreciation, t.ClosingDepreciation));

        var tax = await b.Maker.Get<CapitalAllowanceSchedule>(b.Url($"/reports/fixed-assets/capital-allowances?fiscalYearId={b.Year.Id}"));
        var row = tax.Assets.Single();
        Assert.Equal((36_000m, 0m, 30_000m, -6_000m), (row.Additions, row.Allowance, row.DisposalProceeds, row.BalancingCharge));

        var history = await b.Maker.Get<List<AssetEventResponse>>(b.Url($"/fixed-assets/{asset.Id}/history"));
        Assert.Equal([AssetEventType.Acquisition, AssetEventType.Depreciation, AssetEventType.Depreciation, AssetEventType.Depreciation, AssetEventType.Disposal],
            history.Select(h => h.Type).ToList());
    }

    [Fact]
    public async Task Revaluation_impairment_and_transfer_post_and_keep_the_register_reconciled()
    {
        var b = await TemplateBooks.Create(factory);
        var branch = await b.Maker.Post<BranchResponse>(b.Url("/branches"), new CreateBranchRequest("MSA", "Mombasa"), HttpStatusCode.Created);
        var asset = await Capitalised(b, await Category(b, life: 60), 60_000m, new DateOnly(2026, 1, 1));
        await b.Maker.Post<DepreciationRun>(b.Url("/fixed-assets/depreciation"), new DepreciationRunRequest(new DateOnly(2026, 6, 30)));

        var revalued = await b.Maker.Post<FixedAssetResponse>(b.Url($"/fixed-assets/{asset.Id}/revalue"), new RevalueRequest(new DateOnly(2026, 6, 30), 60_000m));
        Assert.Equal((60_000m, 0m, 6_000m), (revalued.Cost, revalued.AccumulatedDepreciation, revalued.RevaluationSurplus));
        Assert.Equal(-6_000m, await b.Net("3300"));

        // Impaired in August: July is charged first (60,000 over 54 remaining months).
        var impaired = await b.Maker.Post<FixedAssetResponse>(b.Url($"/fixed-assets/{asset.Id}/impair"), new ImpairRequest(new DateOnly(2026, 8, 10), 50_000m, "Water damage"));
        Assert.Equal(50_000m, impaired.CarryingAmount);
        Assert.Equal(1_111.11m, impaired.AccumulatedDepreciation);
        Assert.Equal(0m, impaired.RevaluationSurplus);
        Assert.Equal(0m, await b.Net("3300"));
        Assert.Equal(60_000m - 1_111.11m - 6_000m - 50_000m, await b.Net("6610"));

        var moved = await b.Maker.Post<FixedAssetResponse>(b.Url($"/fixed-assets/{asset.Id}/transfer"),
            new AssetTransferRequest(new DateOnly(2026, 8, 31), branch.Id, null, null, null, "Mombasa office", "clerk@example.test"));
        Assert.Equal(branch.Id, moved.BranchId);
        var rec = await b.Maker.Get<AssetReconciliation>(b.Url("/reports/fixed-assets/reconciliation?asOf=2026-12-31"));
        Assert.True(rec.Reconciled, string.Join("; ", rec.Accounts.Select(a => $"{a.Code} {a.Register} {a.Ledger}")));
    }

    [Fact]
    public async Task Expense_claim_runs_through_manager_and_finance_with_receipts_vat_and_reimbursement()
    {
        var b = await TemplateBooks.Create(factory);
        var staff = factory.ClientFor(b.TenantId, "staff@example.test", Permissions.ClaimsSubmit);
        var other = factory.ClientFor(b.TenantId, "other@example.test", Permissions.ClaimsSubmit);
        var manager = factory.ClientFor(b.TenantId, "manager@example.test", Permissions.ClaimsApprove);
        var finance = factory.ClientFor(b.TenantId, "finance@example.test", Permissions.ClaimsFinance);
        var bank = await b.Maker.Post<BankAccountResponse>(b.Url("/bank-accounts"),
            new CreateBankAccountRequest("KCB", "KCB current", BankAccountKind.Bank, b.Account("1110")), HttpStatusCode.Created);

        var settings = await finance.Get<ExpenseClaimSettingsResponse>(b.Url("/expense-claims/settings"));
        Assert.Equal(b.Account("2310"), settings.PayableAccountId);
        await finance.Put(b.Url("/expense-claims/settings"), new ExpenseClaimSettingsRequest(b.Account("2310"), 5_000m));

        var claim = await staff.Post<ExpenseClaimResponse>(b.Url("/expense-claims"), new ExpenseClaimRequest("Mombasa client visit",
        [
            new ExpenseClaimLineRequest(new DateOnly(2026, 1, 12), b.Account("6700"), "Taxi to airport", 1_500m),
            new ExpenseClaimLineRequest(new DateOnly(2026, 1, 13), b.Account("6700"), "Hotel, 1 night", 11_600m, b.Tax("VAT16"), "Bahari Hotel",
                "P051234567Z", "KRAETIMS0001"),
        ], "Staff Member"), HttpStatusCode.Created);
        Assert.Equal((13_100m, 1_600m), (claim.Total, claim.TaxTotal));

        // Other claimants cannot see it.
        Assert.Equal("not_found", await other.Fails(HttpMethod.Get, b.Url($"/expense-claims/{claim.Id}"), null, HttpStatusCode.NotFound));
        Assert.Empty(await other.Get<List<ExpenseClaimResponse>>(b.Url("/expense-claims")));

        Assert.Equal("receipt_required", await staff.Fails(HttpMethod.Post, b.Url($"/expense-claims/{claim.Id}/submit"), null, HttpStatusCode.UnprocessableEntity));
        using (var form = new MultipartFormDataContent())
        {
            var file = new ByteArrayContent("%PDF-1.4\n% hotel receipt\n"u8.ToArray());
            file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            form.Add(file, "file", "hotel.pdf");
            Assert.Equal(HttpStatusCode.Created, (await staff.PostAsync(b.Url($"/expense-claims/{claim.Id}/receipts"), form)).StatusCode);
        }
        await staff.Post<ExpenseClaimResponse>(b.Url($"/expense-claims/{claim.Id}/submit"), null);
        Assert.Single(await manager.Get<List<AttachmentResponse>>(b.Url($"/expense-claims/{claim.Id}/receipts")));

        await finance.Fails(HttpMethod.Post, b.Url($"/expense-claims/{claim.Id}/finance-approve"), new ClaimFinanceApproveRequest(new DateOnly(2026, 1, 31)),
            HttpStatusCode.UnprocessableEntity);
        await manager.Post<ExpenseClaimResponse>(b.Url($"/expense-claims/{claim.Id}/approve"), null);
        var posted = await finance.Post<ExpenseClaimResponse>(b.Url($"/expense-claims/{claim.Id}/finance-approve"), new ClaimFinanceApproveRequest(new DateOnly(2026, 1, 31)));
        Assert.Equal(ExpenseClaimStatus.Posted, posted.Status);
        Assert.NotNull(posted.Number);
        Assert.Equal((11_500m, 1_600m, -13_100m), (await b.Net("6700"), await b.Net("1230"), await b.Net("2310")));

        var vat = await b.Maker.Get<VatReturn>(b.Url("/tax/vat-return?from=2026-01-01&to=2026-01-31"));
        Assert.Equal(1_600m, vat.InputVat);
        Assert.Equal(vat.LedgerInputVat, vat.InputVat);

        var paid = await finance.Post<ExpenseClaimResponse>(b.Url($"/expense-claims/{claim.Id}/pay"), new ClaimPaymentRequest(bank.Id, new DateOnly(2026, 2, 3), "MPESA-QWE"));
        Assert.Equal(ExpenseClaimStatus.Paid, paid.Status);
        Assert.Equal(0m, await b.Net("2310"));
        Assert.Equal(ExpenseClaimStatus.Paid, (await staff.Get<List<ExpenseClaimResponse>>(b.Url("/expense-claims"))).Single().Status);
    }

    [Fact]
    public async Task Claims_cannot_be_approved_by_the_claimant_and_returned_claims_reopen_as_drafts()
    {
        var b = await TemplateBooks.Create(factory);
        var boss = factory.ClientFor(b.TenantId, "boss@example.test", Permissions.ClaimsSubmit, Permissions.ClaimsApprove);
        var claim = await boss.Post<ExpenseClaimResponse>(b.Url("/expense-claims"), new ExpenseClaimRequest("Lunch",
            [new ExpenseClaimLineRequest(new DateOnly(2026, 1, 12), b.Account("6700"), "Lunch", 900m)]), HttpStatusCode.Created);
        await boss.Post<ExpenseClaimResponse>(b.Url($"/expense-claims/{claim.Id}/submit"), null);
        Assert.Equal("segregation_of_duties", await boss.Fails(HttpMethod.Post, b.Url($"/expense-claims/{claim.Id}/approve"), null, HttpStatusCode.UnprocessableEntity));

        var returned = await b.Checker.Post<ExpenseClaimResponse>(b.Url($"/expense-claims/{claim.Id}/return"), new ClaimReasonRequest("Add the receipt"));
        Assert.Equal((ExpenseClaimStatus.Draft, "Add the receipt"), (returned.Status, returned.ReturnReason));
        // Claim lines go to expense or asset accounts only.
        Assert.Equal("validation", await boss.Fails(HttpMethod.Put, b.Url($"/expense-claims/{claim.Id}"), new ExpenseClaimRequest("Lunch",
            [new ExpenseClaimLineRequest(new DateOnly(2026, 1, 12), b.Account("4100"), "Lunch", 900m)]), HttpStatusCode.BadRequest));
    }
}
