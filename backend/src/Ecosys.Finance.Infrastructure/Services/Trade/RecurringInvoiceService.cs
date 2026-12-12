using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Messaging;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services.Messaging;
using Ecosys.Finance.Infrastructure.Services.Scheduling;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ecosys.Finance.Infrastructure.Services.Trade;

public sealed record RecurringInvoiceRequest(
    Guid CustomerId,
    string Name,
    string? Reference,
    string? Description,
    RecurrenceFrequency Frequency,
    int Interval,
    DateOnly StartDate,
    DateOnly? EndDate,
    int? Occurrences,
    bool EmailToCustomer,
    IReadOnlyList<RecurringInvoiceLine> Lines);

/// <summary>Recurring sales invoices, and the scheduled job that raises, posts and optionally emails each one.</summary>
public sealed class RecurringInvoiceService(
    FinanceDbContext db,
    CompanyContext companies,
    TradeDocumentService documents,
    EmailService emails,
    ICurrentUser user,
    TimeProvider clock,
    ILogger<RecurringInvoiceService> logger) : IScheduledJob
{
    public const int MaxCatchUp = 12;

    public string Name => "recurring-invoices";

    public async Task<List<RecurringInvoice>> ListAsync(Guid companyId, Guid? customerId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.RecurringInvoices.AsNoTracking()
            .Where(r => r.CompanyId == companyId && (customerId == null || r.CustomerId == customerId))
            .OrderBy(r => r.Name)
            .ToListAsync(ct);
    }

    public async Task<RecurringInvoice> GetAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.RecurringInvoices.SingleOrDefaultAsync(r => r.Id == id && r.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Recurring invoice", id);

    /// <summary>The invoices raised so far, newest first.</summary>
    public async Task<List<TradeDocument>> InvoicesAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        await GetAsync(companyId, id, ct);
        var ids = db.RecurringInvoiceRuns.Where(r => r.TemplateId == id).Select(r => r.DocumentId);
        return await db.TradeDocuments.AsNoTracking().Where(d => ids.Contains(d.Id)).OrderByDescending(d => d.Date).ToListAsync(ct);
    }

    public async Task<RecurringInvoice> CreateAsync(Guid companyId, RecurringInvoiceRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        await ValidateAsync(companyId, request, ct);
        var template = RecurringInvoice.Create(companyId, request.CustomerId, request.Name, request.Reference, request.Description,
            request.Frequency, request.Interval, request.StartDate, request.EndDate, request.Occurrences, request.EmailToCustomer,
            request.Lines ?? [], user.UserId, clock.GetUtcNow());
        db.RecurringInvoices.Add(template);
        await JobTenant.EnsureAsync(db, JobTenant.Scheduler, company.TenantId, ct);
        await SaveAsync(ct);
        return template;
    }

    public async Task<RecurringInvoice> UpdateAsync(Guid companyId, Guid id, RecurringInvoiceRequest request, CancellationToken ct)
    {
        var template = await GetAsync(companyId, id, ct);
        if (request.CustomerId != template.CustomerId)
            throw new DomainException("validation", "The customer cannot change. End this recurring invoice and create a new one.");
        await ValidateAsync(companyId, request, ct);
        template.Update(request.Name, request.Reference, request.Description, request.Frequency, request.Interval, request.StartDate,
            request.EndDate, request.Occurrences, request.EmailToCustomer, request.Lines ?? []);
        await SaveAsync(ct);
        return template;
    }

    public async Task DeleteAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var template = await GetAsync(companyId, id, ct);
        if (template.PostedCount > 0)
            throw new DomainException("recurring_has_postings", "This recurring invoice has raised invoices. End it instead of deleting it.");
        db.RecurringInvoices.Remove(template);
        await SaveAsync(ct);
    }

    public Task<RecurringInvoice> PauseAsync(Guid companyId, Guid id, CancellationToken ct) => ChangeAsync(companyId, id, t => t.Pause(), ct);

    public Task<RecurringInvoice> ResumeAsync(Guid companyId, Guid id, CancellationToken ct) => ChangeAsync(companyId, id, t => t.Resume(), ct);

    public Task<RecurringInvoice> EndAsync(Guid companyId, Guid id, CancellationToken ct) => ChangeAsync(companyId, id, t => t.End(), ct);

    public Task RunAsync(CancellationToken ct) => ProcessDueAsync(BusinessDate.Today(clock), null, ct);

    public async Task<int> ProcessDueAsync(DateOnly today, Guid? companyId, CancellationToken ct)
    {
        var due = await db.RecurringInvoices.AsNoTracking()
            .Where(r => r.Status == RecurringStatus.Active && r.NextRunDate <= today && (companyId == null || r.CompanyId == companyId))
            .Select(r => r.Id)
            .ToListAsync(ct);
        var raised = 0;
        foreach (var id in due)
            raised += await ProcessTemplateAsync(id, today, ct);
        return raised;
    }

    private async Task<int> ProcessTemplateAsync(Guid id, DateOnly today, CancellationToken ct)
    {
        var raised = 0;
        while (raised < MaxCatchUp)
        {
            db.ChangeTracker.Clear();
            string? failure = null;
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                var locked = await db.Database.QuerySingleOrDefaultAsync(
                    "SELECT status FROM recurring_invoices WHERE id = @p0 FOR UPDATE SKIP LOCKED", r => r.GetString(0), ct, id);
                if (locked is null) return raised;
                var template = await db.RecurringInvoices.SingleAsync(r => r.Id == id, ct);
                if (!template.IsDue(today)) return raised;

                try
                {
                    var date = template.NextRunDate!.Value;
                    var request = new TradeDocumentRequest(template.CustomerId, date,
                        template.Lines.Select(l => new TradeLineRequest(l.AccountId, l.Description, l.Quantity, l.UnitPrice, l.DiscountPercent,
                            l.TaxCodeId, l.WithholdingTaxCodeId, l.BranchId, l.CostCentreId, l.DepartmentId, l.ProjectId)).ToList(),
                        Reference: template.Reference, Description: template.Description);
                    var draft = await documents.CreateAsync(template.CompanyId, TradeLedger.Receivables, TradeDocumentKind.Invoice, request, ct);
                    var invoice = await documents.PostAsync(template.CompanyId, TradeLedger.Receivables, draft.Id, overrideCreditLimit: false, ct);
                    db.RecurringInvoiceRuns.Add(new RecurringInvoiceRun(template.Id, template.PostedCount, invoice.Id, date));

                    if (template.EmailToCustomer)
                    {
                        var customer = await db.Parties.AsNoTracking().SingleAsync(p => p.Id == template.CustomerId, ct);
                        if (customer.Email is { } to)
                            await emails.QueueAsync(template.CompanyId, to, $"Invoice {invoice.Number}",
                                MessageTemplates.Invoice(customer.Name, invoice), "Invoice", invoice.Id,
                                [new EmailAttachment(DocumentKinds.Invoice, invoice.Id, $"{invoice.Number}.pdf")], ct);
                    }

                    template.RecordRaised(clock.GetUtcNow());
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                    raised++;
                }
                catch (DomainException ex)
                {
                    await transaction.RollbackAsync(ct);
                    failure = ex.Message;
                }
            }

            if (failure is not null)
            {
                db.ChangeTracker.Clear();
                var template = await db.RecurringInvoices.SingleAsync(r => r.Id == id, ct);
                template.RecordFailure(failure, clock.GetUtcNow());
                await db.SaveChangesAsync(ct);
                logger.LogWarning("Recurring invoice {Name} ({Id}) could not be raised: {Error}", template.Name, id, failure);
                return raised;
            }
        }
        return raised;
    }

    private async Task ValidateAsync(Guid companyId, RecurringInvoiceRequest request, CancellationToken ct)
    {
        var customer = await db.Parties.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == request.CustomerId && p.CompanyId == companyId && p.Ledger == TradeLedger.Receivables, ct)
            ?? throw new NotFoundException("Customer", request.CustomerId);
        if (!customer.IsActive)
            throw new DomainException("party_inactive", $"Customer {customer.Code} is inactive.");
        if (request.EmailToCustomer && customer.Email is null)
            throw new DomainException("validation", $"Customer {customer.Code} has no email address to send invoices to.");

        var lines = request.Lines ?? [];
        var accountIds = lines.Select(l => l.AccountId).Distinct().ToList();
        var found = await db.Accounts.CountAsync(a => a.CompanyId == companyId && accountIds.Contains(a.Id) && a.IsActive && a.IsPostable, ct);
        if (found != accountIds.Count)
            throw new DomainException("validation", "Every line needs an active, postable account of this company.");
        var taxIds = lines.SelectMany(l => new[] { l.TaxCodeId, l.WithholdingTaxCodeId }).OfType<Guid>().Distinct().ToList();
        if (await db.TaxCodes.CountAsync(t => t.CompanyId == companyId && taxIds.Contains(t.Id), ct) != taxIds.Count)
            throw new DomainException("validation", "A tax code on a line does not belong to this company.");
        foreach (var (l, i) in lines.Select((l, i) => (l, i + 1)))
        {
            if (l.Quantity <= 0 || l.UnitPrice < 0 || l.DiscountPercent is < 0 or > 100 || string.IsNullOrWhiteSpace(l.Description))
                throw new DomainException("validation", $"Line {i}: give a description, a positive quantity, a price and a discount between 0 and 100.");
        }
    }

    private async Task<RecurringInvoice> ChangeAsync(Guid companyId, Guid id, Action<RecurringInvoice> change, CancellationToken ct)
    {
        var template = await GetAsync(companyId, id, ct);
        change(template);
        await SaveAsync(ct);
        return template;
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("concurrent_change", "The recurring invoice was changed by someone else. Reload and try again.");
        }
    }
}
