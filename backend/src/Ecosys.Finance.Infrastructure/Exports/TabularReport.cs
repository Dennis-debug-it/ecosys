namespace Ecosys.Finance.Infrastructure.Exports;

public enum ColumnKind { Text, Money, Number, Date }

/// <summary>A report column. Width is relative to the other columns; 0 lets the renderer decide.</summary>
public sealed record ReportColumn(string Header, ColumnKind Kind = ColumnKind.Text, double Width = 0);

public enum RowStyle { Normal, Heading, Subtotal, Total }

public sealed record ReportRow(IReadOnlyList<object?> Cells, RowStyle Style = RowStyle.Normal, int Indent = 0)
{
    public static ReportRow Heading(string title, int columns) =>
        new([title, .. Enumerable.Repeat<object?>(null, columns - 1)], RowStyle.Heading);
}

/// <summary>
/// One shape for every exported report, so PDF and Excel come from the same rows. Money cells hold decimals; the Excel
/// file keeps them as numbers so they can be totalled and filtered.
/// </summary>
public sealed record TabularReport(
    string Slug,
    string Title,
    string CompanyName,
    string Period,
    string Currency,
    IReadOnlyList<ReportColumn> Columns,
    IReadOnlyList<ReportRow> Rows,
    bool Landscape = false,
    IReadOnlyList<string>? Notes = null)
{
    public string FileName(string extension) => $"{Slug}.{extension}";
}

public static class ExportFormats
{
    public const string Pdf = "pdf";
    public const string Excel = "xlsx";
    public const string PdfContentType = "application/pdf";
    public const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static string ContentType(string format) => format == Pdf ? PdfContentType : ExcelContentType;
}
