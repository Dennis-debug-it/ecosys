using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using static Ecosys.Finance.Domain.Tests.TestData;

namespace Ecosys.Finance.Domain.Tests;

public class JournalPostingTests
{
    private static readonly Guid Cash = Guid.NewGuid();
    private static readonly Guid Sales = Guid.NewGuid();
    private static readonly Guid UsdBank = Guid.NewGuid();
    private static readonly Guid Rounding = Guid.NewGuid();

    [Fact]
    public void Balanced_manual_journal_posts_after_submission_by_a_different_user()
    {
        var journal = PostedManual(Dr(Cash, 1000m), Cr(Sales, 1000m));

        Assert.Equal(JournalStatus.Posted, journal.Status);
        Assert.Equal("JV-FY2026-000001", journal.Number);
        Assert.Equal("checker", journal.PostedBy);
    }

    [Fact]
    public void Unbalanced_base_currency_journal_cannot_be_submitted()
    {
        var journal = Draft();
        journal.ReplaceLines([Dr(Cash, 1000m), Cr(Sales, 999.99m)], Kes);

        var ex = Assert.ThrowsAny<DomainException>(() => journal.Submit("maker", Now, Kes));
        Assert.Equal("unbalanced", ex.Code);
    }

    [Fact]
    public void Manual_journal_must_be_submitted_before_posting()
    {
        var journal = Draft();
        journal.ReplaceLines([Dr(Cash, 10m), Cr(Sales, 10m)], Kes);

        var ex = Assert.ThrowsAny<DomainException>(() => journal.Post("N1", Guid.NewGuid(), "checker", Now, null, Kes));
        Assert.Equal("not_submitted", ex.Code);
    }

    [Fact]
    public void Maker_cannot_post_their_own_journal()
    {
        var journal = Draft(createdBy: "alice");
        journal.ReplaceLines([Dr(Cash, 10m), Cr(Sales, 10m)], Kes);
        journal.Submit("alice", Now, Kes);

        var ex = Assert.ThrowsAny<DomainException>(() => journal.Post("N1", Guid.NewGuid(), "ALICE", Now, null, Kes));
        Assert.Equal("segregation_of_duties", ex.Code);
    }

    [Fact]
    public void Posted_journal_cannot_be_edited_or_posted_again()
    {
        var journal = PostedManual(Dr(Cash, 10m), Cr(Sales, 10m));

        Assert.Equal("not_draft", Assert.ThrowsAny<DomainException>(() => journal.ReplaceLines([Dr(Cash, 5m), Cr(Sales, 5m)], Kes)).Code);
        Assert.Equal("not_draft", Assert.ThrowsAny<DomainException>(() => journal.UpdateHeader(new DateOnly(2026, 7, 1), "x", null)).Code);
        Assert.Equal("already_posted", Assert.ThrowsAny<DomainException>(() => journal.Post("N2", Guid.NewGuid(), "checker", Now, null, Kes)).Code);
    }

    [Fact]
    public void Conversion_rounding_within_tolerance_goes_to_the_rounding_account()
    {
        // Three USD debits of 0.10 at 129.25 each convert to 12.93 (12.925 rounded up), total 38.79.
        // The 0.30 USD credit converts to 38.78 (38.775 rounded up). Debits exceed credits by 0.01.
        var journal = JournalEntry.CreateDraft(CompanyId, JournalType.System, new DateOnly(2026, 7, 15), "FX", null, "system", Now);
        journal.ReplaceLines(
        [
            Dr(Cash, 0.10m, "USD", 129.25m),
            Dr(Cash, 0.10m, "USD", 129.25m),
            Dr(Cash, 0.10m, "USD", 129.25m),
            Cr(UsdBank, 0.30m, "USD", 129.25m),
        ], Kes);
        Assert.Equal(0.01m, journal.Balance.Difference);

        journal.Post("JV-1", Guid.NewGuid(), "system", Now, Rounding, Kes);

        var rounding = journal.Lines[^1];
        Assert.Equal(Rounding, rounding.AccountId);
        Assert.Equal(0.01m, rounding.BaseCredit);
        Assert.Equal("KES", rounding.CurrencyCode);
        Assert.True(journal.Balance.IsBalanced);
    }

    [Fact]
    public void Conversion_rounding_needs_a_rounding_account()
    {
        var journal = JournalEntry.CreateDraft(CompanyId, JournalType.System, new DateOnly(2026, 7, 15), "FX", null, "system", Now);
        journal.ReplaceLines([Dr(Cash, 0.10m, "USD", 129.25m), Dr(Cash, 0.10m, "USD", 129.25m), Cr(UsdBank, 0.20m, "USD", 129.25m)], Kes);
        Assert.Equal(0.01m, journal.Balance.Difference);

        var ex = Assert.ThrowsAny<DomainException>(() => journal.Post("JV-1", Guid.NewGuid(), "system", Now, null, Kes));
        Assert.Equal("rounding_account_missing", ex.Code);
    }

    [Fact]
    public void Difference_larger_than_rounding_is_refused_even_with_a_rounding_account()
    {
        var journal = JournalEntry.CreateDraft(CompanyId, JournalType.System, new DateOnly(2026, 7, 15), "FX", null, "system", Now);
        journal.ReplaceLines([Dr(UsdBank, 100m, "USD", 129.25m), Cr(Sales, 12900m)], Kes);

        var ex = Assert.ThrowsAny<DomainException>(() => journal.Post("JV-1", Guid.NewGuid(), "system", Now, Rounding, Kes));
        Assert.Equal("unbalanced", ex.Code);
    }

