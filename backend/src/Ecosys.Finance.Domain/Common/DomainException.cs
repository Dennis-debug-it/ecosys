namespace Ecosys.Finance.Domain.Common;

/// <summary>
/// A business rule was broken. The code is stable and machine-readable; the message is for people.
/// </summary>
public class DomainException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>The requested record does not exist, or belongs to another tenant or company.</summary>
public sealed class NotFoundException(string entity, object key)
    : DomainException("not_found", $"{entity} '{key}' was not found.");

/// <summary>The request conflicts with the current state, for example a concurrent change.</summary>
public sealed class ConflictException(string code, string message) : DomainException(code, message);
