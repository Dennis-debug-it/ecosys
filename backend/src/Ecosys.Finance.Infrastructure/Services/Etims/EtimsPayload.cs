using System.Globalization;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;

namespace Ecosys.Finance.Infrastructure.Services.Etims;

/// <summary>Builds the eTIMS request for a posted sales invoice or credit note.</summary>
public static class EtimsPayload
{
    /// <summary>eTIMS tax type for lines without VAT (outside the scope of VAT).</summary>
    public const string NonVat = "D";

    public static EtimsSaleRequest Build(Company company, EtimsSettings settings, Party customer, TradeDocument document,
        TradeDocument? original, IReadOnlyDictionary<Guid, TaxCode> taxCodes, long invoiceNumber, int decimals, DateTimeOffset now)
    {
        var tin = company.TaxPin ?? throw new DomainException("validation", "Set the company's KRA PIN before using eTIMS.");
        var items = document.Lines.OrderBy(l => l.LineNumber).Select(l =>
        {
            var supply = Money.Round(l.Quantity * l.UnitPrice, decimals);
            var tax = l.TaxCodeId is { } id ? taxCodes[id] : null;
            return new EtimsItem(l.LineNumber, l.Description, l.Quantity, l.UnitPrice, supply, l.DiscountPercent, supply - l.NetAmount,
                tax?.EtimsTaxType ?? NonVat, l.NetAmount, l.TaxAmount, l.NetAmount + l.TaxAmount);
        }).ToList();

        var totals = document.Lines
            .GroupBy(l => l.TaxCodeId is { } id ? (taxCodes[id].EtimsTaxType ?? NonVat, taxCodes[id].RateOn(document.Date)) : (NonVat, 0m))
            .Select(g => new EtimsTaxTotal(g.Key.Item1, g.Key.Item2, g.Sum(l => l.NetAmount), g.Sum(l => l.TaxAmount)))
            .OrderBy(t => t.TaxType, StringComparer.Ordinal)
            .ToList();

        return new EtimsSaleRequest(
            tin,
            settings.BranchId,
            settings.DeviceSerial ?? throw new DomainException("validation", "Set the eTIMS device serial number."),
            invoiceNumber,
            original?.EtimsInvoiceNumber,
            document.Number!,
            // A debit note is a further sale referencing the original invoice; a credit note is a refund (R).
            document.Kind == TradeDocumentKind.CreditNote ? "R" : "S",
            customer.TaxPin,
            customer.Name,
            document.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            now.ToOffset(TimeSpan.FromHours(3)).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture),
            document.CurrencyCode,
            document.ExchangeRate,
            items,
            totals,
            document.NetAmount,
            document.TaxAmount,
            document.Total);
    }
}
