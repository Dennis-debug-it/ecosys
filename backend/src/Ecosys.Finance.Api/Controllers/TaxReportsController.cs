using System.Globalization;
using System.Text;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Reporting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ecosys.Finance.Api.Controllers;

public sealed record CertificateRequest(string CertificateNumber);

/// <summary>VAT return, the iTax VAT3 schedules and the withholding certificate register.</summary>
[ApiController]
[Route("api/v1/companies/{companyId:guid}/tax")]
public sealed class TaxReportsController(TaxReports reports, TaxFiling filing) : ControllerBase
{
    /// <summary>Each tax account's movement against what the VAT return and withholding register declare, with other postings listed.</summary>
    [HttpGet("reconciliation")]
    [Authorize(Permissions.LedgerView)]
    public Task<TaxReconciliation> Reconciliation(Guid companyId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        filing.ReconcileAsync(companyId, from, to, ct);

    /// <summary>The VAT3 schedules as a zip of CSV files laid out like the iTax template's sheets.</summary>
    [HttpGet("vat-return/itax")]
    [Authorize(Permissions.LedgerView)]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimits.Heavy)]
    public async Task<IActionResult> Itax(Guid companyId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        File(await filing.Vat3FilesAsync(companyId, from, to, ct), "application/zip", $"vat3-{from:yyyyMMdd}-{to:yyyyMMdd}.zip");

    [HttpGet("vat-return")]
    [Authorize(Permissions.LedgerView)]
    public Task<VatReturn> VatReturn(Guid companyId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        reports.VatReturnAsync(companyId, from, to, ct);

    /// <summary>Sales (receivables) or purchases (payables) schedule, as rows or as CSV for the iTax VAT3 return.</summary>
    [HttpGet("vat-return/{ledger}")]
    [Authorize(Permissions.LedgerView)]
    public async Task<IActionResult> Schedule(Guid companyId, TradeLedger ledger, [FromQuery] DateOnly from, [FromQuery] DateOnly to,
        [FromQuery] string? format, CancellationToken ct)
    {
        var rows = await reports.VatScheduleAsync(companyId, ledger, from, to, ct);
        if (!string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase)) return Ok(rows);

        var csv = new StringBuilder();
        var party = ledger == TradeLedger.Receivables ? "Purchaser" : "Supplier";
        csv.AppendLine($"PIN of {party},Name of {party},Invoice Number,Invoice Date,Type,Tax Code,Taxable Value,VAT Amount,Original Invoice Number,Original Invoice Date");
        foreach (var r in rows)
        {
            csv.AppendJoin(',', Csv(r.PartyPin), Csv(r.PartyName), Csv(r.Number), r.Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), Csv(r.Type),
                Csv(r.TaxCode), r.TaxableValue.ToString("0.00", CultureInfo.InvariantCulture), r.Vat.ToString("0.00", CultureInfo.InvariantCulture),
                Csv(r.OriginalNumber), r.OriginalDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "");
            csv.AppendLine();
        }
        var name = ledger == TradeLedger.Receivables ? "sales" : "purchases";
        return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv", $"vat3-{name}-{from:yyyyMMdd}-{to:yyyyMMdd}.csv");
    }

    [HttpGet("withholdings")]
    [Authorize(Permissions.LedgerView)]
    public Task<WithholdingRegister> Withholdings(Guid companyId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        reports.WithholdingRegisterAsync(companyId, from, to, ct);

    [HttpPut("withholdings/{withholdingId:guid}/certificate")]
    [Authorize(Permissions.TaxManage)]
    public Task<WithholdingRow> RecordCertificate(Guid companyId, Guid withholdingId, CertificateRequest request, CancellationToken ct) =>
        reports.RecordCertificateAsync(companyId, withholdingId, request.CertificateNumber, ct);

    /// <summary>Quotes a CSV field and neutralises leading characters spreadsheets would run as formulas.</summary>
    internal static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r') value = "'" + value;
        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : value;
    }
}
