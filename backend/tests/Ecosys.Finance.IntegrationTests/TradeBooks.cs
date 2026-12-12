using System.Net;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services.Trade;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>Helpers for receivables and payables tests on the Kenya SME template.</summary>
public static class TradeBooks
{
    public static readonly DateOnly Jan10 = new(2026, 1, 10);

    public static Task<PartyResponse> Customer(this TemplateBooks b, string code, string currency = "KES", decimal? creditLimit = null,
        bool withholdsVat = false, int terms = 30) =>
        b.Maker.Post<PartyResponse>(b.Url("/customers"), new CreatePartyRequest(code, $"Customer {code}", currency, PaymentTermsDays: terms,
            CreditLimit: creditLimit, WithholdingVatTaxCodeId: withholdsVat ? b.Tax("WHVAT2") : null), HttpStatusCode.Created);

    public static Task<PartyResponse> Supplier(this TemplateBooks b, string code, string currency = "KES", int terms = 30) =>
        b.Maker.Post<PartyResponse>(b.Url("/suppliers"), new CreatePartyRequest(code, $"Supplier {code}", currency, PaymentTermsDays: terms),
            HttpStatusCode.Created);

    public static TradeLineRequest Line(Guid account, decimal quantity, decimal price, Guid? tax = null, Guid? withholding = null) =>
        new(account, "Line", quantity, price, null, tax, withholding);

    public static async Task<TradeDocumentResponse> Invoice(this TemplateBooks b, PartyResponse customer, DateOnly date, params TradeLineRequest[] lines)
    {
        var draft = await b.Maker.Post<TradeDocumentResponse>(b.Url("/sales-invoices"),
            new TradeDocumentRequest(customer.Id, date, lines), HttpStatusCode.Created);
        return await b.Maker.Post<TradeDocumentResponse>(b.Url($"/sales-invoices/{draft.Id}/post"), null);
    }

    /// <summary>Entered and submitted by the maker, approved and posted by the checker.</summary>
    public static async Task<TradeDocumentResponse> Bill(this TemplateBooks b, PartyResponse supplier, DateOnly date, string reference, params TradeLineRequest[] lines)
    {
        var draft = await b.Maker.Post<TradeDocumentResponse>(b.Url("/bills"),
            new TradeDocumentRequest(supplier.Id, date, lines, Reference: reference), HttpStatusCode.Created);
        await b.Maker.Post<TradeDocumentResponse>(b.Url($"/bills/{draft.Id}/submit"), null);
        return await b.Checker.Post<TradeDocumentResponse>(b.Url($"/bills/{draft.Id}/post"), null);
    }

    public static Task<SettlementResponse> Receipt(this TemplateBooks b, PartyResponse customer, DateOnly date, Guid bank,
        decimal? cash, params (Guid Document, decimal Amount)[] allocations) =>
        b.Maker.Post<SettlementResponse>(b.Url("/receipts"), new SettlementRequest(customer.Id, date, bank, PaymentMethod.BankTransfer,
            cash, Allocations: allocations.Select(a => new AllocationLineRequest(a.Document, a.Amount)).ToList()), HttpStatusCode.Created);

    public static async Task<TrialBalanceRow?> Balance(this TemplateBooks b, string accountCode, string asOf = "2026-12-31")
    {
        var tb = await b.Maker.Get<TrialBalance>(b.Url($"/reports/trial-balance?asOf={asOf}"));
        return tb.Rows.SingleOrDefault(r => r.Code == accountCode);
    }

    /// <summary>Debit minus credit, in base currency.</summary>
    public static async Task<decimal> Net(this TemplateBooks b, string accountCode, string asOf = "2026-12-31") =>
        await b.Balance(accountCode, asOf) is { } row ? row.Debit - row.Credit : 0m;

    public static async Task AssertReconciled(this TemplateBooks b, string ledger, string asOf = "2026-12-31")
    {
        var rec = await b.Maker.Get<ControlReconciliation>(b.Url($"/{ledger}/reconciliation?asOf={asOf}"));
        Assert.True(rec.IsReconciled, string.Join("; ", rec.Rows.Select(r => $"{r.AccountCode}: sub {r.SubLedger} gl {r.GeneralLedger}")));
    }
}
