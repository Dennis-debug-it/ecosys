using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Domain.Assets;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services.Assets;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

public sealed record AssetCategoryResponse(
    Guid Id, string Code, string Name, Guid CostAccountId, Guid AccumulatedDepreciationAccountId, Guid DepreciationExpenseAccountId,
    Guid DisposalAccountId, Guid ImpairmentAccountId, Guid? RevaluationSurplusAccountId, DepreciationMethod Method, int UsefulLifeMonths,
    decimal ReducingRatePercent, decimal ResidualPercent, decimal TaxRatePercent, DepreciationMethod TaxMethod, bool IsActive)
{
    public static AssetCategoryResponse From(AssetCategory c) => new(c.Id, c.Code, c.Name, c.CostAccountId, c.AccumulatedDepreciationAccountId,
        c.DepreciationExpenseAccountId, c.DisposalAccountId, c.ImpairmentAccountId, c.RevaluationSurplusAccountId, c.Method, c.UsefulLifeMonths,
        c.ReducingRatePercent, c.ResidualPercent, c.TaxRatePercent, c.TaxMethod, c.IsActive);
}

public sealed record FixedAssetResponse(
    Guid Id, string? Number, Guid CategoryId, string Name, string? Description, string? SerialNumber, AssetStatus Status,
    DateOnly AcquisitionDate, DateOnly InServiceDate, Guid? BranchId, Guid? CostCentreId, Guid? DepartmentId, Guid? ProjectId,
    string? Location, string? CustodianUserId, DepreciationMethod Method, int UsefulLifeMonths, decimal ReducingRatePercent, decimal ResidualValue,
    decimal Cost, decimal AccumulatedDepreciation, decimal AccumulatedImpairment, decimal CarryingAmount, decimal RevaluationSurplus,
    int MonthsDepreciated, DateOnly? DepreciatedThrough, decimal TaxCost, DateOnly? DisposalDate, decimal? DisposalProceeds, decimal? DisposalGain,
    Guid? AcquisitionJournalId, Guid? SourceDocumentId, string CreatedBy, DateTimeOffset CreatedAt, string? TagNumber, IReadOnlyList<string> Tags)
{
    public static FixedAssetResponse From(FixedAsset a) => new(a.Id, a.Number, a.CategoryId, a.Name, a.Description, a.SerialNumber, a.Status,
        a.AcquisitionDate, a.InServiceDate, a.BranchId, a.CostCentreId, a.DepartmentId, a.ProjectId, a.Location, a.CustodianUserId, a.Method,
        a.UsefulLifeMonths, a.ReducingRatePercent, a.ResidualValue, a.Cost, a.AccumulatedDepreciation, a.AccumulatedImpairment, a.CarryingAmount,
        a.RevaluationSurplus, a.MonthsDepreciated, a.DepreciatedThrough, a.TaxCost, a.DisposalDate, a.DisposalProceeds, a.DisposalGain,
        a.AcquisitionJournalId, a.SourceDocumentId, a.CreatedBy, a.CreatedAt, a.TagNumber, a.Tags);
}

public sealed record AssetEventResponse(Guid Id, AssetEventType Type, DateOnly Date, decimal CostChange, decimal DepreciationChange,
    decimal ImpairmentChange, decimal SurplusChange, Guid? JournalEntryId, string? Notes, string CreatedBy, DateTimeOffset CreatedAt)
{
    public static AssetEventResponse From(AssetEvent e) => new(e.Id, e.Type, e.Date, e.CostChange, e.DepreciationChange, e.ImpairmentChange,
        e.SurplusChange, e.JournalEntryId, e.Notes, e.CreatedBy, e.CreatedAt);
}

public sealed record DepreciationRunRequest(DateOnly MonthEnd);

