using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Periods;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

[ApiController]
[Route("api/v1/companies/{companyId:guid}/accounts")]
public sealed class AccountsController(AccountService accounts, LedgerReports reports) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<AccountResponse>> List(Guid companyId, [FromQuery] bool includeInactive, CancellationToken ct) =>
        (await accounts.ListAsync(companyId, includeInactive, ct)).Select(AccountResponse.From);

    [HttpGet("{accountId:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<AccountResponse> Get(Guid companyId, Guid accountId, CancellationToken ct) =>
        AccountResponse.From(await accounts.GetAsync(companyId, accountId, ct));

    [HttpPost]
    [Authorize(Permissions.AccountsManage)]
    public async Task<ActionResult<AccountResponse>> Create(Guid companyId, CreateAccountRequest request, CancellationToken ct)
    {
        var account = await accounts.CreateAsync(companyId, request, ct);
        return CreatedAtAction(nameof(Get), new { companyId, accountId = account.Id }, AccountResponse.From(account));
    }

    [HttpPut("{accountId:guid}")]
    [Authorize(Permissions.AccountsManage)]
    public async Task<AccountResponse> Update(Guid companyId, Guid accountId, UpdateAccountRequest request, CancellationToken ct) =>
        AccountResponse.From(await accounts.UpdateAsync(companyId, accountId, request, ct));

    /// <summary>
    /// Postings on one account with running balance, linked to their journals, a page at a time. Pass the previous page's
    /// nextCursor as <c>after</c> for the next page; limit is 1 to 5,000 lines (default 1,000).
    /// </summary>
    [HttpGet("{accountId:guid}/ledger")]
    [Authorize(Permissions.LedgerView)]
    public Task<AccountLedger> Ledger(Guid companyId, Guid accountId, [FromQuery] DateOnly from, [FromQuery] DateOnly to,
        [FromQuery] string? after, [FromQuery] int? limit, CancellationToken ct) =>
        reports.AccountLedgerAsync(companyId, accountId, from, to, ct, after, limit ?? LedgerReports.DefaultLedgerPage);
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}")]
public sealed class PeriodsController(PeriodService periods, YearEndService yearEnd) : ControllerBase
{
    /// <summary>Year-end close: moves the year's profit or loss to retained earnings and closes the last period.</summary>
    [HttpPost("fiscal-years/{fiscalYearId:guid}/close")]
    [Authorize(Permissions.YearEndClose)]
    public async Task<FiscalYearResponse> CloseYear(Guid companyId, Guid fiscalYearId, CancellationToken ct) =>
        FiscalYearResponse.From(await yearEnd.CloseAsync(companyId, fiscalYearId, ct));

    [HttpPost("fiscal-years/{fiscalYearId:guid}/reopen")]
    [Authorize(Permissions.YearEndClose)]
    public async Task<FiscalYearResponse> ReopenYear(Guid companyId, Guid fiscalYearId, PeriodStatusRequest request, CancellationToken ct) =>
        FiscalYearResponse.From(await yearEnd.ReopenAsync(companyId, fiscalYearId, request.Reason, ct));

    [HttpGet("fiscal-years")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<FiscalYearResponse>> ListYears(Guid companyId, CancellationToken ct) =>
        (await periods.ListFiscalYearsAsync(companyId, ct)).Select(FiscalYearResponse.From);

    [HttpPost("fiscal-years")]
    [Authorize(Permissions.SetupManage)]
    public async Task<ActionResult<FiscalYearResponse>> CreateYear(Guid companyId, CreateFiscalYearRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, FiscalYearResponse.From(await periods.CreateFiscalYearAsync(companyId, request, ct)));

    [HttpPost("periods/{periodId:guid}/close")]
    [Authorize(Permissions.PeriodsClose)]
    public async Task<PeriodResponse> Close(Guid companyId, Guid periodId, PeriodStatusRequest? request, CancellationToken ct) =>
        PeriodResponse.From(await periods.CloseAsync(companyId, periodId, request?.Reason, ct));

    [HttpPost("periods/{periodId:guid}/reopen")]
    [Authorize(Permissions.PeriodsReopen)]
    public async Task<PeriodResponse> Reopen(Guid companyId, Guid periodId, PeriodStatusRequest request, CancellationToken ct) =>
        PeriodResponse.From(await periods.ReopenAsync(companyId, periodId, request.Reason, ct));

    /// <summary>The month-end checklist: what still stops each sub-ledger, and the period, from closing.</summary>
    [HttpGet("periods/{periodId:guid}/close-checks")]
    [Authorize(Permissions.LedgerView)]
    public Task<PeriodCloseChecklist> CloseChecks(Guid companyId, Guid periodId, CancellationToken ct) =>
        periods.ChecklistAsync(companyId, periodId, ct);

    [HttpPost("periods/{periodId:guid}/subledgers/{ledger}/close")]
    [Authorize(Permissions.PeriodsClose)]
    public async Task<PeriodResponse> CloseSubledger(Guid companyId, Guid periodId, Subledger ledger, PeriodStatusRequest? request, CancellationToken ct) =>
        PeriodResponse.From(await periods.CloseSubledgerAsync(companyId, periodId, ledger, request?.Reason, ct));

    [HttpPost("periods/{periodId:guid}/subledgers/{ledger}/reopen")]
    [Authorize(Permissions.PeriodsReopen)]
    public async Task<PeriodResponse> ReopenSubledger(Guid companyId, Guid periodId, Subledger ledger, PeriodStatusRequest request, CancellationToken ct) =>
        PeriodResponse.From(await periods.ReopenSubledgerAsync(companyId, periodId, ledger, request.Reason, ct));

    [HttpGet("periods/{periodId:guid}/history")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<PeriodStatusChangeResponse>> History(Guid companyId, Guid periodId, CancellationToken ct) =>
        (await periods.HistoryAsync(companyId, periodId, ct)).Select(PeriodStatusChangeResponse.From);
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}/reports")]
public sealed class ReportsController(LedgerReports reports, FinancialStatements statements) : ControllerBase
{
    [HttpGet("profit-and-loss")]
    [Authorize(Permissions.LedgerView)]
    public Task<ProfitAndLoss> ProfitAndLoss(Guid companyId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct,
        [FromQuery] Guid? branchId = null, [FromQuery] Guid? costCentreId = null, [FromQuery] Guid? departmentId = null, [FromQuery] Guid? projectId = null) =>
        statements.ProfitAndLossAsync(companyId, from, to, ct, new LineFilter(branchId, costCentreId, departmentId, projectId));

    [HttpGet("balance-sheet")]
    [Authorize(Permissions.LedgerView)]
    public Task<BalanceSheet> BalanceSheet(Guid companyId, [FromQuery] DateOnly asOf, CancellationToken ct) =>
        statements.BalanceSheetAsync(companyId, asOf, ct);

    /// <summary>Statement of cash flows, indirect method.</summary>
    [HttpGet("cash-flow")]
    [Authorize(Permissions.LedgerView)]
    public Task<CashFlowStatement> CashFlow(Guid companyId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        statements.CashFlowAsync(companyId, from, to, ct);

    /// <summary>Trial balance as at a date. With "from", movements are shown for that range too.</summary>
    [HttpGet("trial-balance")]
    [Authorize(Permissions.LedgerView)]
    public Task<TrialBalance> TrialBalance(Guid companyId, [FromQuery] DateOnly asOf, [FromQuery] DateOnly? from, CancellationToken ct) =>
        reports.TrialBalanceAsync(companyId, asOf, from, ct);
}
