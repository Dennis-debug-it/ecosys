using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Tax;

namespace Ecosys.Finance.Domain.Tests;

public class VatSettlementTests
{
    private static readonly DateOnly Jan1 = new(2026, 1, 1);
    private static readonly DateOnly Jan31 = new(2026, 1, 31);

    private static VatSettlement Settle(DateOnly from, DateOnly to, DateOnly date, decimal output = 16_000m, decimal input = 3_200m, decimal credits = 2_000m) =>
        new(Guid.NewGuid(), from, to, date, output, input, credits, Guid.NewGuid(), "user", DateTimeOffset.UtcNow);

    [Fact]
    public void Net_is_output_less_input_less_withholding_credits()
    {
        Assert.Equal(10_800m, Settle(Jan1, Jan31, Jan31).NetVatPayable);
        Assert.Equal(-1_000m, Settle(Jan1, Jan31, Jan31, output: 1_000m, input: 2_000m, credits: 0m).NetVatPayable);
    }

    [Fact]
    public void A_period_is_settled_on_or_after_its_last_day()
    {
        Assert.Equal("validation", Assert.Throws<DomainException>(() => Settle(Jan1, Jan31, new DateOnly(2026, 1, 30))).Code);
        Assert.Equal("validation", Assert.Throws<DomainException>(() => Settle(Jan31, Jan1, Jan31)).Code);
        Assert.Equal("validation", Assert.Throws<DomainException>(() => Settle(Jan1, Jan31, default)).Code);
    }

    [Fact]
    public void Overlap_and_reversal()
    {
        var s = Settle(Jan1, Jan31, Jan31);
        Assert.True(s.Overlaps(new DateOnly(2026, 1, 31), new DateOnly(2026, 2, 28)));
        Assert.False(s.Overlaps(new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28)));
        s.Reversed(Guid.NewGuid(), "Late bill");
        Assert.True(s.IsReversed);
        Assert.Throws<ConflictException>(() => s.Reversed(Guid.NewGuid(), "Again"));
    }
}
