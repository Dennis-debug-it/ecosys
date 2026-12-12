using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Trade;

internal static class TradeBalances
{
    /// <summary>
    /// What a party owes (receivables) or is owed (payables) now, in base currency at the documents' rates:
    /// open invoices less open credit notes and unallocated receipts or payments.
    /// </summary>
    public static async Task<decimal> PartyBaseBalanceAsync(FinanceDbContext db, Guid companyId, TradeLedger ledger, Guid partyId, CancellationToken ct)
    {
        var documents = await db.TradeDocuments.AsNoTracking()
            .Where(d => d.CompanyId == companyId && d.Ledger == ledger && d.PartyId == partyId && d.Status == DocumentStatus.Posted)
            .GroupBy(d => d.Kind)
            .Select(g => new { Kind = g.Key, Open = g.Sum(d => d.BaseTotal - d.AllocatedBase) })
            .ToListAsync(ct);
        var unallocated = await db.Settlements.AsNoTracking()
            .Where(s => s.CompanyId == companyId && s.Ledger == ledger && s.PartyId == partyId && s.Status == DocumentStatus.Posted)
            .SumAsync(s => s.BaseTotal - s.AllocatedBase, ct);

        return documents.Sum(d => d.Kind.IsCharge() ? d.Open : -d.Open) - unallocated;
    }
}
