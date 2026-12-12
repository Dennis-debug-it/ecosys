using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Commitments;

public enum CommitmentKind
{
    /// <summary>A quotation the customer accepted (CRM): work won but not yet invoiced. The order book.</summary>
    SalesOrder,

    /// <summary>An approved purchase order (Procurement): spend promised but not yet received or billed.</summary>
    PurchaseOrder,
}

public enum CommitmentStatus
{
    Open,

    /// <summary>Finished in the source system; whatever was not used is released.</summary>
    Closed,

    Cancelled,
}

/// <summary>A line of a commitment: what it is for, and where its cost or revenue will land. Amounts are net of tax.</summary>
public sealed record CommitmentLine(string Description, decimal Amount, Guid? AccountId = null, Guid? CostCentreId = null, Guid? DepartmentId = null,
    Guid? ProjectId = null);

/// <summary>
/// An approved quotation or purchase order. It posts nothing: no liability or revenue exists until goods or services are
/// received or delivered. It shows what is promised, so reports can give committed cost and order backlog. Invoices, bills and
/// goods received notes that name it use it up.
/// </summary>
public sealed class Commitment : ITenantOwned
{
    public const int MaxLines = 500;

    private Commitment() { }

    public static Commitment Create(Guid companyId, CommitmentKind kind, string source, string number, Guid partyId, DateOnly date, string currencyCode,
        decimal exchangeRate, string? description, IReadOnlyList<CommitmentLine> lines, DateTimeOffset now)
    {
        var commitment = new Commitment
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Kind = kind,
            Source = Guard.Required(source, "Source", 50),
            Number = Guard.Required(number, "Number", 60),
            PartyId = partyId,
            CurrencyCode = Guard.Required(currencyCode, "Currency", 3).ToUpperInvariant(),
            Status = CommitmentStatus.Open,
            CreatedAt = now,
        };
        commitment.Revise(date, exchangeRate, description, lines, now);
        commitment.Revision = 1;
        return commitment;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public CommitmentKind Kind { get; private set; }

    /// <summary>The system that sent it, and its number there: the commitment's identity.</summary>
    public string Source { get; private set; } = null!;

    public string Number { get; private set; } = null!;
    public Guid PartyId { get; private set; }
    public DateOnly Date { get; private set; }
    public string CurrencyCode { get; private set; } = null!;

    /// <summary>Base currency per unit of the commitment's currency, as at the commitment date.</summary>
    public decimal ExchangeRate { get; private set; }

    public string? Description { get; private set; }
    public CommitmentStatus Status { get; private set; }
    public int Revision { get; private set; }
    public List<CommitmentLine> Lines { get; private set; } = [];
    public decimal Total { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public string? StatusReason { get; private set; }
    public uint Version { get; private set; }

    /// <summary>A changed order replaces the lines. Only an open commitment changes.</summary>
    public void Revise(DateOnly date, decimal exchangeRate, string? description, IReadOnlyList<CommitmentLine> lines, DateTimeOffset now)
    {
        if (Status != CommitmentStatus.Open)
            throw new DomainException("commitment_closed", $"{Label} {Number} is {Status.ToString().ToLowerInvariant()} and cannot change.");
        if (lines is not { Count: > 0 }) throw new DomainException("validation", "A commitment needs at least one line.");
        if (lines.Count > MaxLines) throw new DomainException("validation", $"A commitment can have at most {MaxLines} lines.");
        if (lines.Any(l => l.Amount <= 0)) throw new DomainException("validation", "Each line's amount must be above zero.");
        if (exchangeRate <= 0) throw new DomainException("validation", "The exchange rate must be above zero.");
        Date = date;
        ExchangeRate = exchangeRate;
        Description = Guard.Optional(description, "Description", 500);
        Lines = lines.Select(l => l with { Description = Guard.Required(l.Description, "Line description", 300) }).ToList();
        Total = Lines.Sum(l => l.Amount);
        Revision++;
        UpdatedAt = now;
    }

    public void Close(CommitmentStatus status, string? reason, DateTimeOffset now)
    {
        if (status == CommitmentStatus.Open) throw new DomainException("validation", "Close or cancel; a commitment cannot be set back to open.");
        if (Status != CommitmentStatus.Open)
            throw new DomainException("commitment_closed", $"{Label} {Number} is already {Status.ToString().ToLowerInvariant()}.");
        Status = status;
        StatusReason = Guard.Optional(reason, "Reason", 500);
        UpdatedAt = now;
    }

    public string Label => Kind == CommitmentKind.SalesOrder ? "Quotation" : "Purchase order";
}

/// <summary>
/// Part of a commitment used up by an invoice or bill (a trade document) or a goods received note (a journal). Amounts are in
/// the commitment's currency, net of tax. If the document is later voided or the journal reversed, the amount counts again.
/// </summary>
public sealed class CommitmentConsumption : ITenantOwned
{
    private CommitmentConsumption() { }

    public CommitmentConsumption(Commitment commitment, DateOnly date, decimal amount, Guid? tradeDocumentId, Guid? journalId, DateTimeOffset now)
    {
        if (amount <= 0) throw new DomainException("validation", "The amount used must be above zero.");
        if (tradeDocumentId is null == journalId is null) throw new ArgumentException("Give a trade document or a journal.");
        Id = Guid.NewGuid();
        CompanyId = commitment.CompanyId;
        CommitmentId = commitment.Id;
        Date = date;
        Amount = amount;
        TradeDocumentId = tradeDocumentId;
        JournalId = journalId;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid CommitmentId { get; private set; }
    public DateOnly Date { get; private set; }
    public decimal Amount { get; private set; }
    public Guid? TradeDocumentId { get; private set; }
    public Guid? JournalId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}
