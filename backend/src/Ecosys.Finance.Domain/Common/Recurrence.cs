namespace Ecosys.Finance.Domain.Common;

public enum RecurrenceFrequency
{
    Weekly,
    Monthly,
    Quarterly,
    Yearly,
}

/// <summary>
/// Schedule arithmetic for recurring journals and invoices. Each occurrence is computed from the start date,
/// not from the previous one, so a schedule starting on the 31st runs on the last day of short months and
/// returns to the 31st afterwards.
/// </summary>
public static class Recurrence
{
    public const int MaxOccurrences = 1000;

    public static DateOnly Occurrence(DateOnly start, RecurrenceFrequency frequency, int interval, int index)
    {
        if (interval is < 1 or > 52)
            throw new DomainException("validation", "The repeat interval must be between 1 and 52.");
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(index));
        return frequency switch
        {
            RecurrenceFrequency.Weekly => start.AddDays(7 * interval * index),
            RecurrenceFrequency.Monthly => start.AddMonths(interval * index),
            RecurrenceFrequency.Quarterly => start.AddMonths(3 * interval * index),
            RecurrenceFrequency.Yearly => start.AddYears(interval * index),
            _ => throw new DomainException("validation", "Unknown frequency."),
        };
    }

    public static void Validate(DateOnly start, DateOnly? end, int? count, int interval)
    {
        _ = Occurrence(start, RecurrenceFrequency.Monthly, interval, 0);
        if (end is { } e && e < start)
            throw new DomainException("validation", "The end date must not be before the start date.");
        if (count is { } c && c is < 1 or > MaxOccurrences)
            throw new DomainException("validation", $"The number of occurrences must be between 1 and {MaxOccurrences}.");
    }
}

/// <summary>The business day in Kenya (East Africa Time, UTC+3, no daylight saving).</summary>
public static class BusinessDate
{
    private static readonly TimeSpan Offset = TimeSpan.FromHours(3);

    public static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(Offset).DateTime);
}
