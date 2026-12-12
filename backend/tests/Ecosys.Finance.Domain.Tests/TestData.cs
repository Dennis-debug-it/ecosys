using Ecosys.Finance.Domain.Journals;

namespace Ecosys.Finance.Domain.Tests;

internal static class TestData
{
    public static readonly DateTimeOffset Now = new(2026, 7, 15, 9, 0, 0, TimeSpan.FromHours(3));
    public static readonly Guid CompanyId = Guid.NewGuid();

    public static readonly CurrencyContext Kes = new("KES", new Dictionary<string, int>
    {
        ["KES"] = 2,
        ["USD"] = 2,
        ["EUR"] = 2,
        ["UGX"] = 0,
    });

    public static JournalLineSpec Dr(Guid account, decimal amount, string currency = "KES", decimal rate = 1m) =>
        new(account, amount, 0m, currency, rate);

    public static JournalLineSpec Cr(Guid account, decimal amount, string currency = "KES", decimal rate = 1m) =>
        new(account, 0m, amount, currency, rate);

    public static JournalEntry Draft(JournalType type = JournalType.Manual, string createdBy = "maker") =>
        JournalEntry.CreateDraft(CompanyId, type, new DateOnly(2026, 7, 15), "Test journal", null, createdBy, Now);

    public static JournalEntry PostedManual(params JournalLineSpec[] lines)
    {
        var journal = Draft();
        journal.ReplaceLines(lines, Kes);
        journal.Submit("maker", Now, Kes);
        journal.Post("JV-FY2026-000001", Guid.NewGuid(), "checker", Now, null, Kes);
        return journal;
    }
}
