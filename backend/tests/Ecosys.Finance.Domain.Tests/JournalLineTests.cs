using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using static Ecosys.Finance.Domain.Tests.TestData;

namespace Ecosys.Finance.Domain.Tests;

public class JournalLineTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();

    private static DomainException Fails(params JournalLineSpec[] lines) =>
        Assert.ThrowsAny<DomainException>(() => Draft().ReplaceLines(lines, Kes));

    [Fact]
    public void Line_with_both_debit_and_credit_is_refused() =>
        Assert.Contains("either a debit or a credit", Fails(new JournalLineSpec(A, 10m, 10m, "KES", 1m), Cr(B, 10m)).Message);

    [Fact]
    public void Line_with_neither_debit_nor_credit_is_refused() =>
        Assert.Contains("either a debit or a credit", Fails(new JournalLineSpec(A, 0m, 0m, "KES", 1m), Cr(B, 10m)).Message);

    [Fact]
    public void Negative_amounts_are_refused() =>
        Assert.Contains("negative", Fails(new JournalLineSpec(A, -10m, 0m, "KES", 1m), Cr(B, 10m)).Message);

    [Fact]
    public void More_decimals_than_the_currency_allows_are_refused()
    {
        Assert.Contains("at most 2 decimal places", Fails(Dr(A, 10.001m), Cr(B, 10.001m)).Message);
        Assert.Contains("at most 0 decimal places", Fails(Dr(A, 100.5m, "UGX", 0.035m), Cr(B, 3.52m)).Message);
    }

    [Fact]
    public void Base_currency_line_must_have_rate_one() =>
        Assert.Contains("rate of 1", Fails(Dr(A, 10m, "KES", 1.1m), Cr(B, 11m)).Message);

    [Fact]
    public void Unknown_currency_is_refused() =>
        Assert.Equal("unknown_currency", Fails(Dr(A, 10m, "ZAR", 7m), Cr(B, 70m)).Code);

    [Fact]
    public void Single_line_journal_is_refused() =>
        Assert.Contains("at least two lines", Fails(Dr(A, 10m)).Message);

    [Fact]
    public void Foreign_amounts_convert_to_base_rounded_half_away_from_zero()
    {
        var journal = Draft();
        // 10.05 USD x 129.25 = 1298.9625 KES, rounds to 1298.96; 0.10 x 129.25 = 12.925, rounds to 12.93
        journal.ReplaceLines([Dr(A, 10.05m, "USD", 129.25m), Dr(A, 0.10m, "USD", 129.25m), Cr(B, 1311.89m)], Kes);

        Assert.Equal(1298.96m, journal.Lines[0].BaseDebit);
        Assert.Equal(12.93m, journal.Lines[1].BaseDebit);
        Assert.Equal(1311.89m, journal.Lines[2].BaseCredit);
        Assert.True(journal.Balance.IsBalanced);
    }
}
