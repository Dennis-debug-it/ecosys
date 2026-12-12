using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Tax;

/// <summary>
/// KRA eTIMS settings for a company: the branch and device registered with KRA, and the invoice counter
/// eTIMS requires (one gap-free integer sequence per device, separate from the document numbers).
/// </summary>
public sealed class EtimsSettings : ITenantOwned
{
    private EtimsSettings() { }

    public static EtimsSettings Create(Guid companyId) => new() { Id = Guid.NewGuid(), CompanyId = companyId, BranchId = "00", NextInvoiceNumber = 1 };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public bool Enabled { get; private set; }

    /// <summary>KRA branch id (bhfId); "00" is the head office.</summary>
    public string BranchId { get; private set; } = null!;

    /// <summary>The OSCU or VSCU device serial number issued at registration.</summary>
    public string? DeviceSerial { get; private set; }

    public long NextInvoiceNumber { get; private set; }

    public void Configure(bool enabled, string branchId, string? deviceSerial)
    {
        var branch = Guard.Required(branchId, "Branch id", 10);
        var serial = Guard.Optional(deviceSerial, "Device serial", 50);
        if (enabled && serial is null)
            throw new DomainException("validation", "Give the eTIMS device serial number before enabling eTIMS.");
        Enabled = enabled;
        BranchId = branch;
        DeviceSerial = serial;
    }
}

public enum EtimsStatus
{
    /// <summary>eTIMS was not enabled when the document was posted, or the document is not a sale.</summary>
    NotRequired,

    /// <summary>Queued for KRA; not final until signed.</summary>
    Pending,

    Signed,

    /// <summary>KRA refused the invoice. Correct it with a credit note or contact support; it is not retried.</summary>
    Rejected,

    /// <summary>Voided before it was ever sent.</summary>
    Cancelled,
}

/// <summary>
/// The outbox row for one sales invoice or credit note. The request is fixed when the document is posted and
/// sent unchanged on every attempt, with the same eTIMS invoice number, so KRA can never record it twice.
/// </summary>
public sealed class EtimsSubmission : ITenantOwned
{
    public const int AlertAfterAttempts = 5;
    private static readonly TimeSpan MaxDelay = TimeSpan.FromHours(6);

    private EtimsSubmission() { }

    public static EtimsSubmission Queue(Guid companyId, Guid documentId, long invoiceNumber, string requestPayload, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        DocumentId = documentId,
        InvoiceNumber = invoiceNumber,
        RequestPayload = requestPayload,
        Status = EtimsStatus.Pending,
        CreatedAt = now,
        NextAttemptAt = now,
    };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid DocumentId { get; private set; }
    public long InvoiceNumber { get; private set; }
    public EtimsStatus Status { get; private set; }
    public string RequestPayload { get; private set; } = null!;
    public string? ResponsePayload { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public string? ReceiptNumber { get; private set; }
    public string? Signature { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public uint Version { get; private set; }

    /// <summary>Still failing after several attempts: someone should look.</summary>
    public bool NeedsAttention => Status == EtimsStatus.Rejected || (Status == EtimsStatus.Pending && Attempts >= AlertAfterAttempts);

    public void RecordSigned(string receiptNumber, string signature, string? response, DateTimeOffset now)
    {
        EnsurePending();
        Attempts++;
        Status = EtimsStatus.Signed;
        ReceiptNumber = Guard.Required(receiptNumber, "Receipt number", 100);
        Signature = Guard.Required(signature, "Signature", 500);
        ResponsePayload = response;
        LastError = null;
        CompletedAt = now;
    }

    public void RecordRejected(string reason, string? response, DateTimeOffset now)
    {
        EnsurePending();
        Attempts++;
        Status = EtimsStatus.Rejected;
        LastError = Truncate(reason);
        ResponsePayload = response;
        CompletedAt = now;
    }

    /// <summary>
    /// For data subject erasure after the retention period: drops the buyer details sent to KRA, keeping the receipt number and
    /// signature that prove the invoice was fiscalised. A submission still in flight is never redacted.
    /// </summary>
    public void Redact()
    {
        if (Status == EtimsStatus.Pending) return;
        RequestPayload = "{}";
        ResponsePayload = null;
    }

    /// <summary>A transient failure: retry with exponential backoff (1, 2, 4 … minutes, at most 6 hours).</summary>
    public void RecordFailure(string error, DateTimeOffset now)
    {
        EnsurePending();
        Attempts++;
        LastError = Truncate(error);
        var delay = TimeSpan.FromMinutes(Math.Pow(2, Math.Min(Attempts - 1, 10)));
        NextAttemptAt = now + (delay < MaxDelay ? delay : MaxDelay);
    }

    /// <summary>Waits without counting an attempt, for example until the original invoice of a credit note is signed.</summary>
    public void Defer(TimeSpan delay, DateTimeOffset now) => NextAttemptAt = now + delay;

    public void RetryNow(DateTimeOffset now)
    {
        EnsurePending();
        NextAttemptAt = now;
    }

    /// <summary>A document voided before it was ever sent leaves nothing at KRA.</summary>
    public void Cancel(DateTimeOffset now)
    {
        if (Status != EtimsStatus.Pending || Attempts > 0)
            throw new DomainException("etims_sent", "This document has been sent to eTIMS. Issue a credit note instead of voiding it.");
        Status = EtimsStatus.Cancelled;
        CompletedAt = now;
    }

    private void EnsurePending()
    {
        if (Status != EtimsStatus.Pending)
            throw new ConflictException("etims_status", $"eTIMS submission {InvoiceNumber} is {Status}.");
    }

    private static string Truncate(string text) => text.Length <= 1000 ? text : text[..1000];
}
