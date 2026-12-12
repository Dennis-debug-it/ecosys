using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

[ApiController]
[Route("api/v1/currencies")]
public sealed class CurrenciesController(SetupService setup) : ControllerBase
{
    [HttpGet]
    public async Task<IEnumerable<CurrencyResponse>> List(CancellationToken ct) =>
        (await setup.ListCurrenciesAsync(ct)).Select(CurrencyResponse.From);
}

[ApiController]
[Route("api/v1/companies")]
public sealed class CompaniesController(SetupService setup) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<CompanyResponse>> List(CancellationToken ct) =>
        (await setup.ListCompaniesAsync(ct)).Select(CompanyResponse.From);

    [HttpGet("{companyId:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<CompanyResponse> Get(Guid companyId, CancellationToken ct) =>
        CompanyResponse.From(await setup.GetCompanyAsync(companyId, ct));

    [HttpPost]
    [Authorize(Permissions.SetupManage)]
    public async Task<ActionResult<CompanyResponse>> Create(CreateCompanyRequest request, CancellationToken ct)
    {
        var company = await setup.CreateCompanyAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { companyId = company.Id }, CompanyResponse.From(company));
    }

    [HttpPut("{companyId:guid}")]
    [Authorize(Permissions.SetupManage)]
    public async Task<CompanyResponse> Update(Guid companyId, UpdateCompanyRequest request, CancellationToken ct) =>
        CompanyResponse.From(await setup.UpdateCompanyAsync(companyId, request, ct));

    /// <summary>Default accounts for sub-ledgers, closing and rounding, and withholding VAT agent status.</summary>
    [HttpPut("{companyId:guid}/settings")]
    [Authorize(Permissions.SetupManage)]
    public async Task<CompanyResponse> UpdateSettings(Guid companyId, CompanySettingsRequest request, CancellationToken ct) =>
        CompanyResponse.From(await setup.UpdateSettingsAsync(companyId, request, ct));

    [HttpGet("templates")]
    [Authorize(Permissions.LedgerView)]
    public IEnumerable<string> Templates() => ChartTemplates.Names;
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}/tax-codes")]
public sealed class TaxCodesController(TaxService taxes) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<TaxCodeResponse>> List(Guid companyId, CancellationToken ct) =>
        (await taxes.ListAsync(companyId, ct)).Select(TaxCodeResponse.From);

    [HttpPost]
    [Authorize(Permissions.TaxManage)]
    public async Task<ActionResult<TaxCodeResponse>> Create(Guid companyId, CreateTaxCodeRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, TaxCodeResponse.From(await taxes.CreateAsync(companyId, request, ct)));

    [HttpPut("{taxCodeId:guid}")]
    [Authorize(Permissions.TaxManage)]
    public async Task<TaxCodeResponse> Update(Guid companyId, Guid taxCodeId, UpdateTaxCodeRequest request, CancellationToken ct) =>
        TaxCodeResponse.From(await taxes.UpdateAsync(companyId, taxCodeId, request, ct));

    /// <summary>A new rate from a date, for a change in legislation. Earlier rates stay for earlier documents.</summary>
    [HttpPost("{taxCodeId:guid}/rates")]
    [Authorize(Permissions.TaxManage)]
    public async Task<TaxCodeResponse> AddRate(Guid companyId, Guid taxCodeId, AddTaxRateRequest request, CancellationToken ct) =>
        TaxCodeResponse.From(await taxes.AddRateAsync(companyId, taxCodeId, request, ct));
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}/approval-limits")]
public sealed class ApprovalLimitsController(ApprovalPolicy approvals) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<ApprovalLimitResponse>> List(Guid companyId, CancellationToken ct) =>
        (await approvals.ListAsync(companyId, ct)).Select(ApprovalLimitResponse.From);

    [HttpPut]
    [Authorize(Permissions.SetupManage)]
    public async Task<ApprovalLimitResponse> Set(Guid companyId, SetApprovalLimitRequest request, CancellationToken ct) =>
        ApprovalLimitResponse.From(await approvals.SetAsync(companyId, request, ct));

    [HttpDelete("{limitId:guid}")]
    [Authorize(Permissions.SetupManage)]
    public async Task<IActionResult> Remove(Guid companyId, Guid limitId, CancellationToken ct)
    {
        await approvals.RemoveAsync(companyId, limitId, ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}/branches")]
public sealed class BranchesController(SetupService setup) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<BranchResponse>> List(Guid companyId, CancellationToken ct) =>
        (await setup.ListBranchesAsync(companyId, ct)).Select(BranchResponse.From);

    [HttpPost]
    [Authorize(Permissions.SetupManage)]
    public async Task<ActionResult<BranchResponse>> Create(Guid companyId, CreateBranchRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, BranchResponse.From(await setup.CreateBranchAsync(companyId, request, ct)));

    [HttpPut("{branchId:guid}")]
    [Authorize(Permissions.SetupManage)]
    public async Task<BranchResponse> Update(Guid companyId, Guid branchId, UpdateBranchRequest request, CancellationToken ct) =>
        BranchResponse.From(await setup.UpdateBranchAsync(companyId, branchId, request, ct));
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}/exchange-rates")]
public sealed class ExchangeRatesController(SetupService setup) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<ExchangeRateResponse>> List(Guid companyId, [FromQuery] string? fromCurrency, CancellationToken ct) =>
        (await setup.ListExchangeRatesAsync(companyId, fromCurrency, ct)).Select(ExchangeRateResponse.From);

    [HttpPost]
    [Authorize(Permissions.SetupManage)]
    public async Task<ActionResult<ExchangeRateResponse>> Create(Guid companyId, CreateExchangeRateRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, ExchangeRateResponse.From(await setup.CreateExchangeRateAsync(companyId, request, ct)));
}

