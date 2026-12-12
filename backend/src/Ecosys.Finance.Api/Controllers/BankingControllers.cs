using System.Text;
using System.Text.Json;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Banking;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

[ApiController]
[Route("api/v1/companies/{companyId:guid}/bank-accounts")]
public sealed class BankAccountsController(
    BankAccountService banks,
    StatementService statements,
    BankReconciliationService reconciliations,
    BankOpeningService openings) : ControllerBase
{
    public const long MaxStatementBytes = 10 * 1024 * 1024;

    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<BankAccountResponse>> List(Guid companyId, CancellationToken ct) =>
        (await banks.ListAsync(companyId, ct)).Select(BankAccountResponse.From);

    [HttpGet("{bankAccountId:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<BankAccountResponse> Get(Guid companyId, Guid bankAccountId, CancellationToken ct) =>
        BankAccountResponse.From(await banks.GetAsync(companyId, bankAccountId, ct));

    [HttpPost]
    [Authorize(Permissions.CashManage)]
    public async Task<ActionResult<BankAccountResponse>> Create(Guid companyId, CreateBankAccountRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, BankAccountResponse.From(await banks.CreateAsync(companyId, request, ct)));

    [HttpPut("{bankAccountId:guid}")]
    [Authorize(Permissions.CashManage)]
    public async Task<BankAccountResponse> Update(Guid companyId, Guid bankAccountId, UpdateBankAccountRequest request, CancellationToken ct) =>
        BankAccountResponse.From(await banks.UpdateAsync(companyId, bankAccountId, request, ct));

    /// <summary>Cash position: every bank, cash and mobile money balance at a date.</summary>
    [HttpGet("position")]
    [Authorize(Permissions.LedgerView)]
    public async Task<CashPositionResponse> Position(Guid companyId, [FromQuery] DateOnly asOf, CancellationToken ct)
    {
        var rows = (await banks.PositionAsync(companyId, asOf, ct))
            .Select(b => new CashPositionRow(b.Account.Id, b.Account.Code, b.Account.Name, b.Account.CurrencyCode, b.Balance, b.BaseBalance)).ToList();
        return new CashPositionResponse(asOf, rows, rows.Sum(r => r.BaseBalance));
    }

    /// <summary>Imports a CSV or Excel bank or M-Pesa statement, skipping lines already imported, then matches automatically.</summary>
    [HttpPost("{bankAccountId:guid}/statements")]
    [Authorize(Permissions.CashManage)]
    [RequestSizeLimit(MaxStatementBytes)]
    public async Task<ActionResult<StatementImportResponse>> Import(Guid companyId, Guid bankAccountId, IFormFile file, CancellationToken ct)
    {
        if (file.Length == 0 || file.Length > MaxStatementBytes)
            throw new DomainException("validation", "Upload a CSV or Excel (.xlsx) file of up to 10 MB.");
        await using var stream = file.OpenReadStream();
        var content = await Spreadsheet.ReadTextAsync(stream, file.FileName, StatementCsv.MaxRows, ct);
        var result = await statements.ImportAsync(companyId, bankAccountId, Path.GetFileName(file.FileName), content, ct);
        return StatusCode(StatusCodes.Status201Created, StatementImportResponse.From(result));
    }

    [HttpGet("{bankAccountId:guid}/statement-lines")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<StatementLineResponse>> Lines(Guid companyId, Guid bankAccountId, [FromQuery] bool? matched,
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        (await statements.ListLinesAsync(companyId, bankAccountId, matched, from, to, ct)).Select(StatementLineResponse.From);

    [HttpPost("{bankAccountId:guid}/statement-lines/auto-match")]
    [Authorize(Permissions.CashManage)]
    public async Task<object> AutoMatch(Guid companyId, Guid bankAccountId, CancellationToken ct) =>
        new { Matched = await statements.AutoMatchAsync(companyId, bankAccountId, ct) };

    [HttpPost("{bankAccountId:guid}/statement-lines/{lineId:guid}/match")]
    [Authorize(Permissions.CashManage)]
    public async Task<StatementLineResponse> Match(Guid companyId, Guid bankAccountId, Guid lineId, MatchRequest request, CancellationToken ct) =>
        StatementLineResponse.From(await statements.MatchAsync(companyId, bankAccountId, lineId, request, ct));

    [HttpDelete("{bankAccountId:guid}/statement-lines/{lineId:guid}/match")]
    [Authorize(Permissions.CashManage)]
    public async Task<StatementLineResponse> Unmatch(Guid companyId, Guid bankAccountId, Guid lineId, CancellationToken ct) =>
        StatementLineResponse.From(await statements.UnmatchAsync(companyId, bankAccountId, lineId, ct));

    /// <summary>Books a bank-only item (charges, interest) to an account and matches it.</summary>
    [HttpPost("{bankAccountId:guid}/statement-lines/{lineId:guid}/book")]
    [Authorize(Permissions.CashManage)]
    public async Task<ActionResult<CashbookEntryResponse>> Book(Guid companyId, Guid bankAccountId, Guid lineId, StatementLineEntryRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, CashbookEntryResponse.From(await statements.BookLineAsync(companyId, bankAccountId, lineId, request, ct)));

    [HttpGet("{bankAccountId:guid}/reconciliation")]
    [Authorize(Permissions.LedgerView)]
    public Task<ReconciliationPreview> Reconciliation(Guid companyId, Guid bankAccountId, [FromQuery] DateOnly asOf,
        [FromQuery] decimal? statementBalance, CancellationToken ct) =>
        reconciliations.PreviewAsync(companyId, bankAccountId, asOf, statementBalance, ct);

    [HttpGet("{bankAccountId:guid}/reconciliations")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<BankReconciliationResponse>> Reconciliations(Guid companyId, Guid bankAccountId, CancellationToken ct) =>
        (await reconciliations.ListAsync(companyId, bankAccountId, ct)).Select(BankReconciliationResponse.From);

    [HttpPost("{bankAccountId:guid}/reconciliations")]
    [Authorize(Permissions.CashReconcile)]
    public async Task<ActionResult<BankReconciliationResponse>> Complete(Guid companyId, Guid bankAccountId, CompleteReconciliationRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, BankReconciliationResponse.From(await reconciliations.CompleteAsync(companyId, bankAccountId, request, ct)));

    /// <summary>The bank reconciliation at cut-over for a bank account migrated from another system.</summary>
    [HttpGet("{bankAccountId:guid}/opening-position")]
    [Authorize(Permissions.LedgerView)]
    public async Task<ActionResult<BankOpeningPositionResponse>> OpeningPosition(Guid companyId, Guid bankAccountId, CancellationToken ct) =>
        await openings.GetAsync(companyId, bankAccountId, ct) is { } position ? BankOpeningPositionResponse.From(position) : NotFound();

    [HttpPut("{bankAccountId:guid}/opening-position")]
    [Authorize(Permissions.CashReconcile)]
    public async Task<BankOpeningPositionResponse> SetOpeningPosition(Guid companyId, Guid bankAccountId, SetBankOpeningRequest request, CancellationToken ct) =>
        BankOpeningPositionResponse.From(await openings.SetAsync(companyId, bankAccountId, request, ct));
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}")]
public sealed class CashController(CashService cash) : ControllerBase
{
    [HttpGet("transfers")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<TransferResponse>> Transfers(Guid companyId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        (await cash.ListTransfersAsync(companyId, from, to, ct)).Select(TransferResponse.From);

    [HttpPost("transfers")]
    [Authorize(Permissions.CashManage)]
    public async Task<ActionResult<TransferResponse>> Transfer(Guid companyId, TransferRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, TransferResponse.From(await cash.TransferAsync(companyId, request, ct)));

    [HttpPost("transfers/{transferId:guid}/void")]
    [Authorize(Permissions.CashManage)]
    public async Task<TransferResponse> VoidTransfer(Guid companyId, Guid transferId, VoidCashRequest request, CancellationToken ct) =>
        TransferResponse.From(await cash.VoidTransferAsync(companyId, transferId, request, ct));

    [HttpGet("cashbook-entries")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<CashbookEntryResponse>> Entries(Guid companyId, [FromQuery] Guid? bankAccountId, [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to, CancellationToken ct) =>
        (await cash.ListEntriesAsync(companyId, bankAccountId, from, to, ct)).Select(CashbookEntryResponse.From);

    [HttpGet("cashbook-entries/{entryId:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<CashbookEntryResponse> Entry(Guid companyId, Guid entryId, CancellationToken ct) =>
        CashbookEntryResponse.From(await cash.GetEntryAsync(companyId, entryId, ct));

    [HttpPost("cashbook-entries")]
    [Authorize(Permissions.CashManage)]
    public async Task<ActionResult<CashbookEntryResponse>> CreateEntry(Guid companyId, CashbookEntryRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, CashbookEntryResponse.From(await cash.CreateEntryAsync(companyId, request, ct)));

    [HttpPost("cashbook-entries/{entryId:guid}/void")]
    [Authorize(Permissions.CashManage)]
    public async Task<CashbookEntryResponse> VoidEntry(Guid companyId, Guid entryId, VoidCashRequest request, CancellationToken ct) =>
        CashbookEntryResponse.From(await cash.VoidEntryAsync(companyId, entryId, request, ct));
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}/mpesa")]
public sealed class MpesaController(MpesaService mpesa) : ControllerBase
{
    [HttpGet("endpoints")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<MpesaEndpointResponse>> Endpoints(Guid companyId, CancellationToken ct) =>
        (await mpesa.ListEndpointsAsync(companyId, ct)).Select(MpesaEndpointResponse.From);

    /// <summary>Registers a Paybill or Till. The response carries the callback URLs, with their secret, once only.</summary>
    [HttpPost("endpoints")]
    [Authorize(Permissions.SetupManage)]
    public async Task<ActionResult<MpesaEndpointResponse>> Register(Guid companyId, RegisterMpesaRequest request, CancellationToken ct)
    {
        var (endpoint, secret) = await mpesa.RegisterAsync(companyId, request, ct);
        var root = $"{Request.Scheme}://{Request.Host}{Request.PathBase}/api/v1/mpesa/c2b/{secret}";
        return StatusCode(StatusCodes.Status201Created,
            MpesaEndpointResponse.From(endpoint) with { ConfirmationUrl = $"{root}/confirmation", ValidationUrl = $"{root}/validation" });
    }

    [HttpDelete("endpoints/{endpointId:guid}")]
    [Authorize(Permissions.SetupManage)]
    public async Task<IActionResult> Deactivate(Guid companyId, Guid endpointId, CancellationToken ct)
    {
        await mpesa.DeactivateAsync(companyId, endpointId, ct);
        return NoContent();
    }

    /// <summary>The review queue: filter by status Suspense for payments waiting to be assigned.</summary>
    [HttpGet("transactions")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<MpesaTransactionResponse>> Transactions(Guid companyId, [FromQuery] MpesaStatus? status,
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        (await mpesa.ListAsync(companyId, status, from, to, ct)).Select(MpesaTransactionResponse.From);

    [HttpGet("missed-callbacks")]
    [Authorize(Permissions.CashReconcile)]
    public Task<MissedCallbackReport> MissedCallbacks(Guid companyId, [FromQuery] Guid bankAccountId, CancellationToken ct,
        [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null) =>
        mpesa.MissedCallbacksAsync(companyId, bankAccountId, from, to, ct);

    [HttpPost("missed-callbacks/{statementLineId:guid}/recover")]
    [Authorize(Permissions.CashManage)]
    public async Task<MpesaTransactionResponse> Recover(Guid companyId, Guid statementLineId, RecoverMpesaRequest request, CancellationToken ct) =>
        MpesaTransactionResponse.From(await mpesa.RecoverAsync(companyId, statementLineId, request, ct));

    [HttpPost("transactions/{transactionId:guid}/assign")]
    [Authorize(Permissions.CashManage)]
    public async Task<MpesaTransactionResponse> Assign(Guid companyId, Guid transactionId, AssignMpesaRequest request, CancellationToken ct) =>
        MpesaTransactionResponse.From(await mpesa.AssignAsync(companyId, transactionId, request, ct));
}

/// <summary>
/// Daraja C2B callbacks. Safaricom sends no token, so the URL carries the endpoint's secret. Restrict this
/// path to Safaricom's published IP addresses at the reverse proxy as well.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/v1/mpesa/c2b/{secret}")]
public sealed class MpesaCallbackController(MpesaService mpesa) : ControllerBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [HttpPost("validation")]
    public async Task<MpesaAck> Validation(string secret, CancellationToken ct)
    {
        await mpesa.EndpointForSecretAsync(secret, null, ct);
        return MpesaAck.Accepted;
    }

    [HttpPost("confirmation")]
    public async Task<MpesaAck> Confirmation(string secret, CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var raw = await reader.ReadToEndAsync(ct);
        if (raw.Length > 16_384) throw new DomainException("validation", "The callback is too large.");
        var request = JsonSerializer.Deserialize<MpesaC2BRequest>(raw, Json)
            ?? throw new DomainException("validation", "The callback has no body.");
        await mpesa.ReceiveAsync(secret, request, raw, ct);
        return MpesaAck.Accepted;
    }
}
