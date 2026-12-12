using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ecosys.Finance.Infrastructure.Services.Etims;

public sealed record EtimsItem(int Seq, string Name, decimal Quantity, decimal UnitPrice, decimal SupplyAmount, decimal DiscountRate,
    decimal DiscountAmount, string TaxType, decimal TaxableAmount, decimal TaxAmount, decimal TotalAmount);

public sealed record EtimsTaxTotal(string TaxType, decimal RatePercent, decimal TaxableAmount, decimal TaxAmount);

/// <summary>
/// A sale or credit note ("R" receipt type) as sent to KRA. The fields follow the eTIMS OSCU sales
/// transaction; map them to the exact JSON of the current KRA specification in the real client.
/// </summary>
public sealed record EtimsSaleRequest(
    string Tin,
    string BranchId,
    string DeviceSerial,
    long InvoiceNumber,
    long? OriginalInvoiceNumber,
    string TraderInvoiceNumber,
    string ReceiptType,
    string? CustomerTin,
    string CustomerName,
    string SalesDate,
    string ConfirmDate,
    string CurrencyCode,
    decimal ExchangeRate,
    IReadOnlyList<EtimsItem> Items,
    IReadOnlyList<EtimsTaxTotal> TaxTotals,
    decimal TotalTaxableAmount,
    decimal TotalTaxAmount,
    decimal TotalAmount)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static EtimsSaleRequest FromJson(string json) => JsonSerializer.Deserialize<EtimsSaleRequest>(json, Json)!;
}

public enum EtimsOutcome
{
    /// <summary>KRA accepted and signed the invoice.</summary>
    Signed,

    /// <summary>KRA already has this invoice number: an earlier attempt reached it. Look the invoice up.</summary>
    Duplicate,

    /// <summary>KRA refused the content. Retrying the same request cannot succeed.</summary>
    Rejected,
}

public sealed record EtimsResult(EtimsOutcome Outcome, string? ReceiptNumber, string? Signature, string? Message, string? RawResponse);

/// <summary>
/// The KRA eTIMS connection. Network errors and KRA unavailability are thrown as exceptions and retried by
/// the outbox; content errors come back as <see cref="EtimsOutcome.Rejected"/>.
/// </summary>
public interface IEtimsClient
{
    Task<EtimsResult> SubmitSaleAsync(EtimsSaleRequest request, CancellationToken ct);

    /// <summary>Fetches the signature of an invoice KRA already holds.</summary>
    Task<EtimsResult> LookupSaleAsync(EtimsSaleRequest request, CancellationToken ct);
}

/// <summary>
/// Development stand-in until KRA sandbox credentials are available: signs every invoice with a
/// deterministic fake signature. Never use it in production; a real client replaces it by configuration.
/// </summary>
public sealed class StubEtimsClient : IEtimsClient
{
    public Task<EtimsResult> SubmitSaleAsync(EtimsSaleRequest request, CancellationToken ct) => Task.FromResult(Sign(request));

    public Task<EtimsResult> LookupSaleAsync(EtimsSaleRequest request, CancellationToken ct) => Task.FromResult(Sign(request));

    private static EtimsResult Sign(EtimsSaleRequest request)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{request.Tin}|{request.BranchId}|{request.InvoiceNumber}")));
        return new EtimsResult(EtimsOutcome.Signed, $"STUB-{request.DeviceSerial}-{request.InvoiceNumber}", hash[..32], "Signed by the development stub", null);
    }
}
