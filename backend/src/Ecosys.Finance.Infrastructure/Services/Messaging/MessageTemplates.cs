using System.Globalization;
using System.Text;
using Ecosys.Finance.Domain.Trade;

namespace Ecosys.Finance.Infrastructure.Services.Messaging;

/// <summary>Kinds of document that can be attached to an email; each has a PDF renderer.</summary>
public static class DocumentKinds
{
    public const string Invoice = "invoice";
    public const string Statement = "statement";
}

/// <summary>Plain-text bodies for customer emails. Plain text reads well everywhere and is never mistaken for phishing markup.</summary>
public static class MessageTemplates
{
    private static readonly CultureInfo Kenya = CultureInfo.GetCultureInfo("en-KE");

    public static string Money(decimal amount) => amount.ToString("#,##0.00", Kenya);

    public static string Date(DateOnly date) => date.ToString("d MMMM yyyy", Kenya);

    public static string Invoice(string customer, TradeDocument invoice) => new StringBuilder()
        .AppendLine($"Dear {customer},").AppendLine()
        .AppendLine($"Please find attached invoice {invoice.Number} dated {Date(invoice.Date)} for {invoice.CurrencyCode} {Money(invoice.Total)}, due on {Date(invoice.DueDate)}.")
        .AppendLine().AppendLine("Thank you for your business.")
        .ToString();

    public static string Statement(string customer, DateOnly from, DateOnly to, string currency, decimal closing) => new StringBuilder()
        .AppendLine($"Dear {customer},").AppendLine()
        .AppendLine($"Please find attached your statement for {Date(from)} to {Date(to)}. The balance at {Date(to)} is {currency} {Money(closing)}.")
        .AppendLine().AppendLine("Please contact us if anything on it does not agree with your records.")
        .ToString();

    public static string Reminder(string customer, TradeDocument invoice, int stage, DateOnly today, string? instructions)
    {
        var outstanding = invoice.Outstanding;
        var text = new StringBuilder().AppendLine($"Dear {customer},").AppendLine();
        if (stage < 0 || invoice.DueDate >= today)
        {
            text.AppendLine($"This is a courtesy reminder that invoice {invoice.Number} for {invoice.CurrencyCode} {Money(invoice.Total)} falls due on {Date(invoice.DueDate)}.");
        }
        else
        {
            var days = today.DayNumber - invoice.DueDate.DayNumber;
            text.AppendLine($"Our records show that invoice {invoice.Number} dated {Date(invoice.Date)} was due on {Date(invoice.DueDate)}, {days} days ago.");
        }
        text.AppendLine($"The amount outstanding is {invoice.CurrencyCode} {Money(outstanding)}.");
        if (!string.IsNullOrWhiteSpace(instructions)) text.AppendLine().AppendLine(instructions.Trim());
        text.AppendLine().AppendLine("If you have already paid, thank you, and please ignore this message.");
        return text.ToString();
    }

    public static string ReminderSubject(TradeDocument invoice, int stage, DateOnly today) =>
        stage < 0 || invoice.DueDate >= today ? $"Invoice {invoice.Number} falls due on {Date(invoice.DueDate)}" : $"Overdue: invoice {invoice.Number}";
}
