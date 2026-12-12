using System.Security.Cryptography;
using System.Text;
using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Banking;

/// <summary>
/// Where Safaricom sends C2B confirmations for one Paybill or Till. The callback URL carries a random
/// secret; only its hash is stored. This table has no tenant policy, because a callback arrives without a
/// tenant: it is how the tenant is found. It holds no financial data.
/// </summary>
public sealed class MpesaEndpoint
{
    private MpesaEndpoint() { }

    /// <summary>Creates the endpoint and returns the secret, which is shown once.</summary>
    public static (MpesaEndpoint Endpoint, string Secret) Create(Guid tenantId, BankAccount account, string shortCode, DateTimeOffset now)
    {
        if (account.Kind != BankAccountKind.MobileMoney)
            throw new DomainException("validation", $"Bank account {account.Code} is not a mobile money account.");
        var code = Guard.Required(shortCode, "Short code", 20);
        if (!code.All(char.IsAsciiDigit))
            throw new DomainException("validation", "A Paybill or Till number has digits only.");

        var secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        return (new MpesaEndpoint
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CompanyId = account.CompanyId,
            BankAccountId = account.Id,
            ShortCode = code,
            SecretHash = HashSecret(secret),
            IsActive = true,
            CreatedAt = now,
        }, secret);
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid BankAccountId { get; private set; }
    public string ShortCode { get; private set; } = null!;
    public string SecretHash { get; private set; } = null!;
    public bool IsActive { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public void Deactivate() => IsActive = false;

    public static string HashSecret(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
}

public enum MpesaStatus
{
    /// <summary>Stored, not yet posted. The background processor retries it.</summary>
    Received,

    /// <summary>Matched to a customer and posted as a receipt.</summary>
    Receipted,

    /// <summary>No customer matched: posted to the suspense account and waiting in the review queue.</summary>
    Suspense,

    /// <summary>Taken out of suspense and receipted to a customer by a user.</summary>
    Assigned,
}

/// <summary>An M-Pesa C2B payment, stored exactly once per M-Pesa transaction id.</summary>
public sealed class MpesaTransaction : ITenantOwned
{
    private MpesaTransaction() { }

    public static MpesaTransaction Receive(MpesaEndpoint endpoint, string transId, string? transType, DateTimeOffset transTime, decimal amount,
        string? billRef, string? msisdn, string? payerName, string rawPayload, DateTimeOffset now)
    {
        if (amount <= 0) throw new DomainException("validation", "An M-Pesa amount must be greater than zero.");
        return new MpesaTransaction
        {
            Id = Guid.NewGuid(),
            TenantId = endpoint.TenantId,
            CompanyId = endpoint.CompanyId,
            BankAccountId = endpoint.BankAccountId,
            ShortCode = endpoint.ShortCode,
            TransId = Guard.Required(transId, "TransID", 30).ToUpperInvariant(),
            TransType = Guard.Optional(transType, "Transaction type", 30),
            TransTime = transTime.ToUniversalTime(),
            Amount = amount,
            BillRefNumber = Guard.Optional(billRef?.Trim(), "Account number", 100),
            Msisdn = Guard.Optional(msisdn, "MSISDN", 64),
            PayerName = Guard.Optional(payerName, "Payer name", 200),
            RawPayload = rawPayload,
            Status = MpesaStatus.Received,
            ReceivedAt = now,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid BankAccountId { get; private set; }
    public string ShortCode { get; private set; } = null!;
    public string TransId { get; private set; } = null!;
    public string? TransType { get; private set; }
    public DateTimeOffset TransTime { get; private set; }

    /// <summary>The transaction date in Kenya (EAT), used as the posting date.</summary>
    public DateOnly Date => DateOnly.FromDateTime(TransTime.ToOffset(TimeSpan.FromHours(3)).DateTime);

    public decimal Amount { get; private set; }

    /// <summary>The account number the payer typed: an invoice number or customer code.</summary>
    public string? BillRefNumber { get; private set; }

    /// <summary>Personal data under the Data Protection Act; Safaricom may send it masked or hashed.</summary>
    public string? Msisdn { get; private set; }

    public string? PayerName { get; private set; }
    public string RawPayload { get; private set; } = null!;
    public MpesaStatus Status { get; private set; }
    public Guid? CustomerId { get; private set; }
    public Guid? SettlementId { get; private set; }
    public Guid? SuspenseJournalId { get; private set; }
    public int Attempts { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset ReceivedAt { get; private set; }
    public DateTimeOffset? ProcessedAt { get; private set; }
    public string? AssignedBy { get; private set; }
    public uint Version { get; private set; }

    public void MarkReceipted(Guid customerId, Guid settlementId, DateTimeOffset now)
    {
        EnsureStatus(MpesaStatus.Received);
        Status = MpesaStatus.Receipted;
        CustomerId = customerId;
        SettlementId = settlementId;
        ProcessedAt = now;
        LastError = null;
    }

    public void MarkSuspense(Guid journalId, DateTimeOffset now)
    {
        EnsureStatus(MpesaStatus.Received);
        Status = MpesaStatus.Suspense;
        SuspenseJournalId = journalId;
        ProcessedAt = now;
        LastError = null;
    }

    public void MarkAssigned(Guid customerId, Guid settlementId, string userId, DateTimeOffset now)
    {
        EnsureStatus(MpesaStatus.Suspense);
        Status = MpesaStatus.Assigned;
        CustomerId = customerId;
        SettlementId = settlementId;
        AssignedBy = userId;
        ProcessedAt = now;
    }

    /// <summary>For data subject erasure: keeps the amount, reference and accounting, drops the payer's name and number.</summary>
    public void Redact()
    {
        Msisdn = null;
        PayerName = null;
        RawPayload = "{}";
    }

    public void RecordFailure(string error)
    {
        Attempts++;
        LastError = error.Length <= 1000 ? error : error[..1000];
    }

    private void EnsureStatus(MpesaStatus expected)
    {
        if (Status != expected)
            throw new ConflictException("mpesa_status", $"M-Pesa transaction {TransId} is {Status}, not {expected}.");
    }
}
