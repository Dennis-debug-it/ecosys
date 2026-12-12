using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Infrastructure.Services.Tax;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

public sealed record VatSettlementResponse(
    Guid Id, DateOnly From, DateOnly To, DateOnly Date,
    decimal OutputVat, decimal InputVat, decimal WithholdingVatCredits, decimal NetVatPayable,
    Guid PayableAccountId, Guid? JournalId, Guid? ReversalJournalId, string? ReversalReason, bool IsReversed,
    string SettledBy, DateTimeOffset SettledAt)
{
    public static VatSettlementResponse Of(VatSettlement s) => new(s.Id, s.PeriodFrom, s.PeriodTo, s.Date,
        s.OutputVat, s.InputVat, s.WithholdingVatCredits, s.NetVatPayable,
        s.PayableAccountId, s.JournalId, s.ReversalJournalId, s.ReversalReason, s.IsReversed, s.SettledBy, s.SettledAt);
}

/// <summary>
/// Settling a VAT period: clears the period's output VAT, input VAT and withholding VAT credits, as declared, into the
/// VAT payable account. Paying KRA is then a payment from that account.
/// </summary>
[ApiController]
[Route("api/v1/companies/{companyId:guid}/tax/vat-settlements")]
public sealed class VatSettlementsController(VatSettlementService settlements) : ControllerBase
{
    /// <summary>Settlements whose period overlaps the range, newest first, reversed ones included.</summary>
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<VatSettlementResponse>> List(Guid companyId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        (await settlements.ListAsync(companyId, from, to, ct)).Select(VatSettlementResponse.Of);

    [HttpGet("{id:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<VatSettlementResponse> Get(Guid companyId, Guid id, CancellationToken ct) =>
        VatSettlementResponse.Of(await settlements.GetAsync(companyId, id, ct));

    [HttpPost]
    [Authorize(Permissions.TaxManage)]
    public async Task<ActionResult<VatSettlementResponse>> Settle(Guid companyId, VatSettlementRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, VatSettlementResponse.Of(await settlements.SettleAsync(companyId, request, ct)));

    [HttpPost("{id:guid}/reverse")]
    [Authorize(Permissions.TaxManage)]
    public async Task<VatSettlementResponse> Reverse(Guid companyId, Guid id, ReverseVatSettlementRequest request, CancellationToken ct) =>
        VatSettlementResponse.Of(await settlements.ReverseAsync(companyId, id, request, ct));
}
