using System.Globalization;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;

namespace Ecosys.Finance.Infrastructure.Exports;

/// <summary>Shared MigraDoc styles and helpers for every PDF the module produces.</summary>
public static class Pdf
{
    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-KE");
    public static readonly Color Ink = new(0x1f, 0x29, 0x37);
    public static readonly Color Muted = new(0x6b, 0x72, 0x80);
    public static readonly Color Rule = new(0xd1, 0xd5, 0xdb);
    public static readonly Color Shade = new(0xf3, 0xf4, 0xf6);

    public static Document NewDocument(string title, string author, bool landscape = false)
    {
        EmbeddedFontResolver.Install();
        var document = new Document();
        document.Info.Title = title;
        document.Info.Author = author;
        document.Info.Subject = "Ecosys Finance";

        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = EmbeddedFontResolver.Family;
        normal.Font.Size = 8.5;
        normal.Font.Color = Ink;

        var section = document.AddSection();
        var setup = section.PageSetup;
        setup.PageFormat = PageFormat.A4;
        setup.Orientation = landscape ? Orientation.Landscape : Orientation.Portrait;
        setup.TopMargin = Unit.FromCentimeter(1.6);
        setup.BottomMargin = Unit.FromCentimeter(1.6);
        setup.LeftMargin = Unit.FromCentimeter(1.5);
        setup.RightMargin = Unit.FromCentimeter(1.5);

        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Font.Size = 7;
        footer.Format.Font.Color = Muted;
        footer.Format.AddTabStop(Unit.FromCentimeter(landscape ? 26.7 : 18), TabAlignment.Right);
        footer.AddText(title);
        footer.AddTab();
        footer.AddText("Page ");
        footer.AddPageField();
        footer.AddText(" of ");
        footer.AddNumPagesField();
        return document;
    }

    public static double ContentWidthCm(Document document) =>
        document.LastSection.PageSetup.Orientation == Orientation.Landscape ? 26.7 : 18.0;

    public static byte[] Render(Document document)
    {
        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, false);
        return stream.ToArray();
    }

    /// <summary>Accounting format: thousands separators, negatives in brackets, zero as a dash.</summary>
    public static string Money(decimal value) => value switch
    {
        0m => "-",
        < 0m => "(" + (-value).ToString("#,##0.00", Culture) + ")",
        _ => value.ToString("#,##0.00", Culture),
    };

    public static string Date(DateOnly date) => date.ToString("dd MMM yyyy", Culture);

    public static string Format(object? value, ColumnKind kind) => value switch
    {
        null => "",
        decimal d when kind == ColumnKind.Money => Money(d),
        decimal d => d.ToString("#,##0.####", Culture),
        int i => i.ToString(Culture),
        DateOnly d => Date(d),
        _ => value.ToString() ?? "",
    };
}

/// <summary>Renders a <see cref="TabularReport"/> as an A4 PDF.</summary>
public static class PdfReportRenderer
{
    public static byte[] Render(TabularReport report)
    {
        var document = Pdf.NewDocument($"{report.Title}, {report.CompanyName}", report.CompanyName, report.Landscape);
        var section = document.LastSection;

        var company = section.AddParagraph(report.CompanyName);
        company.Format.Font.Size = 13;
        company.Format.Font.Bold = true;
        var title = section.AddParagraph(report.Title);
        title.Format.Font.Size = 11;
        var period = section.AddParagraph($"{report.Period} · {report.Currency}");
        period.Format.Font.Color = Pdf.Muted;
        period.Format.SpaceAfter = Unit.FromPoint(10);

        var table = section.AddTable();
        table.Borders.Width = 0;
        table.TopPadding = Unit.FromPoint(2);
        table.BottomPadding = Unit.FromPoint(2);
        var widths = Widths(report.Columns, Pdf.ContentWidthCm(document));
        for (var i = 0; i < report.Columns.Count; i++)
        {
            var column = table.AddColumn(Unit.FromCentimeter(widths[i]));
            column.Format.Alignment = report.Columns[i].Kind is ColumnKind.Money or ColumnKind.Number
                ? ParagraphAlignment.Right : ParagraphAlignment.Left;
        }

        var header = table.AddRow();
        header.HeadingFormat = true;
        header.Format.Font.Bold = true;
        header.Shading.Color = Pdf.Shade;
        header.Borders.Bottom.Width = 0.75;
        header.Borders.Bottom.Color = Pdf.Ink;
        for (var i = 0; i < report.Columns.Count; i++) header.Cells[i].AddParagraph(report.Columns[i].Header);

        foreach (var row in report.Rows)
        {
            var r = table.AddRow();
            switch (row.Style)
            {
                case RowStyle.Heading:
                    r.Format.Font.Bold = true;
                    r.TopPadding = Unit.FromPoint(6);
                    r.Cells[0].MergeRight = report.Columns.Count - 1;
                    break;
                case RowStyle.Subtotal:
                    r.Format.Font.Bold = true;
                    r.Borders.Top.Width = 0.5;
                    r.Borders.Top.Color = Pdf.Rule;
                    break;
                case RowStyle.Total:
                    r.Format.Font.Bold = true;
                    r.Borders.Top.Width = 0.75;
                    r.Borders.Bottom.Width = 1.5;
                    r.Borders.Top.Color = Pdf.Ink;
                    r.Borders.Bottom.Color = Pdf.Ink;
                    break;
            }
            for (var i = 0; i < report.Columns.Count && i < row.Cells.Count; i++)
            {
                if (row.Style == RowStyle.Heading && i > 0) break;
                var p = r.Cells[i].AddParagraph(Pdf.Format(row.Cells[i], report.Columns[i].Kind));
                if (i == 0 && row.Indent > 0) p.Format.LeftIndent = Unit.FromPoint(10 * row.Indent);
            }
        }

        foreach (var note in report.Notes ?? [])
        {
            var p = section.AddParagraph(note);
            p.Format.SpaceBefore = Unit.FromPoint(8);
            p.Format.Font.Color = Pdf.Muted;
        }
        return Pdf.Render(document);
    }

    private static double[] Widths(IReadOnlyList<ReportColumn> columns, double total)
    {
        var weights = columns.Select(c => c.Width > 0 ? c.Width : c.Kind switch
        {
            ColumnKind.Money => 2.6,
            ColumnKind.Number => 1.6,
            ColumnKind.Date => 2.2,
            _ => 4.0,
        }).ToArray();
        var sum = weights.Sum();
        return weights.Select(w => total * w / sum).ToArray();
    }
}
