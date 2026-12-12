namespace Ecosys.Finance.Domain.Common;

internal static class Guard
{
    public static string Required(string? value, string field, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new DomainException("validation", $"{field} is required.");
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new DomainException("validation", $"{field} must be at most {maxLength} characters.");
        return trimmed;
    }

    /// <summary>Rejects an unset date. A JSON body that leaves a date out binds to 0001-01-01.</summary>
    public static DateOnly Date(DateOnly value, string field) =>
        value == default ? throw new DomainException("validation", $"{field} is required.") : value;

    public static string? Optional(string? value, string field, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new DomainException("validation", $"{field} must be at most {maxLength} characters.");
        return trimmed;
    }

    public static string CurrencyCode(string? value)
    {
        var code = Required(value, "Currency code", 3).ToUpperInvariant();
        if (code.Length != 3 || !code.All(char.IsAsciiLetterUpper))
            throw new DomainException("validation", $"'{value}' is not a valid ISO 4217 currency code.");
        return code;
    }
}
