using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Messaging;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services.Scheduling;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ecosys.Finance.Infrastructure.Services.Messaging;

public sealed record EmailQuery(EmailStatus? Status, string? Category, Guid? RelatedId, int Page = 1, int PageSize = 50);

/// <summary>The email outbox: queue in the business transaction, send later with retries.</summary>
public sealed class EmailService(
    FinanceDbContext db,
    CompanyContext companies,
    IEmailSender sender,
    IEnumerable<IEmailAttachmentRenderer> renderers,
    ICurrentUser user,
    TimeProvider clock,
    ILogger<EmailService> logger) : IScheduledJob
{
    public const int BatchSize = 50;

    public string Name => "email-outbox";

    /// <summary>Adds a message to the outbox. It is saved with the caller's next SaveChanges.</summary>
    public async Task<EmailMessage> QueueAsync(Guid companyId, string to, string subject, string body, string category, Guid? relatedId,
        IReadOnlyList<EmailAttachment>? attachments, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var message = EmailMessage.Queue(companyId, to, subject, body, category, relatedId, attachments, user.UserId, clock.GetUtcNow());
        db.EmailMessages.Add(message);
        await JobTenant.EnsureAsync(db, JobTenant.Scheduler, company.TenantId, ct);
        return message;
    }

    public async Task<(List<EmailMessage> Items, int Total)> ListAsync(Guid companyId, EmailQuery query, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var q = db.EmailMessages.AsNoTracking().Where(m => m.CompanyId == companyId);
        if (query.Status is { } status) q = q.Where(m => m.Status == status);
        if (!string.IsNullOrWhiteSpace(query.Category)) q = q.Where(m => m.Category == query.Category);
        if (query.RelatedId is { } related) q = q.Where(m => m.RelatedId == related);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);
        var page = Math.Max(query.Page, 1);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(m => m.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return (items, total);
    }

    public async Task<EmailMessage> RetryAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var message = await GetAsync(companyId, id, ct);
        message.Retry(clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return message;
    }

    public async Task<EmailMessage> CancelAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var message = await GetAsync(companyId, id, ct);
        message.Cancel();
        await db.SaveChangesAsync(ct);
        return message;
    }

    public Task RunAsync(CancellationToken ct) => ProcessDueAsync(ct);

    /// <summary>Sends pending messages that are due. Each is locked while sent, so two workers never send one twice.</summary>
    public async Task<int> ProcessDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var due = await db.EmailMessages.AsNoTracking()
            .Where(m => m.Status == EmailStatus.Pending && m.NextAttemptAt <= now)
            .OrderBy(m => m.NextAttemptAt)
            .Select(m => m.Id)
            .Take(BatchSize)
            .ToListAsync(ct);
        var sent = 0;
        foreach (var id in due)
            if (await SendOneAsync(id, ct)) sent++;
        return sent;
    }

    private async Task<bool> SendOneAsync(Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var status = await db.Database.QuerySingleOrDefaultAsync(
            "SELECT status FROM email_messages WHERE id = @p0 FOR UPDATE SKIP LOCKED", r => r.GetString(0), ct, id);
        if (status != nameof(EmailStatus.Pending)) return false;

        var message = await db.EmailMessages.SingleAsync(m => m.Id == id, ct);
        var company = await companies.GetAsync(message.CompanyId, ct);
        var ok = false;
        try
        {
            var attachments = new List<OutgoingAttachment>();
            foreach (var a in message.Attachments)
            {
                var renderer = renderers.FirstOrDefault(r => r.Kind == a.Kind)
                    ?? throw new InvalidOperationException($"No renderer for attachments of kind '{a.Kind}'.");
                attachments.Add(await renderer.RenderAsync(message.CompanyId, a, ct));
            }
            await sender.SendAsync(new OutgoingEmail(message.To, company.Name, message.Subject, message.Body, attachments), ct);
            message.RecordSent(clock.GetUtcNow());
            ok = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            message.RecordFailure(ex.Message, clock.GetUtcNow());
            logger.LogWarning(ex, "Email {Id} to {To} failed (attempt {Attempts}).", message.Id, message.To, message.Attempts);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ok;
    }

    private async Task<EmailMessage> GetAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.EmailMessages.SingleOrDefaultAsync(m => m.Id == id && m.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Email", id);
}
