using Ecosys.Finance.Domain.Approvals;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ecosys.Finance.Infrastructure.Services.Trade;

public sealed record DocumentQuery(TradeDocumentKind? Kind = null, Guid? PartyId = null, DocumentStatus? Status = null,
    DateOnly? From = null, DateOnly? To = null, bool OutstandingOnly = false, int Page = 1, int PageSize = 50);

/// <summary>
/// Sales invoices and credit notes, supplier bills and credit notes. Drafts are free to change; posting
/// numbers the document and posts its journal in one transaction; a posted document is corrected by a credit
/// note or, while nothing is allocated to it, voided with a reversing journal.
/// </summary>
public sealed class TradeDocumentService(
    FinanceDbContext db,
    CompanyContext companies,
    JournalLineResolver resolver,
    TaxService taxes,
    PostingEngine posting,
    DocumentNumbering numbering,
    ApprovalPolicy approvals,
    AllocationService allocations,
    Etims.EtimsService etims,
    ICurrentUser user,
    TimeProvider clock,
    Messaging.Notifier notifier)
{
    public const string SupplierReferenceIndex = "ux_trade_documents_supplier_reference";

    public async Task<(List<TradeDocument> Items, int Total)> ListAsync(Guid companyId, TradeLedger ledger, DocumentQuery q, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.TradeDocuments.AsNoTracking().Where(d => d.CompanyId == companyId && d.Ledger == ledger);
        if (q.Kind is { } kind) query = query.Where(d => d.Kind == kind);
        if (q.PartyId is { } party) query = query.Where(d => d.PartyId == party);
        if (q.Status is { } status) query = query.Where(d => d.Status == status);
        if (q.From is { } from) query = query.Where(d => d.Date >= from);
        if (q.To is { } to) query = query.Where(d => d.Date <= to);
        if (q.OutstandingOnly) query = query.Where(d => d.Status == DocumentStatus.Posted && d.AllocatedAmount < d.Total);

        var pageSize = Math.Clamp(q.PageSize, 1, 200);
        var page = Math.Max(q.Page, 1);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(d => d.Date).ThenByDescending(d => d.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize).Include(d => d.Lines.OrderBy(l => l.LineNumber)).ToListAsync(ct);
        return (items, total);
    }

    public async Task<TradeDocument> GetAsync(Guid companyId, TradeLedger ledger, Guid documentId, CancellationToken ct) =>
        await db.TradeDocuments.Include(d => d.Lines.OrderBy(l => l.LineNumber))
            .SingleOrDefaultAsync(d => d.Id == documentId && d.CompanyId == companyId && d.Ledger == ledger, ct)
        ?? throw new NotFoundException("Document", documentId);

    public async Task<TradeDocument> CreateAsync(Guid companyId, TradeLedger ledger, TradeDocumentKind kind, TradeDocumentRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var party = await PartyAsync(companyId, ledger, request.PartyId, ct);
        var rate = request.ExchangeRate ?? await resolver.ExchangeRateAsync(company, party.CurrencyCode, request.Date, ct);
        await EnsureOriginalAsync(companyId, ledger, kind, party, request.OriginalDocumentId, ct);

        var document = TradeDocument.CreateDraft(party, kind, request.Date, request.DueDate, rate, request.Reference,
            request.Description, request.OriginalDocumentId, user.UserId, clock.GetUtcNow());
        await SetLinesAsync(company, document, request.Lines, ct);
        await EnsureUniqueSupplierReferenceAsync(document, ct);

        db.TradeDocuments.Add(document);
        await SaveAsync(ct);
        return document;
    }

    public async Task<TradeDocument> UpdateAsync(Guid companyId, TradeLedger ledger, Guid documentId, TradeDocumentRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var document = await GetAsync(companyId, ledger, documentId, ct);
        if (request.PartyId != document.PartyId)
            throw new DomainException("validation", $"A document's {ledger.PartyName().ToLowerInvariant()} cannot change. Delete the draft and create a new one.");
        if (request.OriginalDocumentId != document.OriginalDocumentId)
            throw new DomainException("validation", "The original document of a credit or debit note cannot change.");

        var party = await PartyAsync(companyId, ledger, request.PartyId, ct);
        var rate = request.ExchangeRate ?? await resolver.ExchangeRateAsync(company, party.CurrencyCode, request.Date, ct);
        document.UpdateHeader(request.Date, request.DueDate, rate, request.Reference, request.Description, party.PaymentTermsDays);
        await SetLinesAsync(company, document, request.Lines, ct);
        await EnsureUniqueSupplierReferenceAsync(document, ct);
        await SaveAsync(ct);
        return document;
    }

    public async Task DeleteDraftAsync(Guid companyId, TradeLedger ledger, Guid documentId, CancellationToken ct)
    {
        var document = await GetAsync(companyId, ledger, documentId, ct);
        if (document.Status != DocumentStatus.Draft)
            throw new DomainException("not_draft", "Only a draft can be deleted. Void a posted document instead.");
        db.TradeDocuments.Remove(document);
        await db.SaveChangesAsync(ct);
    }

    public async Task<TradeDocument> SubmitAsync(Guid companyId, TradeLedger ledger, Guid documentId, CancellationToken ct)
    {
        var document = await GetAsync(companyId, ledger, documentId, ct);
        document.Submit(user.UserId, clock.GetUtcNow());
        notifier.ToAudience(companyId, Messaging.Audiences.PayablesApprovers, "Approval", $"{TradeNaming.DocumentName(ledger, document.Kind)} awaiting approval",
            $"{document.Reference ?? document.Description} for {document.CurrencyCode} {document.Total:#,##0.00}, submitted by {user.UserId}.", Link(document));
        await SaveAsync(ct);
        return document;
    }

    public async Task<TradeDocument> ReturnToDraftAsync(Guid companyId, TradeLedger ledger, Guid documentId, CancellationToken ct)
    {
        var document = await GetAsync(companyId, ledger, documentId, ct);
        document.ReturnToDraft();
        notifier.ToUser(companyId, document.CreatedBy, "Approval", $"{TradeNaming.DocumentName(ledger, document.Kind)} returned to you",
            $"{document.Reference ?? document.Description} was returned by {user.UserId}.", Link(document));
        await SaveAsync(ct);
        return document;
    }

    /// <summary>
    /// Numbers and posts the document. Supplier documents need approval within the approver's limit. A sales
    /// invoice that takes the customer over their credit limit is refused unless the caller may override it.
    /// A credit note is allocated to its original document.
    /// </summary>
    public async Task<TradeDocument> PostAsync(Guid companyId, TradeLedger ledger, Guid documentId, bool overrideCreditLimit, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var document = await GetAsync(companyId, ledger, documentId, ct);
        document.EnsureCanPost(user.UserId);
        var party = await PartyAsync(companyId, ledger, document.PartyId, ct);
        var currencies = await companies.CurrenciesAsync(company, ct);
        var baseAmount = Money.Round(document.Total * document.ExchangeRate, currencies.BaseDecimals);

        if (ledger == TradeLedger.Payables)
            await approvals.EnsureCanApproveAsync(companyId, ApprovalDocumentType.SupplierBill, user.UserId, baseAmount, company.BaseCurrency, ct, document.Id);
        if (ledger == TradeLedger.Receivables && document.Kind.IsCharge() && party.CreditLimit is { } limit && !overrideCreditLimit)
        {
            var exposure = await TradeBalances.PartyBaseBalanceAsync(db, companyId, ledger, party.Id, ct);
            if (exposure + baseAmount > limit)
                throw new DomainException("credit_limit_exceeded",
                    $"Customer {party.Code} owes {exposure} {company.BaseCurrency}; this invoice of {baseAmount} would exceed the credit limit of {limit}.");
        }

        var taxCodes = await taxes.LoadAsync(companyId, TaxIds(document), ct);
        await ValidateLineAccountsAsync(companyId, document.CurrencyCode, document.Lines.Select(l => (l.AccountId, l.BranchId, l.Dimensions)), ct);
        var original = document.OriginalDocumentId is { } originalId
            ? await db.TradeDocuments.SingleAsync(d => d.Id == originalId, ct)
            : null;
        if (original is not null && document.Kind == TradeDocumentKind.CreditNote) await EnsureCreditWithinOriginalAsync(document, original, ct);

        await posting.ExecuteInTransactionAsync(async () =>
        {
            var series = TradeNaming.Series(ledger, document.Kind);
            var number = await numbering.NextAsync(company.TenantId, companyId, document.Date, series, ct);
            var journal = await posting.PostDocumentAsync(company, new DocumentPosting(
                ledger.SourceSystem(), number, TradeNaming.DocumentKey(document), document.Date,
                $"{TradeNaming.DocumentName(ledger, document.Kind)} {number} {party.Name}", document.Reference ?? number,
                document.BuildJournal(party.ControlAccountId, taxCodes)), ct);
            document.MarkPosted(number, journal.Id, party.ControlAccountId, user.UserId, clock.GetUtcNow(), currencies.BaseDecimals);
            if (ledger == TradeLedger.Payables)
                notifier.ToUser(companyId, document.CreatedBy, "Approval", $"{TradeNaming.DocumentName(ledger, document.Kind)} {number} approved",
                    $"Approved and posted by {user.UserId}.", Link(document));
            await etims.QueueAsync(company, party, document, original, taxCodes, currencies.DecimalsOf(document.CurrencyCode), ct);

            if (document.Kind == TradeDocumentKind.CreditNote && original is { Outstanding: > 0 } && original.ControlAccountId == party.ControlAccountId)
            {
                await allocations.ApplyAsync(company, document, original, Math.Min(document.Total, original.Outstanding),
                    AllocationService.Later(document.Date, original.Date), ct);
            }
            await db.SaveChangesAsync(ct);
        }, ct);
        return document;
    }

    /// <summary>
    /// Cancels a posted document with a reversing journal. Refused while anything is allocated to it: reverse
    /// the allocations first. A sales invoice already signed by eTIMS is corrected with a credit note instead.
    /// </summary>
    public async Task<TradeDocument> VoidAsync(Guid companyId, TradeLedger ledger, Guid documentId, VoidRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var document = await GetAsync(companyId, ledger, documentId, ct);
        var date = request.Date ?? document.Date;
        document.Void(user.UserId, request.Reason, date, clock.GetUtcNow());

        await posting.ExecuteInTransactionAsync(async () =>
        {
            await etims.CancelForVoidAsync(document, ct);
            var journal = await db.JournalEntries.Include(j => j.Lines).SingleAsync(j => j.Id == document.JournalId, ct);
            await posting.ReverseCoreAsync(company, journal, new ReverseJournalRequest(date, $"Void {document.Number}: {request.Reason}"), ct);
            await db.SaveChangesAsync(ct);
        }, ct);
        return document;
    }

    internal static IEnumerable<Guid> TaxIds(TradeDocument document) =>
        document.Lines.SelectMany(l => new[] { l.TaxCodeId, l.WithholdingTaxCodeId }).OfType<Guid>();

    internal async Task<Party> PartyAsync(Guid companyId, TradeLedger ledger, Guid partyId, CancellationToken ct) =>
        await db.Parties.AsNoTracking().SingleOrDefaultAsync(p => p.Id == partyId && p.CompanyId == companyId && p.Ledger == ledger, ct)
        ?? throw new NotFoundException(ledger.PartyName(), partyId);

    private async Task SetLinesAsync(Company company, TradeDocument document, IReadOnlyList<TradeLineRequest>? lines, CancellationToken ct)
    {
        if (lines is null || lines.Count == 0)
            throw new DomainException("validation", "A document needs at least one line.");
        var specs = lines.Select(l => new TradeLineSpec(l.AccountId, l.Description, l.Quantity, l.UnitPrice, l.DiscountPercent ?? 0m,
            l.TaxCodeId, l.WithholdingTaxCodeId, l.BranchId, l.Dimensions)).ToList();
        await ValidateLineAccountsAsync(company.Id, document.CurrencyCode, specs.Select(s => (s.AccountId, s.BranchId, s.Dimensions)), ct);

        var taxIds = specs.SelectMany(s => new[] { s.TaxCodeId, s.WithholdingTaxCodeId }).OfType<Guid>();
        var taxCodes = await taxes.LoadAsync(company.Id, taxIds, ct);
        var decimals = (await companies.CurrenciesAsync(company, ct)).DecimalsOf(document.CurrencyCode);
        document.SetLines(specs, taxCodes, decimals);
    }

    /// <summary>Line accounts take postings in the document currency and are never control accounts.</summary>
    private async Task ValidateLineAccountsAsync(Guid companyId, string currency, IEnumerable<(Guid AccountId, Guid? BranchId, Domain.Ledger.LineDimensions Dimensions)> lines, CancellationToken ct)
    {
        var list = lines.ToList();
        await resolver.ValidateAsync(companyId, list.Select(l => new LineCheck(l.AccountId, currency, l.BranchId, l.Dimensions)), JournalType.System, ct);
        var ids = list.Select(l => l.AccountId).Distinct().ToList();
        var control = await db.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id) && a.IsControlAccount).Select(a => a.Code).FirstOrDefaultAsync(ct);
        if (control is not null)
            throw new DomainException("control_account", $"Account {control} is a control account and cannot be used on a document line.");
    }

    private async Task EnsureOriginalAsync(Guid companyId, TradeLedger ledger, TradeDocumentKind kind, Party party, Guid? originalId, CancellationToken ct)
    {
        if (kind == TradeDocumentKind.CreditNote && ledger == TradeLedger.Receivables && originalId is null)
            throw new DomainException("validation", "A sales credit note must name the invoice it corrects.");
        if (kind == TradeDocumentKind.DebitNote && ledger == TradeLedger.Receivables && originalId is null)
            throw new DomainException("validation", "A sales debit note must name the invoice it adds to.");
        if (originalId is not { } id) return;

        var original = await db.TradeDocuments.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id && d.CompanyId == companyId && d.Ledger == ledger, ct)
            ?? throw new NotFoundException("Document", id);
        if (original.Kind != TradeDocumentKind.Invoice || original.Status != DocumentStatus.Posted || original.PartyId != party.Id)
            throw new DomainException("validation", $"The original document must be a posted {(ledger == TradeLedger.Receivables ? "invoice" : "bill")} of the same {ledger.PartyName().ToLowerInvariant()}.");
    }

    /// <summary>Credit notes against one invoice cannot together exceed it.</summary>
    private async Task EnsureCreditWithinOriginalAsync(TradeDocument creditNote, TradeDocument original, CancellationToken ct)
    {
        if (original.Status != DocumentStatus.Posted)
            throw new DomainException("validation", $"The original document {original.Number} is {original.Status.ToString().ToLowerInvariant()}.");
        var credited = await db.TradeDocuments.AsNoTracking()
            .Where(d => d.OriginalDocumentId == original.Id && d.Kind == TradeDocumentKind.CreditNote && d.Status == DocumentStatus.Posted && d.Id != creditNote.Id)
            .SumAsync(d => d.Total, ct);
        if (credited + creditNote.Total > original.Total)
            throw new DomainException("credit_exceeds_original",
                $"Credit notes would total {credited + creditNote.Total}, more than the {original.Total} of {original.Number}.");
    }

    /// <summary>A supplier's invoice number may be entered only once, the most common duplicate payment.</summary>
    private async Task EnsureUniqueSupplierReferenceAsync(TradeDocument document, CancellationToken ct)
    {
        if (document.Ledger != TradeLedger.Payables) return;
        if (document.Reference is null)
            throw new DomainException("validation", "Enter the supplier's document number as the reference.");
        var reference = document.Reference.ToLowerInvariant();
        var duplicate = await db.TradeDocuments.AsNoTracking()
            .Where(d => d.Id != document.Id && d.CompanyId == document.CompanyId && d.Ledger == TradeLedger.Payables && d.PartyId == document.PartyId
                && d.Kind == document.Kind && d.Status != DocumentStatus.Voided && d.Reference != null && d.Reference.ToLower() == reference)
            .Select(d => d.Number ?? "a draft").FirstOrDefaultAsync(ct);
        if (duplicate is not null)
            throw new ConflictException("duplicate_supplier_reference", $"Supplier document {document.Reference} is already entered ({duplicate}).");
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("concurrent_change", "The document was changed by someone else. Reload and try again.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: SupplierReferenceIndex })
        {
            throw new ConflictException("duplicate_supplier_reference", "This supplier document number is already entered.");
        }
    }

    /// <summary>Where the document opens in the web app.</summary>
    internal static string Link(TradeDocument d) => (d.Ledger, d.Kind) switch
    {
        (TradeLedger.Receivables, TradeDocumentKind.Invoice) => $"/sales-invoices/{d.Id}",
        (TradeLedger.Receivables, TradeDocumentKind.DebitNote) => $"/sales-debit-notes/{d.Id}",
        (TradeLedger.Receivables, _) => $"/sales-credit-notes/{d.Id}",
        (TradeLedger.Payables, TradeDocumentKind.Invoice) => $"/bills/{d.Id}",
        (TradeLedger.Payables, TradeDocumentKind.DebitNote) => $"/supplier-debit-notes/{d.Id}",
        _ => $"/supplier-credit-notes/{d.Id}",
    };
}
