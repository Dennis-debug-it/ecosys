namespace Ecosys.Finance.Domain.Trade;

/// <summary>Receivables (customers) or payables (suppliers). The same document model serves both.</summary>
public enum TradeLedger
{
    Receivables,
    Payables,
}

public enum TradeDocumentKind
{
    /// <summary>Sales invoice (receivables) or supplier bill (payables).</summary>
    Invoice,

    /// <summary>Reduces what a customer owes, or what is owed to a supplier.</summary>
    CreditNote,

    /// <summary>
    /// A further charge on an original invoice or bill (an undercharge, extra freight, price adjustment): increases what
    /// a customer owes, or what is owed to a supplier. Settled like an invoice.
    /// </summary>
    DebitNote,
}

public enum DocumentStatus
{
    Draft,

    /// <summary>Awaiting approval. Used for supplier bills and payments.</summary>
    Submitted,

    Posted,

    /// <summary>Cancelled after posting by a reversing journal. Only documents with no allocations can be voided.</summary>
    Voided,
}

public enum PaymentMethod
{
    BankTransfer,
    Cheque,
    Cash,
    MPesa,
    Card,
    Other,
}

public static class TradeLedgerExtensions
{
    public static string SourceSystem(this TradeLedger ledger) => ledger == TradeLedger.Receivables ? "AR" : "AP";

    public static string PartyName(this TradeLedger ledger) => ledger == TradeLedger.Receivables ? "Customer" : "Supplier";

    /// <summary>True when a document of this kind debits the control account: sales invoices and debit notes, supplier credit notes.</summary>
    public static bool DebitsControl(this TradeLedger ledger, TradeDocumentKind kind) =>
        (ledger == TradeLedger.Receivables) == kind.IsCharge();

    /// <summary>Invoices and debit notes: documents that increase the balance and are settled by receipts, payments and credit notes.</summary>
    public static bool IsCharge(this TradeDocumentKind kind) => kind != TradeDocumentKind.CreditNote;
}
