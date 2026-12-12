using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Messaging;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Messaging;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Exports;

/// <summary>
/// Customer-facing PDFs: tax invoices, credit notes and statements. A sales document signed by eTIMS carries its KRA
/// receipt number and signature; one not yet signed says so, so it is never mistaken for a final tax invoice.
/// </summary>
public sealed class DocumentPdfs(FinanceDbContext db, CompanyContext companies, TradeReports reports)
{
    public async Task<ExportFile> DocumentAsync(Guid companyId, Guid documentId, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var document = await db.TradeDocuments.AsNoTracking().Include(d => d.Lines)
            .SingleOrDefaultAsync(d => d.Id == documentId && d.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Document", documentId);
        var party = await db.Parties.AsNoTracking().SingleAsync(p => p.Id == document.PartyId, ct);
        var taxIds = document.Lines.Select(l => l.TaxCodeId).OfType<Guid>().Distinct().ToList();
        var taxCodes = await db.TaxCodes.AsNoTracking().Include(t => t.Rates).Where(t => taxIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        string? originalNumber = null;
        if (document.OriginalDocumentId is { } originalId)
            originalNumber = await db.TradeDocuments.Where(d => d.Id == originalId).Select(d => d.Number).SingleOrDefaultAsync(ct);

        var content = RenderDocument(company, party, document, taxCodes, originalNumber);
        return new ExportFile($"{FileStem(document)}.pdf", ExportFormats.PdfContentType, content);
    }

    public async Task<ExportFile> StatementAsync(Guid companyId, Guid customerId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var party = await db.Parties.AsNoTracking().SingleOrDefaultAsync(p => p.Id == customerId && p.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Customer", customerId);
        var statement = await reports.StatementAsync(companyId, party.Ledger, customerId, from, to, ct);
        return new ExportFile($"statement-{party.Code}-{to:yyyyMMdd}.pdf", ExportFormats.PdfContentType, RenderStatement(company, party, statement));
    }

    public static string FileStem(TradeDocument d) => d.Number ?? $"draft-{d.Id.ToString()[..8]}";

    private static string Title(TradeDocument d) => (d.Ledger, d.Kind) switch
    {
        (TradeLedger.Receivables, TradeDocumentKind.Invoice) => "TAX INVOICE",
        (TradeLedger.Receivables, TradeDocumentKind.CreditNote) => "CREDIT NOTE",
        (TradeLedger.Payables, TradeDocumentKind.Invoice) => "SUPPLIER BILL",
        (TradeLedger.Receivables, TradeDocumentKind.DebitNote) => "DEBIT NOTE",
        (TradeLedger.Payables, TradeDocumentKind.DebitNote) => "SUPPLIER DEBIT NOTE",
        _ => "SUPPLIER CREDIT NOTE",
    };

    internal static byte[] RenderDocument(Company company, Party party, TradeDocument d, IReadOnlyDictionary<Guid, TaxCode> taxCodes, string? originalNumber)
    {
        var title = Title(d);
        var document = Pdf.NewDocument($"{title} {d.Number}", company.Name);
        var section = document.LastSection;

        Letterhead(section, company, title);
        var status = d.Status switch
        {
            DocumentStatus.Voided => "VOID",
            DocumentStatus.Posted => null,
            _ => "DRAFT: NOT A TAX INVOICE",
        };
        if (status is not null)
        {
            var s = section.AddParagraph(status);
            s.Format.Font.Bold = true;
            s.Format.Font.Size = 12;
            s.Format.Font.Color = Colors.Firebrick;
            s.Format.SpaceAfter = Unit.FromPoint(6);
        }

        // Bill-to on the left, document details on the right.
        var head = section.AddTable();
        head.AddColumn(Unit.FromCentimeter(10));
        head.AddColumn(Unit.FromCentimeter(3.2));
        head.AddColumn(Unit.FromCentimeter(4.8));
        var lines = new List<(string, string)>
        {
            ("Number", d.Number ?? "Draft"),
            ("Date", Pdf.Date(d.Date)),
        };
        if (d.Kind.IsCharge()) lines.Add(("Due", Pdf.Date(d.DueDate)));
        if (originalNumber is not null) lines.Add(("Corrects", originalNumber));
        if (d.Reference is not null) lines.Add(("Reference", d.Reference));
        lines.Add(("Currency", d.CurrencyCode));
        var billTo = new List<string> { party.Name };
        if (party.Address is not null) billTo.AddRange(party.Address.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        if (party.TaxPin is not null) billTo.Add($"PIN: {party.TaxPin}");
        if (party.Email is not null) billTo.Add(party.Email);
        var rows = Math.Max(lines.Count, billTo.Count + 1);
        for (var i = 0; i < rows; i++)
        {
            var r = head.AddRow();
            if (i == 0)
            {
                var label = r.Cells[0].AddParagraph(d.Ledger == TradeLedger.Receivables ? "Bill to" : "Supplier");
                label.Format.Font.Color = Pdf.Muted;
            }
            else if (i - 1 < billTo.Count)
            {
                var p = r.Cells[0].AddParagraph(billTo[i - 1]);
                if (i == 1) p.Format.Font.Bold = true;
            }
            if (i < lines.Count)
            {
                r.Cells[1].AddParagraph(lines[i].Item1).Format.Font.Color = Pdf.Muted;
                r.Cells[2].AddParagraph(lines[i].Item2);
            }
        }
        if (d.Description is not null)
        {
            var p = section.AddParagraph(d.Description);
            p.Format.SpaceBefore = Unit.FromPoint(8);
        }

        // Lines.
        Spacer(section, 10);
        var t = section.AddTable();
        t.TopPadding = Unit.FromPoint(3);
        t.BottomPadding = Unit.FromPoint(3);
        double[] widths = [0.8, 7.0, 1.6, 2.4, 1.3, 1.9, 3.0];
        string[] headers = ["#", "Description", "Qty", "Unit price", "Disc %", "VAT", "Amount"];
        for (var i = 0; i < widths.Length; i++)
            t.AddColumn(Unit.FromCentimeter(widths[i])).Format.Alignment = i is 0 or 1 or 5 ? ParagraphAlignment.Left : ParagraphAlignment.Right;
        var header = t.AddRow();
        header.HeadingFormat = true;
        header.Format.Font.Bold = true;
        header.Shading.Color = Pdf.Shade;
        header.Borders.Bottom.Width = 0.75;
        for (var i = 0; i < headers.Length; i++) header.Cells[i].AddParagraph(headers[i]);
        foreach (var l in d.Lines.OrderBy(l => l.LineNumber))
        {
            var r = t.AddRow();
            r.Borders.Bottom.Width = 0.25;
            r.Borders.Bottom.Color = Pdf.Rule;
            r.Cells[0].AddParagraph(l.LineNumber.ToString(Pdf.Culture));
            r.Cells[1].AddParagraph(l.Description);
            r.Cells[2].AddParagraph(l.Quantity.ToString("#,##0.####", Pdf.Culture));
            r.Cells[3].AddParagraph(l.UnitPrice.ToString("#,##0.00##", Pdf.Culture));
            r.Cells[4].AddParagraph(l.DiscountPercent == 0 ? "" : l.DiscountPercent.ToString("0.##", Pdf.Culture));
            r.Cells[5].AddParagraph(l.TaxCodeId is { } id && taxCodes.TryGetValue(id, out var code) ? code.Code : "");
            r.Cells[6].AddParagraph(Pdf.Money(l.NetAmount));
        }

        // Totals, with a VAT analysis by tax code as KRA expects on a tax invoice.
        Spacer(section, 6);
        var totals = section.AddTable();
        totals.TopPadding = Unit.FromPoint(2);
        totals.BottomPadding = Unit.FromPoint(2);
        totals.AddColumn(Unit.FromCentimeter(8));
        totals.AddColumn(Unit.FromCentimeter(7)).Format.Alignment = ParagraphAlignment.Right;
        totals.AddColumn(Unit.FromCentimeter(3)).Format.Alignment = ParagraphAlignment.Right;
        void Total(string label, decimal amount, bool bold = false)
        {
            var r = totals.AddRow();
            r.Cells[1].AddParagraph(label);
            r.Cells[2].AddParagraph(Pdf.Money(amount));
            if (bold)
            {
                r.Format.Font.Bold = true;
                r.Cells[1].Borders.Top.Width = r.Cells[2].Borders.Top.Width = 0.75;
            }
        }
        Total("Subtotal", d.NetAmount);
        foreach (var g in d.Lines.Where(l => l.TaxCodeId is not null).GroupBy(l => l.TaxCodeId!.Value))
        {
            var code = taxCodes.GetValueOrDefault(g.Key);
            var rate = code?.RateOn(d.Date);
            Total($"{code?.Code ?? "VAT"}{(rate is { } x ? $" {x:0.##}%" : "")} on {Pdf.Money(g.Sum(l => l.NetAmount))}", g.Sum(l => l.TaxAmount));
        }
        Total($"Total {d.CurrencyCode}", d.Total, bold: true);
        if (d.Status == DocumentStatus.Posted && d.Kind.IsCharge() && d.AllocatedAmount != 0)
        {
            Total("Paid or credited", d.AllocatedAmount);
            Total("Balance due", d.Outstanding, bold: true);
        }

        if (d.Ledger == TradeLedger.Receivables) EtimsBlock(section, company, d);
        return Pdf.Render(document);
    }

    private static void Spacer(Section section, double points)
    {
        var p = section.AddParagraph();
        p.Format.Font.Size = 1;
        p.Format.SpaceBefore = Unit.FromPoint(points);
    }

    private static void Letterhead(Section section, Company company, string title)
    {
        var table = section.AddTable();
        table.AddColumn(Unit.FromCentimeter(11));
        table.AddColumn(Unit.FromCentimeter(7)).Format.Alignment = ParagraphAlignment.Right;
        var r = table.AddRow();
        var name = r.Cells[0].AddParagraph(company.Name);
        name.Format.Font.Size = 14;
        name.Format.Font.Bold = true;
        if (company.TaxPin is not null) r.Cells[0].AddParagraph($"PIN: {company.TaxPin}").Format.Font.Color = Pdf.Muted;
        var t = r.Cells[1].AddParagraph(title);
        t.Format.Font.Size = 14;
        t.Format.Font.Bold = true;
        r.Borders.Bottom.Width = 1;
        r.BottomPadding = Unit.FromPoint(6);
        section.AddParagraph().Format.SpaceAfter = Unit.FromPoint(4);
    }

    private static void EtimsBlock(Section section, Company company, TradeDocument d)
    {
        var p = section.AddParagraph();
        p.Format.SpaceBefore = Unit.FromPoint(14);
        p.Format.Font.Size = 7.5;
        p.Format.Borders.Top.Width = 0.5;
        p.Format.Borders.Top.Color = Pdf.Rule;
        p.Format.Borders.DistanceFromTop = Unit.FromPoint(4);
        switch (d.EtimsStatus)
        {
            case EtimsStatus.Signed:
                p.AddFormattedText("KRA eTIMS", TextFormat.Bold);
                p.AddLineBreak();
                p.AddText($"Receipt number: {d.EtimsReceiptNumber}   CU invoice number: {d.EtimsInvoiceNumber}");
                p.AddLineBreak();
                p.AddText($"Signature: {d.EtimsSignature}");
                break;
            case EtimsStatus.Pending:
                p.AddText("Awaiting KRA eTIMS signature. The signed copy follows once KRA confirms it.");
                break;
            case EtimsStatus.Rejected:
                p.AddText("Not accepted by KRA eTIMS. This document is not a valid tax invoice until it is corrected.");
                break;
        }
    }

    internal static byte[] RenderStatement(Company company, Party party, PartyStatement s)
    {
        var document = Pdf.NewDocument($"Statement {party.Code} {s.To:yyyy-MM-dd}", company.Name);
        var section = document.LastSection;
        Letterhead(section, company, "STATEMENT");

        var to = section.AddParagraph();
        to.AddFormattedText(party.Name, TextFormat.Bold);
        if (party.TaxPin is not null) { to.AddLineBreak(); to.AddText($"PIN: {party.TaxPin}"); }
        to.AddLineBreak();
        to.AddText($"{Pdf.Date(s.From)} to {Pdf.Date(s.To)} · {s.CurrencyCode}");
        to.Format.SpaceAfter = Unit.FromPoint(10);

        var t = section.AddTable();
        t.TopPadding = Unit.FromPoint(2);
        t.BottomPadding = Unit.FromPoint(2);
        double[] widths = [2.3, 2.6, 3.4, 2.9, 2.2, 2.2, 2.4];
        string[] headers = ["Date", "Type", "Number", "Reference", "Debit", "Credit", "Balance"];
        for (var i = 0; i < widths.Length; i++)
            t.AddColumn(Unit.FromCentimeter(widths[i])).Format.Alignment = i >= 4 ? ParagraphAlignment.Right : ParagraphAlignment.Left;
        var header = t.AddRow();
        header.HeadingFormat = true;
        header.Format.Font.Bold = true;
        header.Shading.Color = Pdf.Shade;
        header.Borders.Bottom.Width = 0.75;
        for (var i = 0; i < headers.Length; i++) header.Cells[i].AddParagraph(headers[i]);

        void Row(string?[] cells, bool bold = false)
        {
            var r = t.AddRow();
            if (bold)
            {
                // Opening and closing labels span the type and number columns.
                r.Format.Font.Bold = true;
                r.Cells[1].MergeRight = 1;
            }
            for (var i = 0; i < cells.Length; i++)
                if (!(bold && i == 2)) r.Cells[i].AddParagraph(cells[i] ?? "");
        }
        Row([Pdf.Date(s.From), "Opening balance", null, null, null, null, Pdf.Money(s.OpeningBalance)], bold: true);
        foreach (var l in s.Lines)
            Row([Pdf.Date(l.Date), l.Type, l.Number, l.Reference, l.Debit == 0 ? "" : Pdf.Money(l.Debit), l.Credit == 0 ? "" : Pdf.Money(l.Credit), Pdf.Money(l.Balance)]);
        Row([Pdf.Date(s.To), "Closing balance", null, null, null, null, Pdf.Money(s.ClosingBalance)], bold: true);

        // Ageing strip.
        Spacer(section, 14);
        var ageing = section.AddTable();
        ageing.TopPadding = Unit.FromPoint(3);
        ageing.BottomPadding = Unit.FromPoint(3);
        string[] labels = ["Current", "1-30 days", "31-60 days", "61-90 days", "Over 90", "Unapplied", "Amount due"];
        var a = s.Ageing;
        decimal[] values = [a.Current, a.Days1To30, a.Days31To60, a.Days61To90, a.Over90, -a.Unapplied, a.Balance];
        foreach (var _ in labels) ageing.AddColumn(Unit.FromCentimeter(18.0 / labels.Length)).Format.Alignment = ParagraphAlignment.Center;
        var lr = ageing.AddRow();
        lr.Shading.Color = Pdf.Shade;
        lr.Format.Font.Color = Pdf.Muted;
        var vr = ageing.AddRow();
        vr.Format.Font.Bold = true;
        for (var i = 0; i < labels.Length; i++)
        {
            lr.Cells[i].AddParagraph(labels[i]);
            vr.Cells[i].AddParagraph(Pdf.Money(values[i]));
        }
        ageing.SetEdge(0, 0, labels.Length, 2, Edge.Box, BorderStyle.Single, 0.5, Pdf.Rule);
        return Pdf.Render(document);
    }
}

/// <summary>Renders an invoice or credit note PDF for the email outbox when the message is sent.</summary>
public sealed class InvoiceAttachmentRenderer(DocumentPdfs pdfs) : IEmailAttachmentRenderer
{
    public string Kind => DocumentKinds.Invoice;

    public async Task<OutgoingAttachment> RenderAsync(Guid companyId, EmailAttachment attachment, CancellationToken ct)
    {
        var file = await pdfs.DocumentAsync(companyId, attachment.Id, ct);
        return new OutgoingAttachment(attachment.FileName, file.ContentType, file.Content);
    }
}

/// <summary>Renders a customer statement PDF for the email outbox when the message is sent.</summary>
public sealed class StatementAttachmentRenderer(DocumentPdfs pdfs) : IEmailAttachmentRenderer
{
    public string Kind => DocumentKinds.Statement;

    public async Task<OutgoingAttachment> RenderAsync(Guid companyId, EmailAttachment attachment, CancellationToken ct)
    {
        var to = attachment.To ?? throw new DomainException("validation", "A statement attachment needs an end date.");
        var file = await pdfs.StatementAsync(companyId, attachment.Id, attachment.From ?? to.AddDays(-90), to, ct);
        return new OutgoingAttachment(attachment.FileName, file.ContentType, file.Content);
    }
}