public sealed record DelegationResponse(
    Guid Id, string DelegatorId, string DelegateId, IReadOnlyList<Domain.Approvals.ApprovalDocumentType> DocumentTypes, DateOnly StartsOn,
    DateOnly EndsOn, string? Reason, string CreatedBy, DateTimeOffset CreatedAt, string? RevokedBy, DateTimeOffset? RevokedAt)
{
    public static DelegationResponse From(Domain.Approvals.ApprovalDelegation d) => new(d.Id, d.DelegatorId, d.DelegateId, d.DocumentTypes,
        d.StartsOn, d.EndsOn, d.Reason, d.CreatedBy, d.CreatedAt, d.RevokedBy, d.RevokedAt);
}

public sealed record DelegatedApprovalResponse(
    Guid Id, Guid DelegationId, Domain.Approvals.ApprovalDocumentType DocumentType, Guid? DocumentId, decimal Amount, string ApprovedBy,
    string OnBehalfOf, DateTimeOffset ApprovedAt)
{
    public static DelegatedApprovalResponse From(Domain.Approvals.DelegatedApproval a) =>
        new(a.Id, a.DelegationId, a.DocumentType, a.DocumentId, a.Amount, a.ApprovedBy, a.OnBehalfOf, a.ApprovedAt);
}

/// <summary>
/// Holiday and absence cover. Any approver can delegate their own limits for up to 90 days; a setup manager can record a
/// delegation for anyone. Approvals made under a delegation are listed for the delegator to review.
/// </summary>
[ApiController]
[Route("api/v1/companies/{companyId:guid}/approval-delegations")]
public sealed class ApprovalDelegationsController(ApprovalPolicy approvals) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<DelegationResponse>> List(Guid companyId, [FromQuery] bool activeOnly, CancellationToken ct) =>
        (await approvals.DelegationsAsync(companyId, activeOnly, ct)).Select(DelegationResponse.From);

    [HttpPost]
    [Authorize]
    public async Task<ActionResult<DelegationResponse>> Create(Guid companyId, DelegationRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created,
            DelegationResponse.From(await approvals.DelegateAsync(companyId, request, MultiFactor.Has(HttpContext, Permissions.SetupManage), ct)));

    [HttpPost("{delegationId:guid}/revoke")]
    [Authorize]
    public async Task<DelegationResponse> Revoke(Guid companyId, Guid delegationId, CancellationToken ct) =>
        DelegationResponse.From(await approvals.RevokeAsync(companyId, delegationId, MultiFactor.Has(HttpContext, Permissions.SetupManage), ct));

    [HttpGet("approvals")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<DelegatedApprovalResponse>> Approvals(Guid companyId, [FromQuery] Guid? delegationId, CancellationToken ct) =>
        (await approvals.DelegatedApprovalsAsync(companyId, delegationId, ct)).Select(DelegatedApprovalResponse.From);
}
