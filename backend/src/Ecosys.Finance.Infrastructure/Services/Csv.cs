using System.Globalization;
using System.Text;

namespace Ecosys.Finance.Infrastructure.Services;

/// <summary>CSV reading shared by statement and data migration imports.</summary>
public static class Csv
{
    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "dd/MM/yyyy", "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm",
        "d/M/yyyy", "dd-MM-yyyy", "dd.MM.yyyy", "dd MMM yyyy", "d MMM yyyy", "dd-MMM-yyyy", "dd-MMM-yy",
    ];

    /// <summary>RFC 4180: commas, quoted fields with doubled quotes, line breaks inside quotes. A leading BOM is ignored.</summary>
    public static List<List<string>> ReadRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
                continue;
            }
            switch (c)
            {
                case '"': quoted = true; break;
                case ',': row.Add(field.ToString()); field.Clear(); break;
                case '\r': break;
                case '\n': row.Add(field.ToString()); field.Clear(); rows.Add(row); row = []; break;
                case '﻿' when i == 0: break;
                default: field.Append(c); break;
            }
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }

    /// <summary>Day-first dates as used in Kenya, or ISO dates. Throws FormatException.</summary>
    public static DateOnly Date(string? text)
    {
        if (text is null) throw new FormatException("the date is empty.");
        if (DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var value))
            return DateOnly.FromDateTime(value);
        throw new FormatException($"'{text}' is not a date.");
    }

    /// <summary>
    /// Amounts with thousands separators, an optional KES prefix, brackets for negatives and CR/DR suffixes
    /// (DR negative, as on bank statements). Throws FormatException.
    /// </summary>
    public static decimal? Amount(string? text)
    {
        if (text is null) return null;
        var cleaned = text.Replace(",", "").Replace(" ", "").Replace("KES", "", StringComparison.OrdinalIgnoreCase);
        var negative = cleaned.StartsWith('(') && cleaned.EndsWith(')');
        if (negative) cleaned = cleaned[1..^1];
        if (cleaned.EndsWith("CR", StringComparison.OrdinalIgnoreCase)) cleaned = cleaned[..^2];
        if (cleaned.EndsWith("DR", StringComparison.OrdinalIgnoreCase)) { cleaned = cleaned[..^2]; negative = !negative; }
        if (!decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
            throw new FormatException($"'{text}' is not an amount.");
        return negative ? -value : value;
    }
}
