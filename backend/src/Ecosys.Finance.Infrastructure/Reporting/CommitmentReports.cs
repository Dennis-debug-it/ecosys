using Ecosys.Finance.Domain.Commitments;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Reporting;

public sealed record CommitmentUse(DateOnly Date, decimal Amount, Guid? TradeDocumentId, Guid? JournalId, bool Counts);

/// <summary>
/// One quotation or purchase order. Used counts invoices, bills and goods received notes that are still in force; a voided
/// document or reversed goods received note gives its amount back. Open is what remains while the commitment is open, never
/// below zero; a closed or cancelled commitment has nothing open. Base amounts use the commitment's rate.
/// </summary>
public sealed record CommitmentRow(
    Guid Id, CommitmentKind Kind, string Source, string Number, Guid PartyId, string PartyCode, string PartyName, DateOnly Date,
    string Currency, decimal ExchangeRate, CommitmentStatus Status, string? StatusReason, int Revision, string? Description,
    decimal Total, decimal Used, decimal Open, decimal OpenBase, IReadOnlyList<CommitmentLine> Lines);

public sealed record CommitmentDetail(CommitmentRow Commitment, IReadOnlyList<CommitmentUse> Uses);

public sealed record CommitmentSummary(DateOnly AsOf, string Currency, CommitmentKind? Kind, IReadOnlyList<CommitmentRow> Commitments,
    decimal OpenSalesOrders, decimal OpenPurchaseOrders);

public sealed class CommitmentReports(FinanceDbContext db, CompanyContext companies)
{
    /// <summary>Commitments dated on or before the date, as they stand at that date.</summary>
    public async Task<CommitmentSummary> ListAsync(Guid companyId, DateOnly asOf, CommitmentKind? kind, bool openOnly, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var rows = await RowsAsync(companyId, asOf, kind, null, ct);
        if (openOnly) rows = rows.Where(r => r.Open > 0).ToList();
        return new CommitmentSummary(asOf, company.BaseCurrency, kind, rows,
            rows.Where(r => r.Kind == CommitmentKind.SalesOrder).Sum(r => r.OpenBase),
            rows.Where(r => r.Kind == CommitmentKind.PurchaseOrder).Sum(r => r.OpenBase));
    }

    public async Task<CommitmentDetail> GetAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        await companies.GetAsync(companyId, ct);
        var row = (await RowsAsync(companyId, DateOnly.MaxValue, null, id, ct)).SingleOrDefault() ?? throw new NotFoundException("Commitment", id);
        var uses = await UsesAsync(companyId, [id], DateOnly.MaxValue, ct);
        return new CommitmentDetail(row, uses.GetValueOrDefault(id) ?? []);
    }

    /// <summary>
    /// Open commitments spread over projects by their lines, in base currency: purchase orders give committed cost, accepted
    /// quotations give backlog. What has been used is taken off each line in proportion to the line's share of the total.
    /// </summary>
    public async Task<Dictionary<Guid, (decimal Committed, decimal Backlog)>> OpenByProjectAsync(Guid companyId, DateOnly asOf, CancellationToken ct)
    {
        var result = new Dictionary<Guid, (decimal Committed, decimal Backlog)>();
        foreach (var row in await RowsAsync(companyId, asOf, null, null, ct))
        {
            if (row.Open <= 0) continue;
            var share = row.Open / row.Total;
            foreach (var line in row.Lines.Where(l => l.ProjectId is not null))
            {
                var amount = Money.Round(line.Amount * share * row.ExchangeRate, 2);
                var current = result.GetValueOrDefault(line.ProjectId!.Value);
                result[line.ProjectId.Value] = row.Kind == CommitmentKind.PurchaseOrder
                    ? (current.Committed + amount, current.Backlog)
                    : (current.Committed, current.Backlog + amount);
            }
        }
        return result;
    }

    private async Task<List<CommitmentRow>> RowsAsync(Guid companyId, DateOnly asOf, CommitmentKind? kind, Guid? id, CancellationToken ct)
    {
        var commitments = await db.Commitments.AsNoTracking()
            .Where(c => c.CompanyId == companyId && c.Date <= asOf && (kind == null || c.Kind == kind) && (id == null || c.Id == id))
            .OrderBy(c => c.Kind).ThenBy(c => c.Date).ThenBy(c => c.Number)
            .ToListAsync(ct);
        if (commitments.Count == 0) return [];
        var partyIds = commitments.Select(c => c.PartyId).Distinct().ToList();
        var parties = await db.Parties.AsNoTracking().Where(p => partyIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => new { p.Code, p.Name }, ct);
        var uses = await UsesAsync(companyId, commitments.Select(c => c.Id).ToList(), asOf, ct);

        return commitments.Select(c =>
        {
            var used = (uses.GetValueOrDefault(c.Id) ?? []).Where(u => u.Counts).Sum(u => u.Amount);
            var open = c.Status == CommitmentStatus.Open ? Math.Max(0, c.Total - used) : 0m;
            var party = parties[c.PartyId];
            return new CommitmentRow(c.Id, c.Kind, c.Source, c.Number, c.PartyId, party.Code, party.Name, c.Date, c.CurrencyCode, c.ExchangeRate,
                c.Status, c.StatusReason, c.Revision, c.Description, c.Total, used, open, Money.Round(open * c.ExchangeRate, 2), c.Lines);
        }).ToList();
    }

    private async Task<Dictionary<Guid, List<CommitmentUse>>> UsesAsync(Guid companyId, List<Guid> ids, DateOnly asOf, CancellationToken ct)
    {
        var uses = await db.CommitmentConsumptions.AsNoTracking()
            .Where(u => u.CompanyId == companyId && ids.Contains(u.CommitmentId) && u.Date <= asOf)
            .Select(u => new
            {
                u.CommitmentId,
                u.Date,
                u.Amount,
                u.TradeDocumentId,
                u.JournalId,
                Voided = u.TradeDocumentId != null && db.TradeDocuments.Any(d => d.Id == u.TradeDocumentId && d.Status == DocumentStatus.Voided),
                Reversed = u.JournalId != null && db.JournalEntries.Any(j => j.ReversesJournalId == u.JournalId),
            })
            .OrderBy(u => u.Date)
            .ToListAsync(ct);
        return uses.GroupBy(u => u.CommitmentId).ToDictionary(g => g.Key,
            g => g.Select(u => new CommitmentUse(u.Date, u.Amount, u.TradeDocumentId, u.JournalId, !u.Voided && !u.Reversed)).ToList());
    }
}
