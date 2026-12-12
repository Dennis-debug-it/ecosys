using System.Net;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Banking;
using Ecosys.Finance.Infrastructure.Services.Ledger;
using Ecosys.Finance.Infrastructure.Services.Trade;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>Accruals that reverse themselves, recurring journals and foreign-currency revaluation.</summary>
public sealed class PeriodEndTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static readonly DateOnly Jan31 = new(2026, 1, 31);
    private static readonly DateOnly Feb1 = new(2026, 2, 1);

    private static JournalLineRequest Dr(Guid account, decimal amount) => new(account, amount, 0m);
    private static JournalLineRequest Cr(Guid account, decimal amount) => new(account, 0m, amount);

    [Fact]
    public async Task Accrual_reverses_on_the_first_day_of_the_next_period()
    {
        var b = await TemplateBooks.Create(factory);
        var draft = await b.Maker.Post<JournalResponse>(b.Url("/journals"), new JournalDraftRequest(Jan31, "January electricity accrual", null,
            [Dr(b.Account("6300"), 5_000m), Cr(b.Account("2300"), 5_000m)], AutoReverseOn: Feb1), HttpStatusCode.Created);
        Assert.Equal(Feb1, draft.AutoReverseOn);
        await b.Maker.Post<JournalResponse>(b.Url($"/journals/{draft.Id}/submit"), null);
        var posted = await b.Checker.Post<JournalResponse>(b.Url($"/journals/{draft.Id}/post"), null);
        Assert.Equal(JournalStatus.Posted, posted.Status);

        Assert.Equal(-5_000m, await b.Net("2300", "2026-01-31"));
        Assert.Equal(0m, await b.Net("2300", "2026-02-01"));
        Assert.Equal(0m, await b.Net("6300", "2026-02-28"));

        // Already reversed, so it cannot be reversed again by hand.
        Assert.Equal("already_reversed", await b.Checker.Fails(HttpMethod.Post, b.Url($"/journals/{draft.Id}/reverse"),
            new ReverseJournalRequest(Feb1, "Again"), HttpStatusCode.Conflict));

        // The reversal date must follow the journal date.
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url("/journals"), new JournalDraftRequest(Jan31, "Bad", null,
            [Dr(b.Account("6300"), 1m), Cr(b.Account("2300"), 1m)], AutoReverseOn: Jan31), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Recurring_journal_posts_each_occurrence_once_after_approval()
    {
        var b = await TemplateBooks.Create(factory);
        var request = new RecurringJournalRequest("Rent release", "Release of prepaid rent", "LEASE-1", RecurrenceFrequency.Monthly, 1,
            Jan31, null, 3, [new RecurringJournalLine(b.Account("6200"), 10_000m, 0m), new RecurringJournalLine(b.Account("1400"), 0m, 10_000m)]);
        var template = await b.Maker.Post<RecurringJournalResponse>(b.Url("/recurring-journals"), request, HttpStatusCode.Created);
        Assert.Equal(RecurringStatus.Draft, template.Status);
        Assert.Equal(Jan31, template.NextRunDate);

        // Nothing posts before approval, and the author cannot approve.
        Assert.Equal(0, await ProcessDue(b, new DateOnly(2026, 12, 31)));
        Assert.Equal("segregation_of_duties", await b.Maker.Fails(HttpMethod.Post, b.Url($"/recurring-journals/{template.Id}/approve"), null,
            HttpStatusCode.UnprocessableEntity));
        template = await b.Checker.Post<RecurringJournalResponse>(b.Url($"/recurring-journals/{template.Id}/approve"), null);
        Assert.Equal(RecurringStatus.Active, template.Status);

        Assert.Equal(2, await ProcessDue(b, new DateOnly(2026, 3, 15)));
        Assert.Equal(0, await ProcessDue(b, new DateOnly(2026, 3, 15)));
        template = await b.Maker.Get<RecurringJournalResponse>(b.Url($"/recurring-journals/{template.Id}"));
        Assert.Equal(2, template.PostedCount);
        Assert.Equal(new DateOnly(2026, 3, 31), template.NextRunDate);

        Assert.Equal(1, await ProcessDue(b, new DateOnly(2026, 12, 31)));
        template = await b.Maker.Get<RecurringJournalResponse>(b.Url($"/recurring-journals/{template.Id}"));
        Assert.Equal(RecurringStatus.Completed, template.Status);
        Assert.Null(template.NextRunDate);

        var journals = await b.Maker.Get<List<JournalResponse>>(b.Url($"/recurring-journals/{template.Id}/journals"));
        Assert.Equal([new DateOnly(2026, 3, 31), new DateOnly(2026, 2, 28), Jan31], journals.Select(j => j.EntryDate));
        Assert.Equal(30_000m, await b.Net("6200"));

        // A recurring journal may not post to a control account.
        Assert.Equal("control_account", await b.Maker.Fails(HttpMethod.Post, b.Url("/recurring-journals"), request with
        {
            Name = "Bad",
            Lines = [new RecurringJournalLine(b.Account("1200"), 1m, 0m), new RecurringJournalLine(b.Account("4200"), 0m, 1m)],
        }, HttpStatusCode.UnprocessableEntity));
    }

    [Fact]
    public async Task Recurring_journal_waits_while_its_period_is_closed()
    {
        var b = await TemplateBooks.Create(factory);
        var template = await b.Maker.Post<RecurringJournalResponse>(b.Url("/recurring-journals"), new RecurringJournalRequest("Rent", "Rent",
            null, RecurrenceFrequency.Monthly, 1, Jan31, null, null,
            [new RecurringJournalLine(b.Account("6200"), 100m, 0m), new RecurringJournalLine(b.Account("2300"), 0m, 100m)]), HttpStatusCode.Created);
        await b.Checker.Post<RecurringJournalResponse>(b.Url($"/recurring-journals/{template.Id}/approve"), null);
        var january = b.Year.Periods.Single(p => p.Number == 1);
        await b.Checker.Post<PeriodResponse>(b.Url($"/periods/{january.Id}/close"), new PeriodStatusRequest(null));

        Assert.Equal(0, await ProcessDue(b, Jan31));
        template = await b.Maker.Get<RecurringJournalResponse>(b.Url($"/recurring-journals/{template.Id}"));
        Assert.Equal(RecurringStatus.Active, template.Status);
        Assert.Contains("closed", template.LastError);

        await b.Checker.Post<PeriodResponse>(b.Url($"/periods/{january.Id}/reopen"), new PeriodStatusRequest("Post the rent"));
        Assert.Equal(1, await ProcessDue(b, Jan31));
        template = await b.Maker.Get<RecurringJournalResponse>(b.Url($"/recurring-journals/{template.Id}"));
        Assert.Null(template.LastError);
    }

    [Fact]
    public async Task Revaluation_restates_foreign_balances_and_reverses_next_day()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("USD01", "USD");
        var draft = await b.Maker.Post<TradeDocumentResponse>(b.Url("/sales-invoices"),
            new TradeDocumentRequest(customer.Id, Jan10, [Line(b.Account("4200"), 1, 1_000m)], ExchangeRate: 130m), HttpStatusCode.Created);
        await b.Maker.Post<TradeDocumentResponse>(b.Url($"/sales-invoices/{draft.Id}/post"), null);
        var usdBank = await b.Maker.Post<BankAccountResponse>(b.Url("/bank-accounts"),
            new CreateBankAccountRequest("USD", "USD account", Domain.Banking.BankAccountKind.Bank, b.Account("1120")), HttpStatusCode.Created);
        await b.Post("usd-capital", Jan10, new JournalLineRequest(b.Account("1120"), 500m, 0m, "USD", 130m),
            new JournalLineRequest(b.Account("3100"), 0m, 65_000m));
        await b.Maker.Post<ExchangeRateResponse>(b.Url("/exchange-rates"), new CreateExchangeRateRequest("USD", Jan31, 125m, "CBK"),
            HttpStatusCode.Created);

        var preview = await b.Maker.Get<RevaluationPreview>(b.Url("/revaluations/preview?asOf=2026-01-31"));
        var receivables = preview.Lines.Single(l => l.Source == RevaluationSource.Receivables);
        Assert.Equal((1_000m, 130_000m, 125_000m, -5_000m), (receivables.ForeignBalance, receivables.CarryingBase, receivables.RevaluedBase, receivables.Adjustment));
        var bank = preview.Lines.Single(l => l.Source == RevaluationSource.Bank);
        Assert.Equal((500m, 65_000m, 62_500m, -2_500m), (bank.ForeignBalance, bank.CarryingBase, bank.RevaluedBase, bank.Adjustment));
        Assert.Equal(-7_500m, preview.NetGain);

        var journal = await b.Checker.Post<JournalResponse>(b.Url("/revaluations"), new RevaluationRequest(Jan31), HttpStatusCode.Created);
        Assert.Equal(Feb1, journal.AutoReverseOn);
        Assert.Contains(journal.Lines, l => l.IsBaseOnly && l.CurrencyCode == "USD" && l.BaseCredit == 2_500m);

        Assert.Equal(7_500m, await b.Net("6850", "2026-01-31"));
        Assert.Equal(125_000m, await b.Net("1200", "2026-01-31"));
        Assert.Equal(62_500m, await b.Net("1120", "2026-01-31"));
        Assert.Equal(130_000m, await b.Net("1200", "2026-02-01"));
        Assert.Equal(0m, await b.Net("6850", "2026-02-01"));
        await b.AssertReconciled("receivables", "2026-01-31");
        await b.AssertReconciled("receivables", "2026-02-01");

        // The bank's foreign balance is untouched; its base value is restated.
        var position = await b.Maker.Get<CashPositionResponse>(b.Url("/bank-accounts/position?asOf=2026-01-31"));
        var usd = position.Accounts.Single(a => a.BankAccountId == usdBank.Id);
        Assert.Equal((500m, 62_500m), (usd.Balance, usd.BaseBalance));
        Assert.Equal("already_revalued", await b.Checker.Fails(HttpMethod.Post, b.Url("/revaluations"), new RevaluationRequest(Jan31),
            HttpStatusCode.Conflict));
        Assert.Equal(journal.Id, (await b.Maker.Get<RevaluationPreview>(b.Url("/revaluations/preview?asOf=2026-01-31"))).JournalId);
    }

    private async Task<int> ProcessDue(TemplateBooks b, DateOnly today)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantScope>().Enter(b.TenantId, "scheduler");
        return await scope.ServiceProvider.GetRequiredService<RecurringJournalService>().ProcessDueAsync(today, null, CancellationToken.None);
    }
}
