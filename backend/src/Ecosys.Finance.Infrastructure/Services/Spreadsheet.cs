using System.Globalization;
using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Infrastructure.Services;

/// <summary>
/// Uploads may be CSV or an Excel workbook (.xlsx). A workbook's first visible sheet is turned into CSV text, so every
/// import reads one format and reports errors by the row number the user sees in Excel.
/// </summary>
public static class Spreadsheet
{
    /// <summary>Uncompressed size a workbook may expand to. Stops a small file that unpacks to gigabytes.</summary>
    public const long MaxExpandedBytes = 100L * 1024 * 1024;

    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] OleSignature = [0xD0, 0xCF, 0x11, 0xE0];

    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Reads an uploaded CSV or .xlsx file as CSV text. Older .xls files are refused with a way forward.</summary>
    public static async Task<string> ReadTextAsync(Stream upload, string? fileName, int maxRows, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await upload.CopyToAsync(buffer, ct);
        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        if (bytes.StartsWith(OleSignature))
            throw new DomainException("validation", "This is an older Excel file (.xls). Save it as an Excel workbook (.xlsx) or as CSV, then upload it again.");
        if (!bytes.StartsWith(ZipSignature))
        {
            if (fileName is not null && fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                throw new DomainException("validation", "The file is named .xlsx but is not an Excel workbook.");
            buffer.Position = 0;
            using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return await reader.ReadToEndAsync(ct);
        }
        buffer.Position = 0;
        return ToCsv(buffer, maxRows);
    }

    /// <summary>The first visible sheet as CSV. Dates become yyyy-MM-dd, numbers keep their full value, formulas give their saved result.</summary>
    public static string ToCsv(Stream workbookStream, int maxRows)
    {
        EnsureExpandsSafely(workbookStream);
        workbookStream.Position = 0;
        XLWorkbook workbook;
        try
        {
            workbook = new XLWorkbook(workbookStream);
        }
        catch (Exception ex) when (ex is not DomainException)
        {
            throw new DomainException("validation", "The Excel file could not be read. Open it in Excel, save it as .xlsx and try again, or upload it as CSV.");
        }

        using (workbook)
        {
            var sheet = workbook.Worksheets.FirstOrDefault(w => w.Visibility == XLWorksheetVisibility.Visible)
                ?? throw new DomainException("validation", "The workbook has no visible sheet.");
            var used = sheet.RangeUsed(XLCellsUsedOptions.Contents);
            if (used is null) return "";

            // Rows and columns start at A1, so row numbers match what the user sees; leading blank rows stay blank.
            var lastRow = used.LastRow().RowNumber();
            var lastColumn = used.LastColumn().ColumnNumber();
            if (lastRow > maxRows + 1)
                throw new DomainException("validation", $"A file can have at most {maxRows} rows. Split it into several files.");

            var csv = new StringBuilder();
            for (var r = 1; r <= lastRow; r++)
            {
                for (var c = 1; c <= lastColumn; c++)
                {
                    if (c > 1) csv.Append(',');
                    csv.Append(Quote(Text(sheet.Cell(r, c))));
                }
                csv.Append("\r\n");
            }
            return csv.ToString();
        }
    }

    /// <summary>A one-sheet workbook with the headings in bold. Columns holding codes, PINs and phone numbers are text, so leading zeros survive.</summary>
    public static byte[] Template(string sheetName, IReadOnlyList<string> headings)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(sheetName);
        for (var i = 0; i < headings.Count; i++)
        {
            var cell = sheet.Cell(1, i + 1);
            cell.Value = headings[i];
            cell.Style.Font.Bold = true;
            if (IsTextColumn(headings[i])) sheet.Column(i + 1).Style.NumberFormat.Format = "@";
        }
        sheet.SheetView.FreezeRows(1);
        sheet.Columns(1, headings.Count).Width = 18;
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private static bool IsTextColumn(string heading) =>
        new[] { "code", "pin", "phone", "number", "reference", "currency", "email", "project", "department", "cost_centre" }
            .Any(heading.Contains);

    /// <summary>
    /// A formula gives the result Excel saved with it. Files written by other tools may hold no result; then the formula is
    /// worked out here, and if that is not possible the file is refused, naming the cell, rather than read as blank.
    /// </summary>
    private static XLCellValue Value(IXLCell cell)
    {
        if (!cell.HasFormula) return cell.Value;
        if (!cell.CachedValue.IsBlank) return cell.CachedValue;
        try
        {
            return cell.Value;
        }
        catch (Exception)
        {
            throw new DomainException("validation",
                $"Cell {cell.Address.ToStringRelative()} has a formula with no saved result. Open the file in Excel, save it, and upload it again.");
        }
    }

    private static string Text(IXLCell cell)
    {
        var value = Value(cell);
        return value.Type switch
        {
            XLDataType.Blank => "",
            XLDataType.Text => value.GetText(),
            XLDataType.Boolean => value.GetBoolean() ? "true" : "false",
            XLDataType.Number => Number(value.GetNumber()),
            XLDataType.DateTime => value.GetDateTime() is var d && d.TimeOfDay == TimeSpan.Zero
                ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            XLDataType.TimeSpan => value.GetTimeSpan().ToString("c", CultureInfo.InvariantCulture),
            // An error such as #DIV/0! is passed on as text, so the import names the cell.
            XLDataType.Error => value.GetError() switch
            {
                XLError.DivisionByZero => "#DIV/0!",
                XLError.NoValueAvailable => "#N/A",
                XLError.IncompatibleValue => "#VALUE!",
                XLError.CellReference => "#REF!",
                XLError.NameNotRecognized => "#NAME?",
                XLError.NumberInvalid => "#NUM!",
                _ => "#NULL!",
            },
            _ => value.ToString(CultureInfo.InvariantCulture),
        };
    }

    /// <summary>Doubles hold 15 significant digits; money in a sheet never needs more, and this drops binary noise such as 0.1 + 0.2.</summary>
    private static string Number(double n) =>
        Math.Abs(n) < 1e15 ? Math.Round((decimal)n, 10).ToString("0.##########", CultureInfo.InvariantCulture) : n.ToString("R", CultureInfo.InvariantCulture);

    private static string Quote(string field) =>
        field.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;

    private static void EnsureExpandsSafely(Stream stream)
    {
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                total += entry.Length;
                if (total > MaxExpandedBytes)
                    throw new DomainException("validation", "The Excel file expands to more than 100 MB. Split it or upload it as CSV.");
            }
        }
        catch (InvalidDataException)
        {
            throw new DomainException("validation", "The Excel file is damaged. Save it again as .xlsx, or upload it as CSV.");
        }
    }
}
