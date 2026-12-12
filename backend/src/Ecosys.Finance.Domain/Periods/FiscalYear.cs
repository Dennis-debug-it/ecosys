using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Periods;

public sealed class FiscalYear : ITenantOwned
{
    private readonly List<AccountingPeriod> _periods = [];

    private FiscalYear() { }

    /// <summary>Creates a fiscal year split into calendar-month periods; the last period ends on <paramref name="endDate"/>.</summary>
    public static FiscalYear Create(Guid companyId, string name, DateOnly startDate, DateOnly endDate)
    {
        if (endDate <= startDate)
            throw new DomainException("validation", "Fiscal year end must be after its start.");
        if (endDate > startDate.AddMonths(18).AddDays(-1))
            throw new DomainException("validation", "A fiscal year can be at most 18 months long.");

        var year = new FiscalYear
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Name = Guard.Required(name, "Fiscal year name", 30),
            StartDate = startDate,
            EndDate = endDate,
        };

        var number = 1;
        for (var start = startDate; start <= endDate; start = start.AddMonths(1).AddDays(1 - start.AddMonths(1).Day))
        {
            var monthEnd = new DateOnly(start.Year, start.Month, DateTime.DaysInMonth(start.Year, start.Month));
            var end = monthEnd < endDate ? monthEnd : endDate;
            year._periods.Add(AccountingPeriod.Create(year, number++, start, end));
        }

        return year;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string Name { get; private set; } = null!;
    public DateOnly StartDate { get; private set; }
    public DateOnly EndDate { get; private set; }
    public IReadOnlyList<AccountingPeriod> Periods => _periods;

    public bool IsClosed { get; private set; }

    /// <summary>The journal that moved the year's profit or loss to retained earnings.</summary>
    public Guid? ClosingJournalId { get; private set; }

    public void MarkClosed(Guid? closingJournalId)
    {
        if (IsClosed)
            throw new DomainException("year_closed", $"Fiscal year {Name} is already closed.");
        IsClosed = true;
        ClosingJournalId = closingJournalId;
    }

    public void MarkReopened()
    {
        if (!IsClosed)
            throw new DomainException("year_open", $"Fiscal year {Name} is not closed.");
        IsClosed = false;
        ClosingJournalId = null;
    }

    public bool Overlaps(DateOnly start, DateOnly end) => start <= EndDate && end >= StartDate;
}
