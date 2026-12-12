using System.Net;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Messaging;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Trade;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>Recurring invoices, payment reminders and approval notifications.</summary>
public sealed class MessagingTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static Task<PartyResponse> CustomerWithEmail(TemplateBooks b, string code, int terms = 30) =>
        b.Maker.Post<PartyResponse>(b.Url("/customers"), new CreatePartyRequest(code, $"Customer {code}", "KES", PaymentTermsDays: terms,
            Email: $"{code.ToLowerInvariant()}@example.test"), HttpStatusCode.Created);

    [Fact]
    public async Task Recurring_invoice_raises_posts_and_queues_each_invoice_once()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await CustomerWithEmail(b, "C001");
        var template = await b.Maker.Post<RecurringInvoiceResponse>(b.Url("/recurring-invoices"), new RecurringInvoiceRequest(customer.Id,
            "Monthly support", "SLA-7", "Support contract", RecurrenceFrequency.Monthly, 1, Jan10, null, 2, true,
            [new RecurringInvoiceLine(b.Account("4200"), "Support", 1, 25_000m, 0m, b.Tax("VAT16"))]), HttpStatusCode.Created);
        Assert.Equal((RecurringStatus.Active, Jan10), (template.Status, template.NextRunDate));

        Assert.Equal(1, await Run(b, s => s.GetRequiredService<RecurringInvoiceService>().ProcessDueAsync(new DateOnly(2026, 1, 31), null, default)));
        Assert.Equal(1, await Run(b, s => s.GetRequiredService<RecurringInvoiceService>().ProcessDueAsync(new DateOnly(2026, 3, 1), null, default)));
        Assert.Equal(0, await Run(b, s => s.GetRequiredService<RecurringInvoiceService>().ProcessDueAsync(new DateOnly(2026, 6, 1), null, default)));

        template = await b.Maker.Get<RecurringInvoiceResponse>(b.Url($"/recurring-invoices/{template.Id}"));
        Assert.Equal((RecurringStatus.Completed, 2), (template.Status, template.PostedCount));
        var invoices = await b.Maker.Get<List<TradeDocumentResponse>>(b.Url($"/recurring-invoices/{template.Id}/invoices"));
        Assert.Equal([new DateOnly(2026, 2, 10), Jan10], invoices.Select(i => i.Date));
        Assert.All(invoices, i => Assert.Equal((DocumentStatus.Posted, 29_000m, "SLA-7"), (i.Status, i.Total, i.Reference)));
        Assert.Equal(58_000m, await b.Net("1200"));

        var emails = await b.Maker.Get<PagedResponse<EmailResponse>>(b.Url("/emails?category=Invoice"));
        Assert.Equal(2, emails.Total);
        Assert.All(emails.Items, e => Assert.Equal(("c001@example.test", EmailStatus.Pending, "invoice"), (e.To, e.Status, e.Attachments.Single().Kind)));
    }

    [Fact]
    public async Task Recurring_invoice_stops_at_the_credit_limit_and_says_why()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("C009", creditLimit: 10_000m);
        var template = await b.Maker.Post<RecurringInvoiceResponse>(b.Url("/recurring-invoices"), new RecurringInvoiceRequest(customer.Id,
            "Rent", null, null, RecurrenceFrequency.Monthly, 1, Jan10, null, null, false,
            [new RecurringInvoiceLine(b.Account("4200"), "Rent", 1, 20_000m)]), HttpStatusCode.Created);

        Assert.Equal(0, await Run(b, s => s.GetRequiredService<RecurringInvoiceService>().ProcessDueAsync(Jan10, null, default)));
        template = await b.Maker.Get<RecurringInvoiceResponse>(b.Url($"/recurring-invoices/{template.Id}"));
        Assert.Equal(0, template.PostedCount);
        Assert.Contains("credit limit", template.LastError);
    }

    [Fact]
    public async Task Reminders_send_the_latest_stage_reached_once()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await CustomerWithEmail(b, "C002", terms: 10);
        var quiet = await CustomerWithEmail(b, "C003", terms: 10);
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 10_000m));
        await b.Invoice(quiet, Jan10, Line(b.Account("4200"), 1, 10_000m));
        // Due 20 January.
        await b.Maker.Send<ReminderSettingsResponse>(HttpMethod.Put, b.Url("/reminders/settings"),
            new ReminderSettingsRequest(true, [-3, 7, 30], 100m, "Pay to M-Pesa Paybill 123456, account C002.", [quiet.Id]), HttpStatusCode.OK);

        Assert.Equal(0, await Reminders(b, new DateOnly(2026, 1, 16)));
        Assert.Equal(1, await Reminders(b, new DateOnly(2026, 1, 17)));
        Assert.Equal(0, await Reminders(b, new DateOnly(2026, 1, 18)));
        // Skipped ahead past both later stages: only the 30-day reminder goes.
        Assert.Equal(1, await Reminders(b, new DateOnly(2026, 2, 25)));
        Assert.Equal(0, await Reminders(b, new DateOnly(2026, 3, 30)));

        var log = await b.Maker.Get<List<ReminderLogResponse>>(b.Url($"/reminders?documentId={invoice.Id}"));
        Assert.Equal([30, -3], log.Select(l => l.Stage));
        var emails = await b.Maker.Get<PagedResponse<EmailResponse>>(b.Url($"/emails?category=Reminder&relatedId={invoice.Id}"));
        Assert.Contains("Overdue", emails.Items[0].Subject);
        Assert.Contains("falls due", emails.Items[1].Subject);

        // Paid invoices are not chased.
        var paid = await b.Invoice(customer, new DateOnly(2026, 3, 1), Line(b.Account("4200"), 1, 500m));
        await b.Receipt(customer, new DateOnly(2026, 3, 2), b.Account("1110"), null, (paid.Id, 500m));
        Assert.Equal(0, await Reminders(b, new DateOnly(2026, 6, 30)));
    }

    [Fact]
    public async Task Approvers_are_notified_and_makers_hear_the_outcome()
    {
        var b = await TemplateBooks.Create(factory);
        var viewer = factory.ClientFor(b.TenantId, "viewer@example.test", Permissions.LedgerView);
        var draft = await b.Maker.Post<JournalResponse>(b.Url("/journals"), new JournalDraftRequest(Jan10, "Office party", null,
            [new JournalLineRequest(b.Account("6300"), 3_000m, 0m), new JournalLineRequest(b.Account("1140"), 0m, 3_000m)]), HttpStatusCode.Created);
        await b.Maker.Post<JournalResponse>(b.Url($"/journals/{draft.Id}/submit"), null);

        var checkerInbox = await b.Checker.Get<NotificationList>($"/api/v1/notifications?companyId={b.CompanyId}");
        var awaiting = checkerInbox.Items.Single(n => n.Title == "Journal awaiting approval");
        Assert.Equal($"/journals/{draft.Id}", awaiting.Link);
        Assert.Empty((await viewer.Get<NotificationList>("/api/v1/notifications")).Items);

        await b.Checker.Post<JournalResponse>(b.Url($"/journals/{draft.Id}/post"), null);
        var makerInbox = await b.Maker.Get<NotificationList>("/api/v1/notifications?unreadOnly=true");
        var approved = makerInbox.Items.Single(n => n.Title == "Journal approved");
        Assert.False(approved.IsRead);

        using (var read = await b.Maker.PostAsync("/api/v1/notifications/read",
            System.Net.Http.Json.JsonContent.Create(new MarkReadRequest([approved.Id]), options: Api.Json)))
            Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        var after = await b.Maker.Get<NotificationList>("/api/v1/notifications");
        Assert.True(after.Items.Single(n => n.Id == approved.Id).IsRead);
        Assert.Equal(makerInbox.Unread - 1, after.Unread);
        // The checker's own approval does not notify the checker.
        Assert.DoesNotContain((await b.Checker.Get<NotificationList>("/api/v1/notifications")).Items, n => n.Title == "Journal approved");
    }

    private Task<int> Reminders(TemplateBooks b, DateOnly today) =>
        Run(b, s => s.GetRequiredService<ReminderService>().ProcessDueAsync(today, default));

    private async Task<int> Run(TemplateBooks b, Func<IServiceProvider, Task<int>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantScope>().Enter(b.TenantId, "scheduler");
        return await work(scope.ServiceProvider);
    }
}
