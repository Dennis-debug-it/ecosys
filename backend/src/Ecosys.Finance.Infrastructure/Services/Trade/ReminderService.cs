using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Messaging;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services.Messaging;
using Ecosys.Finance.Infrastructure.Services.Scheduling;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ecosys.Finance.Infrastructure.Services.Trade;

public sealed record ReminderSettingsRequest(bool Enabled, IReadOnlyList<int> Stages, decimal MinimumAmount, string? PaymentInstructions,
    IReadOnlyList<Guid>? ExcludedCustomerIds);

/// <summary>Payment reminders on a schedule, and invoices and statements emailed on request.</summary>
public sealed class ReminderService(
    FinanceDbContext db,
    CompanyContext companies,
    EmailService emails,
    TradeReports reports,
    TimeProvider clock) : IScheduledJob
{
    public string Name => "payment-reminders";

    public async Task<ReminderSettings> SettingsAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.ReminderSettings.SingleOrDefaultAsync(s => s.CompanyId == companyId, ct) ?? ReminderSettings.Create(companyId);
    }

    public async Task<ReminderSettings> ConfigureAsync(Guid companyId, ReminderSettingsRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var settings = await db.ReminderSettings.SingleOrDefaultAsync(s => s.CompanyId == companyId, ct);
        if (settings is null)
        {
            settings = ReminderSettings.Create(companyId);
            db.ReminderSettings.Add(settings);
        }
        settings.Configure(request.Enabled, request.Stages, request.MinimumAmount, request.PaymentInstructions, request.ExcludedCustomerIds);
        if (settings.Enabled) await JobTenant.EnsureAsync(db, JobTenant.Scheduler, company.TenantId, ct);
        await db.SaveChangesAsync(ct);
        return settings;
    }

    public async Task<List<ReminderLog>> LogAsync(Guid companyId, Guid? documentId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.ReminderLogs.AsNoTracking()
            .Where(r => r.CompanyId == companyId && (documentId == null || r.DocumentId == documentId))
            .OrderByDescending(r => r.SentOn).Take(500).ToListAsync(ct);
    }

    public Task RunAsync(CancellationToken ct) => ProcessDueAsync(BusinessDate.Today(clock), ct);

    /// <summary>
    /// Queues the reminders due today. For each open invoice only the latest stage reached is sent, so turning reminders on for
    /// old invoices does not send every stage at once, and a stage already passed is never sent late.
    /// </summary>
    public async Task<int> ProcessDueAsync(DateOnly today, CancellationToken ct)
    {
        var sent = 0;
        var settingsList = await db.ReminderSettings.AsNoTracking().Where(s => s.Enabled).ToListAsync(ct);
        foreach (var settings in settingsList)
        {
            var cutoff = today.AddDays(-settings.Stages.Min());
            var invoices = await db.TradeDocuments.AsNoTracking()
                .Where(d => d.CompanyId == settings.CompanyId && d.Ledger == TradeLedger.Receivables && d.Kind != TradeDocumentKind.CreditNote
                    && d.Status == DocumentStatus.Posted && d.Total > d.AllocatedAmount && d.DueDate <= cutoff
                    && !settings.ExcludedCustomerIds.Contains(d.PartyId))
                .ToListAsync(ct);
            if (invoices.Count == 0) continue;

            var ids = invoices.Select(d => d.Id).ToList();
            var logged = (await db.ReminderLogs.AsNoTracking().Where(r => ids.Contains(r.DocumentId)).Select(r => new { r.DocumentId, r.Stage }).ToListAsync(ct))
                .ToLookup(r => r.DocumentId, r => r.Stage);
            var partyIds = invoices.Select(d => d.PartyId).Distinct().ToList();
            var parties = await db.Parties.AsNoTracking().Where(p => partyIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);

            foreach (var invoice in invoices)
            {
                var party = parties[invoice.PartyId];
                if (party.Email is null || !party.IsActive || invoice.Outstanding < settings.MinimumAmount) continue;
                var reached = settings.Stages.Where(s => invoice.DueDate.AddDays(s) <= today).ToList();
                if (reached.Count == 0) continue;
                var stage = reached.Max();
                var already = logged[invoice.Id].ToList();
                if (already.Count > 0 && already.Max() >= stage) continue;

                var email = await emails.QueueAsync(settings.CompanyId, party.Email, MessageTemplates.ReminderSubject(invoice, stage, today),
                    MessageTemplates.Reminder(party.Name, invoice, stage, today, settings.PaymentInstructions), "Reminder", invoice.Id,
                    [new EmailAttachment(DocumentKinds.Invoice, invoice.Id, $"{invoice.Number}.pdf")], ct);
                db.ReminderLogs.Add(new ReminderLog(settings.CompanyId, invoice.Id, party.Id, stage, email.Id, today));
                try
                {
                    await db.SaveChangesAsync(ct);
                    sent++;
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    // Another worker sent this stage first.
                    db.ChangeTracker.Clear();
                }
            }
        }
        return sent;
    }

    /// <summary>Emails a posted sales invoice to its customer, with the PDF attached.</summary>
    public async Task<EmailMessage> SendInvoiceAsync(Guid companyId, Guid invoiceId, string? to, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var invoice = await db.TradeDocuments.AsNoTracking()
            .SingleOrDefaultAsync(d => d.Id == invoiceId && d.CompanyId == companyId && d.Ledger == TradeLedger.Receivables, ct)
            ?? throw new NotFoundException("Sales document", invoiceId);
        if (invoice.Status != DocumentStatus.Posted)
            throw new DomainException("not_posted", "Only a posted document can be sent.");
        var party = await db.Parties.AsNoTracking().SingleAsync(p => p.Id == invoice.PartyId, ct);
        var address = to ?? party.Email ?? throw new DomainException("validation", $"Customer {party.Code} has no email address.");
        var title = invoice.Kind switch { TradeDocumentKind.Invoice => "Invoice", TradeDocumentKind.DebitNote => "Debit note", _ => "Credit note" };
        var email = await emails.QueueAsync(companyId, address, $"{title} {invoice.Number}", MessageTemplates.Invoice(party.Name, invoice),
            title, invoice.Id, [new EmailAttachment(DocumentKinds.Invoice, invoice.Id, $"{invoice.Number}.pdf")], ct);
        await db.SaveChangesAsync(ct);
        return email;
    }

    /// <summary>Emails a customer their statement for a period, with the PDF attached.</summary>
    public async Task<EmailMessage> SendStatementAsync(Guid companyId, Guid customerId, DateOnly from, DateOnly to, string? address, CancellationToken ct)
    {
        var statement = await reports.StatementAsync(companyId, TradeLedger.Receivables, customerId, from, to, ct);
        var party = await db.Parties.AsNoTracking().SingleAsync(p => p.Id == customerId, ct);
        var recipient = address ?? party.Email ?? throw new DomainException("validation", $"Customer {party.Code} has no email address.");
        var email = await emails.QueueAsync(companyId, recipient, $"Statement {MessageTemplates.Date(to)}",
            MessageTemplates.Statement(party.Name, from, to, statement.CurrencyCode, statement.ClosingBalance), "Statement", customerId,
            [new EmailAttachment(DocumentKinds.Statement, customerId, $"statement-{party.Code}-{to:yyyyMMdd}.pdf", from, to)], ct);
        await db.SaveChangesAsync(ct);
        return email;
    }
}
