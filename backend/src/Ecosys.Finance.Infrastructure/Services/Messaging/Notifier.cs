using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Messaging;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Messaging;

/// <summary>Permission strings that notifications are addressed to. They match the API's permissions.</summary>
public static class Audiences
{
    public const string JournalApprovers = "finance.journals.approve";
    public const string PayablesApprovers = "finance.payables.approve";
    public const string TaxManagers = "finance.tax.manage";
    public const string CashManagers = "finance.cash.manage";
    public const string BudgetApprovers = "finance.budgets.approve";
    public const string ClaimApprovers = "finance.claims.approve";
    public const string ClaimsFinance = "finance.claims.finance";
}

public sealed record NotificationItem(Notification Notification, bool IsRead);

/// <summary>In-app notifications: to approvers when something awaits them, and to makers when it is approved or returned.</summary>
public sealed class Notifier(FinanceDbContext db, ICurrentUser user, TimeProvider clock)
{
    public const int MaxListed = 100;
    private const string AllPermissions = "finance.*";

    /// <summary>Adds a notification, saved with the caller's next SaveChanges.</summary>
    public void ToAudience(Guid companyId, string audience, string category, string title, string? body, string? link) =>
        db.Notifications.Add(Notification.Create(companyId, audience, null, category, title, body, link, clock.GetUtcNow()));

    /// <summary>Notifies one user, unless it is the person acting now: nobody needs telling what they just did.</summary>
    public void ToUser(Guid companyId, string recipient, string category, string title, string? body, string? link)
    {
        if (string.Equals(recipient, user.UserId, StringComparison.OrdinalIgnoreCase)) return;
        db.Notifications.Add(Notification.Create(companyId, null, recipient, category, title, body, link, clock.GetUtcNow()));
    }

    /// <summary>The current user's notifications: addressed to them, or to a permission they hold. Newest first.</summary>
    public async Task<(List<NotificationItem> Items, int Unread)> ListAsync(Guid? companyId, IReadOnlyCollection<string> permissions, bool unreadOnly,
        CancellationToken ct)
    {
        var me = user.UserId;
        var all = permissions.Contains(AllPermissions);
        var audiences = permissions.ToList();
        var mine = db.Notifications.AsNoTracking()
            .Where(n => (n.Recipient == me) || (n.Audience != null && (all || audiences.Contains(n.Audience))))
            .Where(n => companyId == null || n.CompanyId == companyId);
        var read = db.NotificationReads.Where(r => r.UserId == me);

        var unread = await mine.CountAsync(n => !read.Any(r => r.NotificationId == n.Id), ct);
        var query = unreadOnly ? mine.Where(n => !read.Any(r => r.NotificationId == n.Id)) : mine;
        var items = await query
            .OrderByDescending(n => n.CreatedAt)
            .Take(MaxListed)
            .Select(n => new NotificationItem(n, read.Any(r => r.NotificationId == n.Id)))
            .ToListAsync(ct);
        return (items, unread);
    }

    public async Task MarkReadAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var me = user.UserId;
        var list = ids.Distinct().ToList();
        var already = await db.NotificationReads.Where(r => r.UserId == me && list.Contains(r.NotificationId)).Select(r => r.NotificationId).ToListAsync(ct);
        var existing = await db.Notifications.Where(n => list.Contains(n.Id)).Select(n => n.Id).ToListAsync(ct);
        foreach (var id in existing.Except(already))
            db.NotificationReads.Add(new NotificationRead(id, me, clock.GetUtcNow()));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Marked read concurrently: nothing to do.
        }
    }

    public async Task MarkAllReadAsync(Guid? companyId, IReadOnlyCollection<string> permissions, CancellationToken ct)
    {
        var (items, _) = await ListAsync(companyId, permissions, unreadOnly: true, ct);
        if (items.Count == 0) return;
        await MarkReadAsync(items.Select(i => i.Notification.Id).ToList(), ct);
        if (items.Count == MaxListed) await MarkAllReadAsync(companyId, permissions, ct);
    }
}
