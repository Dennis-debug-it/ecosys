using Microsoft.AspNetCore.RateLimiting;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services.Trade;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

/// <summary>
/// Shared by the receivables and payables controllers. Reads need ledger view; each ledger names the
/// permissions that manage and approve its records.
/// </summary>
public abstract class TradeControllerBase(TradeLedger ledger) : ControllerBase
{
    protected TradeLedger Ledger { get; } = ledger;

    protected string ManagePermission => Ledger == TradeLedger.Receivables ? Permissions.ReceivablesManage : Permissions.PayablesManage;

    /// <summary>Receivables documents are posted by whoever manages them; payables need a separate approver.</summary>
    protected string ApprovePermission => Ledger == TradeLedger.Receivables ? Permissions.ReceivablesManage : Permissions.PayablesApprove;

    protected void Require(string permission)
    {
        if (!MultiFactor.Has(HttpContext, permission))
            throw new UnauthorizedAccessException($"This needs the {permission} permission.");
    }
}

public abstract class PartiesControllerBase(TradeLedger ledger, PartyService parties, TradeReports reports) : TradeControllerBase(ledger)
{
    protected PartyService Parties { get; } = parties;

    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<PartyResponse>> List(Guid companyId, [FromQuery] string? search, [FromQuery] bool includeInactive, CancellationToken ct) =>
        (await Parties.ListAsync(companyId, Ledger, search, includeInactive, ct)).Select(PartyResponse.From);

