using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Messaging;

/// <summary>
/// An in-app notification. It goes either to one user (Recipient) or to everyone holding a permission (Audience), such as
/// the approvers of journals: Ecosys authentication owns the users, so Finance addresses roles rather than lists of people.
/// </summary>
public sealed class Notification : ITenantOwned
{
    private Notification() { }

    public static Notification Create(Guid? companyId, string? audience, string? recipient, string category, string title, string? body,
        string? link, DateTimeOffset now)
    {
        if ((audience is null) == (recipient is null))
            throw new DomainException("validation", "A notification goes to a permission or to a user, not both.");
        return new Notification
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Audience = Guard.Optional(audience, "Audience", 100),
            Recipient = Guard.Optional(recipient, "Recipient", 100),
            Category = Guard.Required(category, "Category", 30),
            Title = Guard.Required(title, "Title", 200),
            Body = Guard.Optional(body, "Body", 1000),
            Link = Guard.Optional(link, "Link", 300),
            CreatedAt = now,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid? CompanyId { get; private set; }
    public string? Audience { get; private set; }
    public string? Recipient { get; private set; }
    public string Category { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public string? Body { get; private set; }

    /// <summary>Path in the web app, relative to the company, for example "/journals/{id}".</summary>
    public string? Link { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
}

/// <summary>That a user has read a notification.</summary>
public sealed class NotificationRead : ITenantOwned
{
    private NotificationRead() { }

    public NotificationRead(Guid notificationId, string userId, DateTimeOffset now)
    {
        NotificationId = notificationId;
        UserId = userId;
        ReadAt = now;
    }

    public Guid TenantId { get; set; }
    public Guid NotificationId { get; private set; }
    public string UserId { get; private set; } = null!;
    public DateTimeOffset ReadAt { get; private set; }
}
