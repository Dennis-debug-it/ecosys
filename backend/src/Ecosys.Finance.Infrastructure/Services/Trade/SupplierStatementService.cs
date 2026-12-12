using System.Text.RegularExpressions;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Trade;

/// <summary>
/// A line of the supplier's statement, in the supplier's currency. Positive is an invoice or debit note (the company owes
/// more); negative is a payment or credit note.
/// </summary>
public sealed record SupplierStatementLineRequest(DateOnly Date, string? Reference, decimal Amount, string? Description = null);

/// <summary>Lines from the first transaction the statement shows; the closing balance as the supplier states it.</summary>
public sealed record SupplierStatementRequest(DateOnly StatementDate, decimal ClosingBalance, IReadOnlyList<SupplierStatementLineRequest> Lines);

/// <summary>A bill, note or payment as the company booked it, signed like a statement line.</summary>
public sealed record BookedItem(Guid Id, string Kind, string? Number, string? Reference, DateOnly Date, decimal Amount, string Link);

public sealed record StatementOnlyLine(int LineIndex, SupplierStatementLineRequest Line);

public sealed record StatementMatch(int LineIndex, SupplierStatementLineRequest Line, BookedItem Booked, string MatchedBy, decimal Difference);

/// <summary>
/// The supplier's statement against the company's books. Items before the statement's first line are brought forward as
/// agreed. What remains after matching explains the difference in balances: items only on the statement (bills not yet
/// entered, payments the supplier has not applied) and items only in the books (payments in transit, disputed bills).
/// </summary>
public sealed record SupplierStatementReconciliation(
    Guid SupplierId, string SupplierName, string Currency, DateOnly StatementDate,
    decimal StatementBalance, decimal BooksBalance, decimal Difference, decimal BroughtForward,
    IReadOnlyList<StatementMatch> Matched,
    IReadOnlyList<StatementOnlyLine> OnStatementOnly,
    IReadOnlyList<BookedItem> InBooksOnly,
    decimal Unexplained);

public sealed partial class SupplierStatementService(FinanceDbContext db, CompanyContext companies)
{
    /// <summary>Dates further apart than this are not matched on amount alone.</summary>
    private const int AmountMatchDays = 10;

    public async Task<SupplierStatementReconciliation> ReconcileAsync(Guid companyId, Guid supplierId, SupplierStatementRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        if (request.Lines.Count is 0 or > 5000) throw new DomainException("validation", "A statement needs between 1 and 5,000 lines.");
        var supplier = await db.Parties.AsNoTracking().SingleOrDefaultAsync(p => p.Id == supplierId && p.CompanyId == companyId && p.Ledger == TradeLedger.Payables, ct)
            ?? throw new NotFoundException("Supplier", supplierId);
        var asOf = request.StatementDate;

        var documents = await db.TradeDocuments.AsNoTracking()
            .Where(d => d.CompanyId == companyId && d.PartyId == supplierId && d.Date <= asOf && d.CurrencyCode == supplier.CurrencyCode
                        && (d.Status == DocumentStatus.Posted || (d.Status == DocumentStatus.Voided && d.VoidDate > asOf)))
            .Select(d => new { d.Id, d.Kind, d.Number, d.Reference, d.Date, d.Total })
            .ToListAsync(ct);
        var settlements = await db.Settlements.AsNoTracking()
            .Where(s => s.CompanyId == companyId && s.PartyId == supplierId && s.Date <= asOf && s.CurrencyCode == supplier.CurrencyCode
                        && (s.Status == DocumentStatus.Posted || (s.Status == DocumentStatus.Voided && s.VoidDate > asOf)))
            .Select(s => new { s.Id, s.Number, s.Reference, s.Date, Total = s.CashAmount + s.WithholdingAmount })
            .ToListAsync(ct);
        var booked = documents.Select(d => new BookedItem(d.Id, d.Kind switch
            {
                TradeDocumentKind.Invoice => "Bill",
                TradeDocumentKind.DebitNote => "Debit note",
                _ => "Credit note",
            }, d.Number, d.Reference, d.Date, d.Kind.IsCharge() ? d.Total : -d.Total,
                d.Kind switch { TradeDocumentKind.Invoice => $"/bills/{d.Id}", TradeDocumentKind.DebitNote => $"/supplier-debit-notes/{d.Id}", _ => $"/supplier-credit-notes/{d.Id}" }))
            .Concat(settlements.Select(s => new BookedItem(s.Id, "Payment", s.Number, s.Reference, s.Date, -s.Total, $"/payments/{s.Id}")))
            .OrderBy(b => b.Date).ToList();

        var start = request.Lines.Min(l => l.Date);
        var broughtForward = booked.Where(b => b.Date < start).Sum(b => b.Amount);
        var open = booked.Where(b => b.Date >= start).ToList();
        var lines = request.Lines.Select((l, i) => (Index: i, Line: l)).ToList();
        var matched = new List<StatementMatch>();

        // First by reference: the supplier's invoice number on a bill, or the payment reference or number.
        foreach (var (index, line) in lines.ToList())
        {
            var key = Normalise(line.Reference);
            if (key is null) continue;
            var hit = open.Where(b => Math.Sign(b.Amount) == Math.Sign(line.Amount) && (Normalise(b.Reference) == key || Normalise(b.Number) == key))
                .OrderBy(b => Math.Abs(b.Amount - line.Amount)).FirstOrDefault();
            if (hit is null) continue;
            matched.Add(new StatementMatch(index, line, hit, "Reference", line.Amount - hit.Amount));
            open.Remove(hit);
            lines.Remove((index, line));
        }
        // Then the same amount within a few days.
        foreach (var (index, line) in lines.ToList())
        {
            var hit = open.Where(b => b.Amount == line.Amount && Math.Abs(b.Date.DayNumber - line.Date.DayNumber) <= AmountMatchDays)
                .OrderBy(b => Math.Abs(b.Date.DayNumber - line.Date.DayNumber)).FirstOrDefault();
            if (hit is null) continue;
            matched.Add(new StatementMatch(index, line, hit, "Amount and date", 0));
            open.Remove(hit);
            lines.Remove((index, line));
        }

        var books = booked.Sum(b => b.Amount);
        var difference = request.ClosingBalance - books;
        var explained = lines.Sum(l => l.Line.Amount) - open.Sum(b => b.Amount) + matched.Sum(m => m.Difference);
        return new SupplierStatementReconciliation(supplier.Id, supplier.Name, supplier.CurrencyCode, asOf, request.ClosingBalance, books, difference,
            broughtForward, matched.OrderBy(m => m.LineIndex).ToList(), lines.Select(l => new StatementOnlyLine(l.Index, l.Line)).ToList(), open,
            difference - explained);
    }

    private static string? Normalise(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        var text = NonAlphanumeric().Replace(reference, "").ToUpperInvariant().TrimStart('0');
        return text.Length == 0 ? null : text;
    }

    [GeneratedRegex("[^A-Za-z0-9]")]
    private static partial Regex NonAlphanumeric();
}