    [HttpGet("{partyId:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<PartyResponse> Get(Guid companyId, Guid partyId, CancellationToken ct) =>
        PartyResponse.From(await Parties.GetAsync(companyId, Ledger, partyId, ct));

    [HttpPost]
    public async Task<ActionResult<PartyResponse>> Create(Guid companyId, CreatePartyRequest request, CancellationToken ct)
    {
        Require(ManagePermission);
        return StatusCode(StatusCodes.Status201Created, PartyResponse.From(await Parties.CreateAsync(companyId, Ledger, request, ct)));
    }

    [HttpPut("{partyId:guid}")]
    public async Task<PartyResponse> Update(Guid companyId, Guid partyId, UpdatePartyRequest request, CancellationToken ct)
    {
        Require(ManagePermission);
        return PartyResponse.From(await Parties.UpdateAsync(companyId, Ledger, partyId, request, ct));
    }

    /// <summary>Everything raised and settled in a period, with a running balance and ageing at the end date.</summary>
    [HttpGet("{partyId:guid}/statement")]
    [Authorize(Permissions.LedgerView)]
    public Task<PartyStatement> Statement(Guid companyId, Guid partyId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        reports.StatementAsync(companyId, Ledger, partyId, from, to, ct);

    [EnableRateLimiting(RateLimits.Heavy)]
    [HttpGet("{partyId:guid}/statement.pdf")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IActionResult> StatementPdf(Guid companyId, Guid partyId, [FromQuery] DateOnly from, [FromQuery] DateOnly to,
        [FromServices] Infrastructure.Exports.DocumentPdfs pdfs, CancellationToken ct)
    {
        await Parties.GetAsync(companyId, Ledger, partyId, ct);
        var file = await pdfs.StatementAsync(companyId, partyId, from, to, ct);
        return File(file.Content, file.ContentType, file.FileName);
    }
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}/customers")]
public sealed class CustomersController(PartyService parties, TradeReports reports)
    : PartiesControllerBase(TradeLedger.Receivables, parties, reports);

[ApiController]
[Route("api/v1/companies/{companyId:guid}/suppliers")]
public sealed class SuppliersController(PartyService parties, TradeReports reports, SupplierStatementService statements)
    : PartiesControllerBase(TradeLedger.Payables, parties, reports)
{
    /// <summary>Matches a supplier's statement against the bills, notes and payments in the books.</summary>
    [HttpPost("{supplierId:guid}/statement-reconciliation")]
    [Authorize(Permissions.LedgerView)]
    public Task<SupplierStatementReconciliation> ReconcileStatement(Guid companyId, Guid supplierId, SupplierStatementRequest request, CancellationToken ct) =>
        statements.ReconcileAsync(companyId, supplierId, request, ct);

    [HttpGet("{supplierId:guid}/bank-detail-changes")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<BankDetailChangeResponse>> BankChanges(Guid companyId, Guid supplierId, CancellationToken ct) =>
        (await Parties.ListBankChangesAsync(companyId, supplierId, ct)).Select(BankDetailChangeResponse.From);

    /// <summary>Requests new bank details. They apply only once another user approves them.</summary>
    [HttpPost("{supplierId:guid}/bank-detail-changes")]
    [Authorize(Permissions.PayablesManage)]
    public async Task<ActionResult<BankDetailChangeResponse>> RequestBankChange(Guid companyId, Guid supplierId, BankDetailChangeRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, BankDetailChangeResponse.From(await Parties.RequestBankChangeAsync(companyId, supplierId, request, ct)));

    [HttpPost("{supplierId:guid}/bank-detail-changes/{changeId:guid}/approve")]
    [Authorize(Permissions.PayablesApprove)]
    public async Task<BankDetailChangeResponse> ApproveBankChange(Guid companyId, Guid supplierId, Guid changeId, CancellationToken ct) =>
        BankDetailChangeResponse.From(await Parties.ApproveBankChangeAsync(companyId, supplierId, changeId, ct));

    [HttpDelete("{supplierId:guid}/bank-detail-changes/{changeId:guid}")]
    [Authorize(Permissions.PayablesApprove)]
    public async Task<IActionResult> RejectBankChange(Guid companyId, Guid supplierId, Guid changeId, CancellationToken ct)
    {
        await Parties.RejectBankChangeAsync(companyId, supplierId, changeId, ct);
        return NoContent();
    }
}

public abstract class TradeDocumentsControllerBase(TradeLedger ledger, TradeDocumentKind kind, TradeDocumentService documents, AllocationService allocations)
    : TradeControllerBase(ledger)
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<PagedResponse<TradeDocumentResponse>> List(Guid companyId, [FromQuery] Guid? partyId, [FromQuery] DocumentStatus? status,
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] bool outstandingOnly, CancellationToken ct,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var query = new DocumentQuery(kind, partyId, status, from, to, outstandingOnly, page, pageSize);
        var (items, total) = await documents.ListAsync(companyId, Ledger, query, ct);
        return new PagedResponse<TradeDocumentResponse>(items.Select(TradeDocumentResponse.From).ToList(), query.Page, query.PageSize, total);
    }

    [HttpGet("{documentId:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<TradeDocumentResponse> Get(Guid companyId, Guid documentId, CancellationToken ct) =>
        TradeDocumentResponse.From(await Load(companyId, documentId, ct));

    /// <summary>The document as a PDF: a tax invoice or credit note with its eTIMS signature once KRA has signed it.</summary>
    [EnableRateLimiting(RateLimits.Heavy)]
    [HttpGet("{documentId:guid}/pdf")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IActionResult> Pdf(Guid companyId, Guid documentId, [FromServices] Infrastructure.Exports.DocumentPdfs pdfs, CancellationToken ct)
    {
        await Load(companyId, documentId, ct);
        var file = await pdfs.DocumentAsync(companyId, documentId, ct);
        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpPost]
    public async Task<ActionResult<TradeDocumentResponse>> Create(Guid companyId, TradeDocumentRequest request, CancellationToken ct)
    {
        Require(ManagePermission);
        return StatusCode(StatusCodes.Status201Created, TradeDocumentResponse.From(await documents.CreateAsync(companyId, Ledger, kind, request, ct)));
    }

    [HttpPut("{documentId:guid}")]
    public async Task<TradeDocumentResponse> Update(Guid companyId, Guid documentId, TradeDocumentRequest request, CancellationToken ct)
    {
        Require(ManagePermission);
        await Load(companyId, documentId, ct);
        return TradeDocumentResponse.From(await documents.UpdateAsync(companyId, Ledger, documentId, request, ct));
    }

    [HttpDelete("{documentId:guid}")]
    public async Task<IActionResult> Delete(Guid companyId, Guid documentId, CancellationToken ct)
    {
        Require(ManagePermission);
        await Load(companyId, documentId, ct);
        await documents.DeleteDraftAsync(companyId, Ledger, documentId, ct);
        return NoContent();
    }

    [HttpPost("{documentId:guid}/submit")]
    public async Task<TradeDocumentResponse> Submit(Guid companyId, Guid documentId, CancellationToken ct)
    {
        Require(ManagePermission);
        await Load(companyId, documentId, ct);
        return TradeDocumentResponse.From(await documents.SubmitAsync(companyId, Ledger, documentId, ct));
    }

    [HttpPost("{documentId:guid}/return")]
    public async Task<TradeDocumentResponse> ReturnToDraft(Guid companyId, Guid documentId, CancellationToken ct)
    {
        Require(ApprovePermission);
        await Load(companyId, documentId, ct);
        return TradeDocumentResponse.From(await documents.ReturnToDraftAsync(companyId, Ledger, documentId, ct));
    }

    /// <summary>Numbers and posts the document. Overriding a customer's credit limit needs its own permission.</summary>
    [HttpPost("{documentId:guid}/post")]
    public async Task<TradeDocumentResponse> Post(Guid companyId, Guid documentId, [FromQuery] bool overrideCreditLimit, CancellationToken ct)
    {
        Require(ApprovePermission);
        if (overrideCreditLimit) Require(Permissions.ReceivablesCreditOverride);
        await Load(companyId, documentId, ct);
        return TradeDocumentResponse.From(await documents.PostAsync(companyId, Ledger, documentId, overrideCreditLimit, ct));
    }

    [HttpPost("{documentId:guid}/void")]
    public async Task<TradeDocumentResponse> Void(Guid companyId, Guid documentId, VoidRequest request, CancellationToken ct)
    {
        Require(ApprovePermission);
        await Load(companyId, documentId, ct);
        return TradeDocumentResponse.From(await documents.VoidAsync(companyId, Ledger, documentId, request, ct));
    }

    [HttpGet("{documentId:guid}/allocations")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<AllocationResponse>> Allocations(Guid companyId, Guid documentId, CancellationToken ct)
    {
        await Load(companyId, documentId, ct);
        return (await allocations.ListForDocumentAsync(companyId, Ledger, documentId, ct)).Select(AllocationResponse.From);
    }

    /// <summary>Applies an unallocated credit note to an invoice or bill.</summary>
    [HttpPost("{documentId:guid}/allocations")]
    public async Task<ActionResult<AllocationResponse>> Allocate(Guid companyId, Guid documentId, AllocateRequest request, CancellationToken ct)
    {
        Require(ManagePermission);
        if (kind != TradeDocumentKind.CreditNote) return NotFound();
        return StatusCode(StatusCodes.Status201Created,
            AllocationResponse.From(await allocations.AllocateCreditNoteAsync(companyId, Ledger, documentId, request, ct)));
    }

    /// <summary>Each route serves one kind of document; another kind's id is not found here.</summary>
    private async Task<TradeDocument> Load(Guid companyId, Guid documentId, CancellationToken ct)
    {
        var document = await documents.GetAsync(companyId, Ledger, documentId, ct);
        return document.Kind == kind ? document : throw new Domain.Common.NotFoundException("Document", documentId);
    }
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}/sales-invoices")]
public sealed class SalesInvoicesController(TradeDocumentService documents, AllocationService allocations)
    : TradeDocumentsControllerBase(TradeLedger.Receivables, TradeDocumentKind.Invoice, documents, allocations);

[ApiController]
[Route("api/v1/companies/{companyId:guid}/sales-credit-notes")]
public sealed class SalesCreditNotesController(TradeDocumentService documents, AllocationService allocations)
    : TradeDocumentsControllerBase(TradeLedger.Receivables, TradeDocumentKind.CreditNote, documents, allocations);

[ApiController]
[Route("api/v1/companies/{companyId:guid}/bills")]
public sealed class BillsController(TradeDocumentService documents, AllocationService allocations)
    : TradeDocumentsControllerBase(TradeLedger.Payables, TradeDocumentKind.Invoice, documents, allocations);

[ApiController]
[Route("api/v1/companies/{companyId:guid}/supplier-credit-notes")]
public sealed class SupplierCreditNotesController(TradeDocumentService documents, AllocationService allocations)
    : TradeDocumentsControllerBase(TradeLedger.Payables, TradeDocumentKind.CreditNote, documents, allocations);

[ApiController]
[Route("api/v1/companies/{companyId:guid}/sales-debit-notes")]
public sealed class SalesDebitNotesController(TradeDocumentService documents, AllocationService allocations)
    : TradeDocumentsControllerBase(TradeLedger.Receivables, TradeDocumentKind.DebitNote, documents, allocations);

[ApiController]
[Route("api/v1/companies/{companyId:guid}/supplier-debit-notes")]
public sealed class SupplierDebitNotesController(TradeDocumentService documents, AllocationService allocations)
    : TradeDocumentsControllerBase(TradeLedger.Payables, TradeDocumentKind.DebitNote, documents, allocations);

public abstract class SettlementsControllerBase(TradeLedger ledger, SettlementService settlements, AllocationService allocations)
    : TradeControllerBase(ledger)
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<PagedResponse<SettlementResponse>> List(Guid companyId, [FromQuery] Guid? partyId, [FromQuery] DocumentStatus? status,
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var (items, total) = await settlements.ListAsync(companyId, Ledger, partyId, status, from, to, page, pageSize, ct);
        return new PagedResponse<SettlementResponse>(items.Select(SettlementResponse.From).ToList(), page, pageSize, total);
    }

    [HttpGet("{settlementId:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<SettlementResponse> Get(Guid companyId, Guid settlementId, CancellationToken ct) =>
        SettlementResponse.From(await settlements.GetAsync(companyId, Ledger, settlementId, ct));

    /// <summary>A receipt is posted at once. A payment is created as a draft for approval.</summary>
    [HttpPost]
    public async Task<ActionResult<SettlementResponse>> Create(Guid companyId, SettlementRequest request, CancellationToken ct)
    {
        Require(ManagePermission);
        return StatusCode(StatusCodes.Status201Created, SettlementResponse.From(await settlements.CreateAsync(companyId, Ledger, request, ct)));
    }

    [HttpPost("{settlementId:guid}/void")]
    public async Task<SettlementResponse> Void(Guid companyId, Guid settlementId, VoidRequest request, CancellationToken ct)
    {
        Require(ApprovePermission);
        return SettlementResponse.From(await settlements.VoidAsync(companyId, Ledger, settlementId, request, ct));
    }

    [HttpGet("{settlementId:guid}/allocations")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<AllocationResponse>> Allocations(Guid companyId, Guid settlementId, CancellationToken ct) =>
        (await allocations.ListForDocumentAsync(companyId, Ledger, settlementId, ct)).Select(AllocationResponse.From);

    /// <summary>Applies the unallocated part of a posted receipt or payment to an invoice or bill.</summary>
    [HttpPost("{settlementId:guid}/allocations")]
    public async Task<ActionResult<AllocationResponse>> Allocate(Guid companyId, Guid settlementId, AllocateRequest request, CancellationToken ct)
    {
        Require(ManagePermission);
        return StatusCode(StatusCodes.Status201Created,
            AllocationResponse.From(await allocations.AllocateSettlementAsync(companyId, Ledger, settlementId, request, ct)));
    }
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}/receipts")]
public sealed class ReceiptsController(SettlementService settlements, AllocationService allocations)
    : SettlementsControllerBase(TradeLedger.Receivables, settlements, allocations);

[ApiController]
[Route("api/v1/companies/{companyId:guid}/payments")]
public sealed class PaymentsController(SettlementService settlements, AllocationService allocations)
    : SettlementsControllerBase(TradeLedger.Payables, settlements, allocations)
{
    private readonly SettlementService _settlements = settlements;

    [HttpDelete("{settlementId:guid}")]
    [Authorize(Permissions.PayablesManage)]
    public async Task<IActionResult> Delete(Guid companyId, Guid settlementId, CancellationToken ct)
    {
        await _settlements.DeleteDraftAsync(companyId, Ledger, settlementId, ct);
        return NoContent();
    }

    [HttpPost("{settlementId:guid}/submit")]
    [Authorize(Permissions.PayablesManage)]
    public async Task<SettlementResponse> Submit(Guid companyId, Guid settlementId, CancellationToken ct) =>
        SettlementResponse.From(await _settlements.SubmitAsync(companyId, Ledger, settlementId, ct));

    [HttpPost("{settlementId:guid}/return")]
    [Authorize(Permissions.PayablesApprove)]
    public async Task<SettlementResponse> ReturnToDraft(Guid companyId, Guid settlementId, CancellationToken ct) =>
        SettlementResponse.From(await _settlements.ReturnToDraftAsync(companyId, Ledger, settlementId, ct));

    /// <summary>Approves and posts a submitted payment. The approver must not be its preparer.</summary>
    [HttpPost("{settlementId:guid}/post")]
    [Authorize(Permissions.PayablesApprove)]
    public async Task<SettlementResponse> Post(Guid companyId, Guid settlementId, CancellationToken ct) =>
        SettlementResponse.From(await _settlements.PostAsync(companyId, Ledger, settlementId, ct));

    /// <summary>Drafts one payment per supplier for the bills due by a date.</summary>
    [HttpPost("~/api/v1/companies/{companyId:guid}/payment-runs")]
    [Authorize(Permissions.PayablesManage)]
    public async Task<ActionResult<IEnumerable<SettlementResponse>>> PaymentRun(Guid companyId, PaymentRunRequest request, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, (await _settlements.PaymentRunAsync(companyId, request, ct)).Select(SettlementResponse.From).ToList());
}

public abstract class TradeLedgerControllerBase(TradeLedger ledger, TradeReports reports, AllocationService allocations) : TradeControllerBase(ledger)
{
    [HttpGet("ageing")]
    [Authorize(Permissions.LedgerView)]
    public Task<AgeingReport> Ageing(Guid companyId, [FromQuery] DateOnly asOf, [FromQuery] Guid? partyId, CancellationToken ct) =>
        reports.AgeingAsync(companyId, Ledger, asOf, partyId, ct);

    /// <summary>Open items per control account against the general ledger balance of that account.</summary>
    [HttpGet("reconciliation")]
    [Authorize(Permissions.LedgerView)]
    public Task<ControlReconciliation> Reconciliation(Guid companyId, [FromQuery] DateOnly asOf, CancellationToken ct) =>
        reports.ReconcileAsync(companyId, Ledger, asOf, ct);

    [HttpPost("allocations/{allocationId:guid}/reverse")]
    public async Task<AllocationResponse> ReverseAllocation(Guid companyId, Guid allocationId, ReverseAllocationRequest request, CancellationToken ct)
    {
        Require(ManagePermission);
        return AllocationResponse.From(await allocations.ReverseAsync(companyId, Ledger, allocationId, request, ct));
    }
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}/receivables")]
public sealed class ReceivablesController(TradeReports reports, AllocationService allocations)
    : TradeLedgerControllerBase(TradeLedger.Receivables, reports, allocations);

[ApiController]
[Route("api/v1/companies/{companyId:guid}/payables")]
public sealed class PayablesController(TradeReports reports, AllocationService allocations)
    : TradeLedgerControllerBase(TradeLedger.Payables, reports, allocations);
