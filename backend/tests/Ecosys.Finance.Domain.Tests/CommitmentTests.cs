using Ecosys.Finance.Domain.Commitments;
using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Tests;

public class CommitmentTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private static Commitment Order(params decimal[] amounts) => Commitment.Create(Guid.NewGuid(), CommitmentKind.PurchaseOrder, "procurement", "PO-1",
        Guid.NewGuid(), new DateOnly(2026, 3, 1), "kes", 1m, null, amounts.Select((a, i) => new CommitmentLine($"Line {i + 1}", a)).ToList(), Now);

    [Fact]
    public void A_new_order_totals_its_lines_and_starts_at_revision_one()
    {
        var order = Order(40_000m, 2_000m);
        Assert.Equal((42_000m, 1, CommitmentStatus.Open, "KES", "Purchase order"), (order.Total, order.Revision, order.Status, order.CurrencyCode, order.Label));
    }

    [Fact]
    public void A_revision_replaces_the_lines_and_counts_up()
    {
        var order = Order(40_000m);
        order.Revise(new DateOnly(2026, 3, 2), 1m, "Extra bags", [new CommitmentLine("Cement", 48_000m)], Now.AddDays(1));
        Assert.Equal((48_000m, 2, "Extra bags"), (order.Total, order.Revision, order.Description));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Lines_must_be_above_zero(decimal amount) =>
        Assert.Equal("validation", Assert.Throws<DomainException>(() => Order(amount)).Code);

    [Fact]
    public void A_closed_order_cannot_change_or_close_again_and_cannot_reopen()
    {
        var order = Order(1_000m);
        Assert.Equal("validation", Assert.Throws<DomainException>(() => order.Close(CommitmentStatus.Open, null, Now)).Code);
        order.Close(CommitmentStatus.Closed, "Short-closed", Now);
        Assert.Equal("commitment_closed", Assert.Throws<DomainException>(() => order.Close(CommitmentStatus.Cancelled, null, Now)).Code);
        Assert.Equal("commitment_closed", Assert.Throws<DomainException>(() =>
            order.Revise(order.Date, 1m, null, [new CommitmentLine("x", 1m)], Now)).Code);
    }

    [Fact]
    public void A_use_names_exactly_one_source_and_a_positive_amount()
    {
        var order = Order(1_000m);
        Assert.Throws<ArgumentException>(() => new CommitmentConsumption(order, order.Date, 10m, null, null, Now));
        Assert.Throws<ArgumentException>(() => new CommitmentConsumption(order, order.Date, 10m, Guid.NewGuid(), Guid.NewGuid(), Now));
        Assert.Equal("validation", Assert.Throws<DomainException>(() => new CommitmentConsumption(order, order.Date, 0m, Guid.NewGuid(), null, Now)).Code);
        var use = new CommitmentConsumption(order, order.Date, 10m, Guid.NewGuid(), null, Now);
        Assert.Equal((order.Id, order.CompanyId), (use.CommitmentId, use.CompanyId));
    }
}
