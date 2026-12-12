using ClosedXML.Excel;

namespace Ecosys.Finance.Infrastructure.Exports;

/// <summary>Renders a <see cref="TabularReport"/> as an Excel workbook, keeping amounts and dates as typed values.</summary>
public static class ExcelReportRenderer
{
    public const string MoneyFormat = "#,##0.00;(#,##0.00);\"-\"";

    public static byte[] Render(TabularReport report)
    {
        using var workbook = new XLWorkbook();
        workbook.Properties.Title = report.Title;
        workbook.Properties.Author = report.CompanyName;
        var name = new string(report.Title.Where(c => !"[]:*?/\\".Contains(c)).ToArray());
        var sheet = workbook.Worksheets.Add(name.Length > 31 ? name[..31] : name);

        sheet.Cell(1, 1).Value = report.CompanyName;
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 13;
        sheet.Cell(2, 1).Value = report.Title;
        sheet.Cell(3, 1).Value = $"{report.Period} · {report.Currency}";
        sheet.Cell(3, 1).Style.Font.FontColor = XLColor.Gray;

        const int headerRow = 5;
        for (var i = 0; i < report.Columns.Count; i++)
        {
            var cell = sheet.Cell(headerRow, i + 1);
            cell.Value = report.Columns[i].Header;
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#F3F4F6");
            cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
            if (report.Columns[i].Kind is ColumnKind.Money or ColumnKind.Number)
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        }

        var rowNumber = headerRow;
        foreach (var row in report.Rows)
        {
            rowNumber++;
            for (var i = 0; i < report.Columns.Count && i < row.Cells.Count; i++)
            {
                var cell = sheet.Cell(rowNumber, i + 1);
                switch (row.Cells[i])
                {
                    case null: break;
                    case decimal d:
                        cell.Value = d;
                        cell.Style.NumberFormat.Format = report.Columns[i].Kind == ColumnKind.Money ? MoneyFormat : "#,##0.####";
                        break;
                    case int n: cell.Value = n; break;
                    case DateOnly date:
                        cell.Value = date.ToDateTime(TimeOnly.MinValue);
                        cell.Style.DateFormat.Format = "dd/mm/yyyy";
                        break;
                    case var other:
                        // Text is written as text, so a leading "=" is never read as a formula.
                        cell.SetValue(other.ToString());
                        break;
                }
            }
            var range = sheet.Range(rowNumber, 1, rowNumber, report.Columns.Count);
            if (row.Indent > 0) sheet.Cell(rowNumber, 1).Style.Alignment.Indent = row.Indent;
            switch (row.Style)
            {
                case RowStyle.Heading:
                    range.Style.Font.Bold = true;
                    break;
                case RowStyle.Subtotal:
                    range.Style.Font.Bold = true;
                    range.Style.Border.TopBorder = XLBorderStyleValues.Thin;
                    break;
                case RowStyle.Total:
                    range.Style.Font.Bold = true;
                    range.Style.Border.TopBorder = XLBorderStyleValues.Thin;
                    range.Style.Border.BottomBorder = XLBorderStyleValues.Double;
                    break;
            }
        }

        foreach (var note in report.Notes ?? [])
        {
            rowNumber += 2;
            sheet.Cell(rowNumber, 1).Value = note;
            sheet.Cell(rowNumber, 1).Style.Font.FontColor = XLColor.Gray;
        }

        sheet.SheetView.FreezeRows(headerRow);
        sheet.Columns(1, report.Columns.Count).AdjustToContents(headerRow, rowNumber, 10, 60);
        if (report.Rows.Count > 0)
            sheet.Range(headerRow, 1, headerRow + report.Rows.Count, report.Columns.Count).SetAutoFilter();
        sheet.PageSetup.PageOrientation = report.Landscape ? XLPageOrientation.Landscape : XLPageOrientation.Portrait;
        sheet.PageSetup.FitToPages(1, 0);
        sheet.PageSetup.SetRowsToRepeatAtTop(headerRow, headerRow);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }
}