[RequiresEdition(Edition.Professional)]
[ApiController]
[Route("api/v1/companies/{companyId:guid}/asset-categories")]
public sealed class AssetCategoriesController(FixedAssetService service) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<AssetCategoryResponse>> List(Guid companyId, CancellationToken ct) =>
        (await service.CategoriesAsync(companyId, ct)).Select(AssetCategoryResponse.From);

    [HttpPost]
    [Authorize(Permissions.AssetsManage)]
    public async Task<ActionResult<AssetCategoryResponse>> Create(Guid companyId, AssetCategoryRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, AssetCategoryResponse.From(await service.CreateCategoryAsync(companyId, request, ct)));

    [HttpPut("{id:guid}")]
    [Authorize(Permissions.AssetsManage)]
    public async Task<AssetCategoryResponse> Update(Guid companyId, Guid id, AssetCategoryRequest request, CancellationToken ct) =>
        AssetCategoryResponse.From(await service.UpdateCategoryAsync(companyId, id, request, ct));
}

/// <summary>
/// The fixed asset register (IAS 16): register in draft, capitalise, then depreciate monthly. Revaluation, impairment,
/// transfer and disposal each post their own journal, catching up any depreciation not yet charged.
/// </summary>
[RequiresEdition(Edition.Professional)]
[ApiController]
[Route("api/v1/companies/{companyId:guid}/fixed-assets")]
public sealed class FixedAssetsController(FixedAssetService service) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<FixedAssetResponse>> List(Guid companyId, CancellationToken ct, [FromQuery] AssetStatus? status = null,
        [FromQuery] Guid? categoryId = null, [FromQuery] string? tag = null) =>
        (await service.ListAsync(companyId, status, categoryId, ct, tag)).Select(FixedAssetResponse.From);

    /// <summary>The asset carrying a tag number, for scanning during physical verification.</summary>
    [HttpGet("by-tag/{tagNumber}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<FixedAssetResponse> ByTag(Guid companyId, string tagNumber, CancellationToken ct) =>
        FixedAssetResponse.From(await service.ByTagAsync(companyId, tagNumber, ct));

    /// <summary>Tag number and tags change at any status: they are descriptive, not financial.</summary>
    [HttpPut("{id:guid}/tags")]
    [Authorize(Permissions.AssetsManage)]
    public async Task<FixedAssetResponse> SetTags(Guid companyId, Guid id, AssetTagsRequest request, CancellationToken ct) =>
        FixedAssetResponse.From(await service.SetTagsAsync(companyId, id, request, ct));

    [HttpGet("{id:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<FixedAssetResponse> Get(Guid companyId, Guid id, CancellationToken ct) => FixedAssetResponse.From(await service.GetAsync(companyId, id, ct));

    [HttpGet("{id:guid}/history")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<AssetEventResponse>> History(Guid companyId, Guid id, CancellationToken ct) =>
        (await service.HistoryAsync(companyId, id, ct)).Select(AssetEventResponse.From);

    [HttpPost]
    [Authorize(Permissions.AssetsManage)]
    public async Task<ActionResult<FixedAssetResponse>> Register(Guid companyId, FixedAssetRequest request, CancellationToken ct)
    {
        var asset = await service.RegisterAsync(companyId, request, ct);
        return CreatedAtAction(nameof(Get), new { companyId, id = asset.Id }, FixedAssetResponse.From(asset));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Permissions.AssetsManage)]
    public async Task<FixedAssetResponse> Update(Guid companyId, Guid id, FixedAssetRequest request, CancellationToken ct) =>
        FixedAssetResponse.From(await service.UpdateAsync(companyId, id, request, ct));

    [HttpDelete("{id:guid}")]
    [Authorize(Permissions.AssetsManage)]
    public async Task<IActionResult> Delete(Guid companyId, Guid id, CancellationToken ct)
    {
        await service.DeleteAsync(companyId, id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/capitalise")]
    [Authorize(Permissions.AssetsManage)]
    public async Task<FixedAssetResponse> Capitalise(Guid companyId, Guid id, CapitaliseRequest request, CancellationToken ct) =>
        FixedAssetResponse.From(await service.CapitaliseAsync(companyId, id, request, ct));

    [HttpPost("{id:guid}/revalue")]
    [Authorize(Permissions.AssetsManage)]
    public async Task<FixedAssetResponse> Revalue(Guid companyId, Guid id, RevalueRequest request, CancellationToken ct) =>
        FixedAssetResponse.From(await service.RevalueAsync(companyId, id, request, ct));

    [HttpPost("{id:guid}/impair")]
    [Authorize(Permissions.AssetsManage)]
    public async Task<FixedAssetResponse> Impair(Guid companyId, Guid id, ImpairRequest request, CancellationToken ct) =>
        FixedAssetResponse.From(await service.ImpairAsync(companyId, id, request, ct));

    [HttpPost("{id:guid}/transfer")]
    [Authorize(Permissions.AssetsManage)]
    public async Task<FixedAssetResponse> Transfer(Guid companyId, Guid id, AssetTransferRequest request, CancellationToken ct) =>
        FixedAssetResponse.From(await service.TransferAsync(companyId, id, request, ct));

    [HttpPost("{id:guid}/dispose")]
    [Authorize(Permissions.AssetsManage)]
    public async Task<FixedAssetResponse> Dispose(Guid companyId, Guid id, DisposeRequest request, CancellationToken ct) =>
        FixedAssetResponse.From(await service.DisposeAsync(companyId, id, request, ct));

    [HttpGet("depreciation/preview")]
    [Authorize(Permissions.LedgerView)]
    public Task<DepreciationPreview> PreviewDepreciation(Guid companyId, [FromQuery] DateOnly monthEnd, CancellationToken ct) =>
        service.PreviewDepreciationAsync(companyId, monthEnd, ct);

    [HttpPost("depreciation")]
    [Authorize(Permissions.AssetsManage)]
    public Task<DepreciationRun> RunDepreciation(Guid companyId, DepreciationRunRequest request, CancellationToken ct) =>
        service.RunDepreciationAsync(companyId, request.MonthEnd, ct);

    [HttpGet("depreciation")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<Contracts.JournalResponse>> DepreciationJournals(Guid companyId, CancellationToken ct) =>
        (await service.DepreciationJournalsAsync(companyId, ct)).Select(Contracts.JournalResponse.From);
}

[RequiresEdition(Edition.Professional)]
[ApiController]
[Route("api/v1/companies/{companyId:guid}/reports/fixed-assets")]
public sealed class FixedAssetReportsController(FixedAssetReports reports) : ControllerBase
{
    [HttpGet("register")]
    [Authorize(Permissions.LedgerView)]
    public Task<AssetRegister> Register(Guid companyId, [FromQuery] DateOnly asOf, CancellationToken ct, [FromQuery] Guid? categoryId = null) =>
        reports.RegisterAsync(companyId, asOf, categoryId, ct);

    [HttpGet("movements")]
    [Authorize(Permissions.LedgerView)]
    public Task<AssetMovementSchedule> Movements(Guid companyId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        reports.MovementsAsync(companyId, from, to, ct);

    [HttpGet("reconciliation")]
    [Authorize(Permissions.LedgerView)]
    public Task<AssetReconciliation> Reconciliation(Guid companyId, [FromQuery] DateOnly asOf, CancellationToken ct) =>
        reports.ReconcileAsync(companyId, asOf, ct);

    /// <summary>Maintenance recorded from CMMS and depreciation per asset: what each asset cost to keep in use.</summary>
    [HttpGet("maintenance")]
    [Authorize(Permissions.LedgerView)]
    public Task<AssetMaintenanceReport> Maintenance(Guid companyId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        reports.MaintenanceAsync(companyId, from, to, ct);

    /// <summary>Wear and tear for a fiscal year, and deferred tax at the corporation tax rate (30% for resident companies).</summary>
    [HttpGet("capital-allowances")]
    [Authorize(Permissions.LedgerView)]
    public Task<CapitalAllowanceSchedule> CapitalAllowances(Guid companyId, [FromQuery] Guid fiscalYearId, CancellationToken ct,
        [FromQuery] decimal taxRatePercent = 30m) =>
        reports.CapitalAllowancesAsync(companyId, fiscalYearId, taxRatePercent, ct);
}
