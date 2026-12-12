using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Infrastructure.Services.Banking;

public sealed record ParsedStatementLine(int Row, DateOnly Date, string? Description, string? Reference, decimal Amount, decimal? Balance);

/// <summary>
/// Reads bank and M-Pesa statement CSV files by their column headings. Recognised headings (any case):
/// date or completion time; description, narration, details or particulars; reference, receipt no. or
/// cheque no.; amount (signed), or money in and money out columns (credit/paid in, debit/withdrawn); balance.
/// </summary>
public static class StatementCsv
{
    public const int MaxRows = 50_000;

    private static readonly string[] DateNames = ["date", "transaction date", "value date", "completion time", "posting date"];
    private static readonly string[] DescriptionNames = ["description", "narration", "details", "particulars", "narrative"];
    private static readonly string[] ReferenceNames = ["reference", "ref", "receipt no.", "receipt no", "receipt", "cheque no", "cheque no.", "transaction id"];
    private static readonly string[] AmountNames = ["amount"];
    private static readonly string[] InNames = ["money in", "credit", "credits", "paid in", "deposit", "deposits"];
    private static readonly string[] OutNames = ["money out", "debit", "debits", "withdrawn", "withdrawal", "withdrawals"];
    private static readonly string[] BalanceNames = ["balance", "running balance", "closing balance"];

    public static List<ParsedStatementLine> Parse(string text)
    {
        var rows = Csv.ReadRows(text);
        if (rows.Count < 2) throw new DomainException("validation", "The file has no statement lines.");
        if (rows.Count > MaxRows + 1) throw new DomainException("validation", $"A file can have at most {MaxRows} lines.");

        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int Find(string[] names) => header.FindIndex(names.Contains);
        var date = Find(DateNames);
        var description = Find(DescriptionNames);
        var reference = Find(ReferenceNames);
        var amount = Find(AmountNames);
        var moneyIn = Find(InNames);
        var moneyOut = Find(OutNames);
        var balance = Find(BalanceNames);
        if (date < 0) throw new DomainException("validation", "The file needs a date column.");
        if (amount < 0 && (moneyIn < 0 || moneyOut < 0))
            throw new DomainException("validation", "The file needs an amount column, or money in and money out columns.");

        var lines = new List<ParsedStatementLine>();
        var errors = new List<string>();
        for (var i = 1; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            string? Cell(int index) => index >= 0 && index < row.Count && !string.IsNullOrWhiteSpace(row[index]) ? row[index].Trim() : null;
            try
            {
                var value = amount >= 0
                    ? Number(Cell(amount)) ?? 0m
                    : (Number(Cell(moneyIn)) ?? 0m) - Math.Abs(Number(Cell(moneyOut)) ?? 0m);
                if (value == 0) continue;
                lines.Add(new ParsedStatementLine(i + 1, Date(Cell(date)), Cell(description), Cell(reference), value, Number(Cell(balance))));
            }
            catch (FormatException ex)
            {
                errors.Add($"Row {i + 1}: {ex.Message}");
                if (errors.Count == 20) break;
            }
        }
        if (errors.Count > 0) throw new DomainException("validation", "The file has errors and nothing was imported. " + string.Join(" ", errors));
        return lines;
    }

    private static DateOnly Date(string? text) => Csv.Date(text);

    private static decimal? Number(string? text) => Csv.Amount(text);
}
