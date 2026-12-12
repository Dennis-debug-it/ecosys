using System.Security.Claims;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Messaging;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Services.Messaging;
using Ecosys.Finance.Infrastructure.Services.Trade;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

public sealed record EmailResponse(Guid Id, string To, string Subject, string Category, Guid? RelatedId, IReadOnlyList<EmailAttachment> Attachments,
    EmailStatus Status, int Attempts, DateTimeOffset NextAttemptAt, string? LastError, string CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset? SentAt)
{
    public static EmailResponse From(EmailMessage m) => new(m.Id, m.To, m.Subject, m.Category, m.RelatedId, m.Attachments, m.Status, m.Attempts,
        m.NextAttemptAt, m.LastError, m.CreatedBy, m.CreatedAt, m.SentAt);
}

public sealed record NotificationResponse(Guid Id, Guid? CompanyId, string Category, string Title, string? Body, string? Link, DateTimeOffset CreatedAt, bool IsRead);

public sealed record NotificationList(IReadOnlyList<NotificationResponse> Items, int Unread);

public sealed record MarkReadRequest(IReadOnlyList<Guid> Ids);

public sealed record SendDocumentRequest(string? To);

public sealed record SendStatementRequest(DateOnly From, DateOnly To, string? Email);

/// <summary>The email outbox: what was sent, what is waiting and what failed.</summary>
[ApiController]
[Route("api/v1/companies/{companyId:guid}/emails")]
public sealed class EmailsController(EmailService emails) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<PagedResponse<EmailResponse>> List(Guid companyId, [FromQuery] EmailStatus? status, [FromQuery] string? category,
        [FromQuery] Guid? relatedId, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var (items, total) = await emails.ListAsync(companyId, new EmailQuery(status, category, relatedId, page, pageSize), ct);
        return new PagedResponse<EmailResponse>(items.Select(EmailResponse.From).ToList(), page, pageSize, total);
    }

    [HttpPost("{id:guid}/retry")]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<EmailResponse> Retry(Guid companyId, Guid id, CancellationToken ct) => EmailResponse.From(await emails.RetryAsync(companyId, id, ct));

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<EmailResponse> Cancel(Guid companyId, Guid id, CancellationToken ct) => EmailResponse.From(await emails.CancelAsync(companyId, id, ct));
}

/// <summary>The signed-in user's notifications, across companies or for one.</summary>
[ApiController]
[Route("api/v1/notifications")]
[Authorize]
public sealed class NotificationsController(Notifier notifier) : ControllerBase
{
    [HttpGet]
    public async Task<NotificationList> List([FromQuery] Guid? companyId, [FromQuery] bool unreadOnly, CancellationToken ct)
    {
        var (items, unread) = await notifier.ListAsync(companyId, PermissionsOf(User), unreadOnly, ct);
        return new NotificationList(items.Select(i => new NotificationResponse(i.Notification.Id, i.Notification.CompanyId, i.Notification.Category,
            i.Notification.Title, i.Notification.Body, i.Notification.Link, i.Notification.CreatedAt, i.IsRead)).ToList(), unread);
    }

    [HttpPost("read")]
    public async Task<IActionResult> MarkRead(MarkReadRequest request, CancellationToken ct)
    {
        await notifier.MarkReadAsync(request.Ids ?? [], ct);
        return NoContent();
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead([FromQuery] Guid? companyId, CancellationToken ct)
    {
        await notifier.MarkAllReadAsync(companyId, PermissionsOf(User), ct);
        return NoContent();
    }

    private static List<string> PermissionsOf(ClaimsPrincipal user) =>
        user.FindAll(Permissions.ClaimType).Select(c => c.Value).Distinct().ToList();
}

public sealed record RecurringInvoiceResponse(
    Guid Id, Guid CustomerId, string Name, string? Reference, string? Description, RecurrenceFrequency Frequency, int Interval,
    DateOnly StartDate, DateOnly? EndDate, int? Occurrences, bool EmailToCustomer, RecurringStatus Status, int PostedCount,
    DateOnly? NextRunDate, IReadOnlyList<RecurringInvoiceLine> Lines, string CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset? LastRunAt, string? LastError)
{
    public static RecurringInvoiceResponse From(RecurringInvoice r) => new(r.Id, r.CustomerId, r.Name, r.Reference, r.Description, r.Frequency,
        r.Interval, r.StartDate, r.EndDate, r.Occurrences, r.EmailToCustomer, r.Status, r.PostedCount, r.NextRunDate, r.Lines, r.CreatedBy,
        r.CreatedAt, r.LastRunAt, r.LastError);
}

[ApiController]
[Route("api/v1/companies/{companyId:guid}/recurring-invoices")]
public sealed class RecurringInvoicesController(RecurringInvoiceService service) : ControllerBase
{
    [HttpGet]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<RecurringInvoiceResponse>> List(Guid companyId, [FromQuery] Guid? customerId, CancellationToken ct) =>
        (await service.ListAsync(companyId, customerId, ct)).Select(RecurringInvoiceResponse.From);

