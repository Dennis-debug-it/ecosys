using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;
using static Ecosys.Finance.Domain.Tests.TestData;

namespace Ecosys.Finance.Domain.Tests;

public sealed class TradeTests
{
    private static readonly DateOnly Date = new(2026, 7, 1);
    private static readonly Guid Control = Guid.NewGuid();
    private static readonly Guid Income = Guid.NewGuid();
    private static readonly Guid Bank = Guid.NewGuid();
    private static readonly TaxCode Vat = TaxCode.Create(CompanyId, "VAT16", "VAT", TaxKind.Vat, VatTreatment.Standard, 16m,
        new DateOnly(2020, 1, 1), Guid.NewGuid(), Guid.NewGuid(), "B");
    private static readonly Dictionary<Guid, TaxCode> Taxes = new() { [Vat.Id] = Vat };

    private static Party Party(TradeLedger ledger, string currency = "KES") =>
        Trade.Party.Create(CompanyId, ledger, "P1", "Party", currency, Control, 30);

    private static TradeDocument PostedInvoice(Party party, decimal price, decimal rate = 1m, Guid? tax = null)
    {
        var invoice = TradeDocument.CreateDraft(party, TradeDocumentKind.Invoice, Date, null, rate, "REF", null, null, "maker", Now);
        invoice.SetLines([new TradeLineSpec(Income, "Work", 1, price, 0, tax)], Taxes, 2);
        invoice.MarkPosted("INV-1", Guid.NewGuid(), Control, "maker", Now, 2);
        return invoice;
    }

    private static Settlement PostedSettlement(Party party, decimal cash, decimal rate = 1m)
    {
        var settlement = Settlement.CreateDraft(party, Date, Bank, rate, cash, PaymentMethod.BankTransfer, null, null, "maker", Now, 2);
        settlement.MarkPosted("RCT-1", Guid.NewGuid(), Control, "maker", Now, 2);
        return settlement;
    }

    [Fact]
    public void Invoice_journal_balances_with_vat_per_line()
    {
        var invoice = TradeDocument.CreateDraft(Party(TradeLedger.Receivables), TradeDocumentKind.Invoice, Date, null, 1m, null, null, null, "maker", Now);
        invoice.SetLines([new TradeLineSpec(Income, "A", 1, 100.03m, 0, Vat.Id), new TradeLineSpec(Income, "B", 3, 33.335m, 10, Vat.Id)], Taxes, 2);

        Assert.Equal(16.00m + 14.40m, invoice.TaxAmount);
        var lines = invoice.BuildJournal(Control, Taxes);
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        Assert.Equal(invoice.Total, lines.Single(l => l.AccountId == Control).Debit);
    }

    [Fact]
    public void Final_allocation_clears_the_remaining_base_exactly()
    {
        var party = Party(TradeLedger.Receivables, "USD");
        var invoice = PostedInvoice(party, 100m, 129.3333m);
        var receipt = PostedSettlement(party, 100m, 129.3333m);

        var first = Allocation.Apply(receipt, invoice, 33.33m, Date, 2, "u", Now);
        var second = Allocation.Apply(receipt, invoice, 33.33m, Date, 2, "u", Now);
        var last = Allocation.Apply(receipt, invoice, 33.34m, Date, 2, "u", Now);

        Assert.Equal(invoice.BaseTotal, first.TargetBase + second.TargetBase + last.TargetBase);
        Assert.Equal(0m, first.ExchangeDifference + second.ExchangeDifference + last.ExchangeDifference);
        Assert.Equal(invoice.BaseTotal, invoice.AllocatedBase);
    }

    [Theory]
    [InlineData(TradeLedger.Receivables, 130, 128, 200)]  // received less than invoiced: a loss left as a debit on receivables
    [InlineData(TradeLedger.Receivables, 128, 130, -200)]
    [InlineData(TradeLedger.Payables, 130, 128, -200)]    // paid less than billed: a gain left as a credit on payables
    [InlineData(TradeLedger.Payables, 128, 130, 200)]
    public void Exchange_difference_clears_the_control_account(TradeLedger ledger, decimal invoiceRate, decimal settlementRate, decimal expected)
    {
        var party = Party(ledger, "USD");
        var invoice = PostedInvoice(party, 100m, invoiceRate);
        var settlement = PostedSettlement(party, 100m, settlementRate);

        var allocation = Allocation.Apply(settlement, invoice, 100m, Date, 2, "u", Now);

        Assert.Equal(expected, allocation.ExchangeDifference);
        var journal = allocation.ExchangeJournal(Control, Income, "KES");
        Assert.Equal(journal.Sum(l => l.Debit), journal.Sum(l => l.Credit));
    }

    [Fact]
    public void Allocation_cannot_exceed_what_is_outstanding_or_unallocated()
    {
        var party = Party(TradeLedger.Receivables);
        var invoice = PostedInvoice(party, 100m);
        var receipt = PostedSettlement(party, 150m);

        Assert.Equal("over_allocation", Assert.Throws<DomainException>(() => Allocation.Apply(receipt, invoice, 120m, Date, 2, "u", Now)).Code);
        Allocation.Apply(receipt, invoice, 100m, Date, 2, "u", Now);
        Assert.Equal(50m, receipt.Unallocated);
        Assert.Equal("has_allocations", Assert.Throws<DomainException>(() => receipt.Void("u", "x", Date, Now)).Code);
    }

    [Fact]
    public void Reversed_allocation_restores_both_sides()
    {
        var party = Party(TradeLedger.Payables);
        var bill = PostedInvoice(party, 100m);
        var payment = PostedSettlement(party, 100m);
        var allocation = Allocation.Apply(payment, bill, 100m, Date, 2, "u", Now);

        allocation.Reverse(payment, bill, Date, "u", Now);

        Assert.Equal((100m, 100m), (bill.Outstanding, payment.Unallocated));
        Assert.Throws<ConflictException>(() => allocation.Reverse(payment, bill, Date, "u", Now));
    }

    [Fact]
    public void Supplier_payment_needs_a_different_approver()
    {
        var payment = Settlement.CreateDraft(Party(TradeLedger.Payables), Date, Bank, 1m, 100m, PaymentMethod.Cheque, null, null, "maker", Now, 2);
        Assert.Equal("not_submitted", Assert.Throws<DomainException>(() => payment.EnsureCanPost("checker")).Code);
        payment.Submit("maker", Now);
        Assert.Equal("segregation_of_duties", Assert.Throws<DomainException>(() => payment.EnsureCanPost("MAKER")).Code);
        payment.EnsureCanPost("checker");
    }
}