    [Fact]
    public void Reversal_nets_the_original_to_zero_on_every_account_and_currency()
    {
        var original = PostedManual(
            Dr(Cash, 1500m),
            Dr(UsdBank, 10m, "USD", 129.25m),
            Cr(Sales, 2792.50m));

        var reversal = JournalEntry.CreateReversal(original, new DateOnly(2026, 7, 31), "Posted to wrong customer", "checker", Now);

        Assert.Equal(original.Id, reversal.ReversesJournalId);
        Assert.Equal(JournalType.Reversal, reversal.Type);
        var net = original.Lines.Concat(reversal.Lines)
            .GroupBy(l => (l.AccountId, l.CurrencyCode))
            .Select(g => (Txn: g.Sum(l => l.Debit - l.Credit), Base: g.Sum(l => l.BaseDebit - l.BaseCredit)));
        Assert.All(net, n => Assert.Equal((0m, 0m), n));
    }

    [Fact]
    public void Only_posted_non_reversal_journals_can_be_reversed()
    {
        var draft = Draft();
        draft.ReplaceLines([Dr(Cash, 10m), Cr(Sales, 10m)], Kes);
        Assert.Equal("not_posted", Assert.ThrowsAny<DomainException>(() => JournalEntry.CreateReversal(draft, new DateOnly(2026, 7, 20), "x", "u", Now)).Code);

        var original = PostedManual(Dr(Cash, 10m), Cr(Sales, 10m));
        var reversal = JournalEntry.CreateReversal(original, new DateOnly(2026, 7, 20), "error", "checker", Now);
        reversal.Post("JV-2", Guid.NewGuid(), "checker", Now, null, Kes);
        Assert.Equal("reverse_reversal", Assert.ThrowsAny<DomainException>(() => JournalEntry.CreateReversal(reversal, new DateOnly(2026, 7, 21), "x", "u", Now)).Code);
    }

    [Fact]
    public void Reversal_cannot_be_dated_before_the_original()
    {
        var original = PostedManual(Dr(Cash, 10m), Cr(Sales, 10m));
        Assert.ThrowsAny<DomainException>(() => JournalEntry.CreateReversal(original, new DateOnly(2026, 7, 14), "x", "u", Now));
    }

    [Fact]
    public void Returned_journal_goes_back_to_draft_and_can_be_edited()
    {
        var journal = Draft();
        journal.ReplaceLines([Dr(Cash, 10m), Cr(Sales, 10m)], Kes);
        journal.Submit("maker", Now, Kes);
        journal.ReturnToDraft();

        journal.ReplaceLines([Dr(Cash, 20m), Cr(Sales, 20m)], Kes);
        Assert.Equal(JournalStatus.Draft, journal.Status);
        Assert.Null(journal.SubmittedBy);
    }

    /// <summary>
    /// Property check from the plan: after any sequence of postings and reversals, the trial balance balances.
    /// </summary>
    [Fact]
    public void Trial_balance_balances_after_random_postings_and_reversals()
    {
        var random = new Random(20261205);
        var accounts = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        var posted = new List<JournalEntry>();

        for (var i = 0; i < 500; i++)
        {
            if (posted.Count > 0 && random.Next(5) == 0)
            {
                var original = posted[random.Next(posted.Count)];
                if (original.Type != JournalType.Reversal && !posted.Any(p => p.ReversesJournalId == original.Id))
                {
                    var reversal = JournalEntry.CreateReversal(original, original.EntryDate, "test", "checker", Now);
                    reversal.Post($"R{i}", Guid.NewGuid(), "checker", Now, Rounding, Kes);
                    posted.Add(reversal);
                    continue;
                }
            }

            var journal = JournalEntry.CreateDraft(CompanyId, JournalType.System, new DateOnly(2026, 7, 15), $"J{i}", null, "system", Now);
            var specs = new List<JournalLineSpec>();
            var kesTotal = 0m;
            for (var n = random.Next(1, 5); n > 0; n--)
            {
                var amount = Math.Round((decimal)random.NextDouble() * 10_000m, 2) + 0.01m;
                var rate = Math.Round(120m + (decimal)random.NextDouble() * 20m, 4);
                if (random.Next(3) == 0)
                {
                    specs.Add(Dr(accounts[random.Next(accounts.Length)], amount, "USD", rate));
                    kesTotal += Money.Round(amount * rate, 2);
                }
                else
                {
                    specs.Add(Dr(accounts[random.Next(accounts.Length)], amount));
                    kesTotal += amount;
                }
            }
            specs.Add(Cr(accounts[random.Next(accounts.Length)], kesTotal));
            journal.ReplaceLines(specs, Kes);
            journal.Post($"J{i}", Guid.NewGuid(), "system", Now, Rounding, Kes);
            posted.Add(journal);
        }

        var lines = posted.SelectMany(j => j.Lines).ToList();
        Assert.Equal(lines.Sum(l => l.BaseDebit), lines.Sum(l => l.BaseCredit));
        Assert.All(posted, j => Assert.True(j.Balance.IsBalanced));
    }

    [Fact]
    public void A_journal_needs_a_date()
    {
        var ex = Assert.ThrowsAny<DomainException>(() =>
            JournalEntry.CreateDraft(CompanyId, JournalType.Manual, default, "No date", null, "maker", Now));
        Assert.Equal("Journal date is required.", ex.Message);

        var journal = Draft();
        Assert.ThrowsAny<DomainException>(() => journal.UpdateHeader(default, "No date", null));
        Assert.Equal(new DateOnly(2026, 7, 15), journal.EntryDate);
    }
}
