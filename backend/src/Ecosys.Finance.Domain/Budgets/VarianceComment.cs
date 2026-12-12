using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Budgets;

/// <summary>
/// Management's explanation of a variance on an account for a reporting period, optionally for one cost centre,
/// department or project. It is kept with the figures so the monthly pack carries the reasons, and the author's name
/// and times stay with it.
/// </summary>
public sealed class VarianceComment : ITenantOwned
{
    public const int MaxLength = 2000;

    private VarianceComment() { }

    public VarianceComment(Guid companyId, Guid accountId, DateOnly from, DateOnly to, Guid? dimensionId, string text, string author, DateOnly? followUpBy,
        DateTimeOffset now)
    {
        if (from > to) throw new DomainException("validation", "The start date must not be after the end date.");
        Id = Guid.NewGuid();
        CompanyId = companyId;
        AccountId = accountId;
        From = from;
        To = to;
        DimensionId = dimensionId;
        Author = author;
        CreatedAt = now;
        Edit(text, followUpBy, now);
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid AccountId { get; private set; }
    public DateOnly From { get; private set; }
    public DateOnly To { get; private set; }

    /// <summary>The cost centre, department or project the explanation is for, if not the whole company.</summary>
    public Guid? DimensionId { get; private set; }

    public string Text { get; private set; } = null!;

    /// <summary>When the action the comment promises should be checked, if any.</summary>
    public DateOnly? FollowUpBy { get; private set; }

    public string Author { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public uint Version { get; private set; }

    public void Edit(string text, DateOnly? followUpBy, DateTimeOffset now)
    {
        Text = Guard.Required(text, "Comment", MaxLength);
        FollowUpBy = followUpBy;
        UpdatedAt = now;
    }

    public void EnsureAuthor(string userId)
    {
        if (!string.Equals(userId, Author, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("not_author", "Only the author can change or remove a comment; add your own instead.");
    }
}