    [HttpGet("{id:guid}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<RecurringInvoiceResponse> Get(Guid companyId, Guid id, CancellationToken ct) =>
        RecurringInvoiceResponse.From(await service.GetAsync(companyId, id, ct));

    [HttpGet("{id:guid}/invoices")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<TradeDocumentResponse>> Invoices(Guid companyId, Guid id, CancellationToken ct) =>
        (await service.InvoicesAsync(companyId, id, ct)).Select(TradeDocumentResponse.From);

    [HttpPost]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<ActionResult<RecurringInvoiceResponse>> Create(Guid companyId, RecurringInvoiceRequest request, CancellationToken ct)
    {
        var template = await service.CreateAsync(companyId, request, ct);
        return CreatedAtAction(nameof(Get), new { companyId, id = template.Id }, RecurringInvoiceResponse.From(template));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<RecurringInvoiceResponse> Update(Guid companyId, Guid id, RecurringInvoiceRequest request, CancellationToken ct) =>
        RecurringInvoiceResponse.From(await service.UpdateAsync(companyId, id, request, ct));

    [HttpDelete("{id:guid}")]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<IActionResult> Delete(Guid companyId, Guid id, CancellationToken ct)
    {
        await service.DeleteAsync(companyId, id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/pause")]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<RecurringInvoiceResponse> Pause(Guid companyId, Guid id, CancellationToken ct) =>
        RecurringInvoiceResponse.From(await service.PauseAsync(companyId, id, ct));

    [HttpPost("{id:guid}/resume")]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<RecurringInvoiceResponse> Resume(Guid companyId, Guid id, CancellationToken ct) =>
        RecurringInvoiceResponse.From(await service.ResumeAsync(companyId, id, ct));

    [HttpPost("{id:guid}/end")]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<RecurringInvoiceResponse> End(Guid companyId, Guid id, CancellationToken ct) =>
        RecurringInvoiceResponse.From(await service.EndAsync(companyId, id, ct));

    [HttpPost("run-due")]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<RunDueResponse> RunDue(Guid companyId, RunDueRequest request, [FromServices] TimeProvider clock, CancellationToken ct)
    {
        var today = BusinessDate.Today(clock);
        var asOf = request.AsOf is { } d && d < today ? d : today;
        return new RunDueResponse(await service.ProcessDueAsync(asOf, companyId, ct));
    }
}

public sealed record ReminderSettingsResponse(bool Enabled, IReadOnlyList<int> Stages, decimal MinimumAmount, string? PaymentInstructions,
    IReadOnlyList<Guid> ExcludedCustomerIds);

public sealed record ReminderLogResponse(Guid Id, Guid DocumentId, Guid CustomerId, int Stage, Guid EmailId, DateOnly SentOn);

/// <summary>Payment reminders and customer emails: invoices and statements.</summary>
[ApiController]
[Route("api/v1/companies/{companyId:guid}")]
public sealed class CustomerMessagesController(ReminderService reminders) : ControllerBase
{
    [HttpGet("reminders/settings")]
    [Authorize(Permissions.LedgerView)]
    public async Task<ReminderSettingsResponse> Settings(Guid companyId, CancellationToken ct) => Map(await reminders.SettingsAsync(companyId, ct));

    [HttpPut("reminders/settings")]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<ReminderSettingsResponse> Configure(Guid companyId, ReminderSettingsRequest request, CancellationToken ct) =>
        Map(await reminders.ConfigureAsync(companyId, request, ct));

    [HttpGet("reminders")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IEnumerable<ReminderLogResponse>> Log(Guid companyId, [FromQuery] Guid? documentId, CancellationToken ct) =>
        (await reminders.LogAsync(companyId, documentId, ct)).Select(r => new ReminderLogResponse(r.Id, r.DocumentId, r.CustomerId, r.Stage, r.EmailId, r.SentOn));

    [HttpPost("sales-invoices/{documentId:guid}/send")]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<EmailResponse> SendInvoice(Guid companyId, Guid documentId, SendDocumentRequest request, CancellationToken ct) =>
        EmailResponse.From(await reminders.SendInvoiceAsync(companyId, documentId, request.To, ct));

    [HttpPost("sales-credit-notes/{documentId:guid}/send")]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<EmailResponse> SendCreditNote(Guid companyId, Guid documentId, SendDocumentRequest request, CancellationToken ct) =>
        EmailResponse.From(await reminders.SendInvoiceAsync(companyId, documentId, request.To, ct));

    [HttpPost("sales-debit-notes/{documentId:guid}/send")]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<EmailResponse> SendDebitNote(Guid companyId, Guid documentId, SendDocumentRequest request, CancellationToken ct) =>
        EmailResponse.From(await reminders.SendInvoiceAsync(companyId, documentId, request.To, ct));

    [HttpPost("customers/{customerId:guid}/send-statement")]
    [Authorize(Permissions.ReceivablesManage)]
    public async Task<EmailResponse> SendStatement(Guid companyId, Guid customerId, SendStatementRequest request, CancellationToken ct) =>
        EmailResponse.From(await reminders.SendStatementAsync(companyId, customerId, request.From, request.To, request.Email, ct));

    private static ReminderSettingsResponse Map(ReminderSettings s) =>
        new(s.Enabled, s.Stages, s.MinimumAmount, s.PaymentInstructions, s.ExcludedCustomerIds);
}
