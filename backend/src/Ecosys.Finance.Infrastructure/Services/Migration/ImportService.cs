using System.Data;
using System.Globalization;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Migration;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services.Trade;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Migration;

/// <summary>
/// Staged data migration from a previous accounting system. Each file is validated by a dry run: every row is
/// applied through the same services and posting engine as live work, inside a transaction that is then rolled
/// back. A file commits only when the whole of it is valid, and then in one transaction.
/// <para>
/// Order: accounts, customers and suppliers, optionally monthly history, open receivables and payables, then the
/// opening trial balance. When history was imported, the opening trial balance posts only the difference between
/// the ledger and the file, so the books reach exactly the go-live balances.
/// Open items post to their control accounts against a migration clearing account (the company's suspense
/// account); the trial balance's control account lines go to the same clearing account, which then nets to zero.
/// The trial balance is refused unless each control account equals its migrated open items.
/// </para>
/// </summary>
public sealed class ImportService(
    FinanceDbContext db,
    CompanyContext companies,
    AccountService accounts,
    PartyService parties,
    PostingEngine posting,
    JournalLineResolver resolver,
    ICurrentUser user,
    TimeProvider clock)
{
    public const string SourceSystem = "MIGRATION";

    /// <summary>Column headings per file kind. The first ones listed for each kind are required.</summary>
    public static readonly IReadOnlyDictionary<ImportKind, (string[] Required, string[] Optional)> Columns =
        new Dictionary<ImportKind, (string[], string[])>
        {
            [ImportKind.Accounts] = (["code", "name", "type"], ["parent_code", "category", "is_postable", "is_control_account", "currency"]),
            [ImportKind.Customers] = (["code", "name"], PartyOptional),
            [ImportKind.Suppliers] = (["code", "name"], PartyOptional),
            [ImportKind.OpenReceivables] = (["party_code", "number", "date", "amount"], ["due_date", "exchange_rate", "reference", "description"]),
            [ImportKind.OpenPayables] = (["party_code", "number", "date", "amount"], ["due_date", "exchange_rate", "reference", "description"]),
            [ImportKind.OpeningBalances] = (["account_code", "debit", "credit"], ["foreign_amount", "branch_code", "description"]),
            [ImportKind.MonthlyHistory] = (["period", "account_code", "debit", "credit"], ["foreign_amount", "branch_code", "description"]),
        };

    private static string[] PartyOptional =>
    [
        "currency", "payment_terms_days", "tax_pin", "email", "phone", "address", "credit_limit", "control_account_code",
        "withholding_vat_code", "withholding_tax_code", "external_system", "external_id",
    ];

    public static string Template(ImportKind kind) => string.Join(",", Headings(kind)) + "\r\n";

    /// <summary>The idempotency key of the opening trial balance journal, one per company.</summary>
    public static string OpeningBalancesKey(Guid companyId) => $"migration:opening:{companyId}";

    public static IReadOnlyList<string> Headings(ImportKind kind) => Columns[kind].Required.Concat(Columns[kind].Optional).ToList();

    public async Task<ImportBatch> UploadAsync(Guid companyId, ImportKind kind, string fileName, string content, DateOnly? openingDate, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var batch = ImportBatch.Create(companyId, kind, fileName, content, openingDate, user.UserId, clock.GetUtcNow());
        // Saved first: the dry run's documents refer to it.
        db.ImportBatches.Add(batch);
        await db.SaveChangesAsync(ct);

        var result = await DryRunAsync(batch, ct);
        batch = await GetAsync(companyId, batch.Id, ct);
        batch.RecordValidation(result.Rows, result.Errors, result.Summary, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return batch;
    }

    public Task<List<ImportBatch>> ListAsync(Guid companyId, CancellationToken ct) =>
        db.ImportBatches.AsNoTracking().Where(b => b.CompanyId == companyId).OrderByDescending(b => b.CreatedAt).Take(200).ToListAsync(ct);

    public async Task<ImportBatch> GetAsync(Guid companyId, Guid batchId, CancellationToken ct) =>
        await db.ImportBatches.SingleOrDefaultAsync(b => b.Id == batchId && b.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Import", batchId);

    /// <summary>
    /// Applies the file for real, after checking it again: the books may have changed since it was validated.
    /// If it no longer passes, nothing is written and the batch shows the new errors.
    /// </summary>
    public async Task<ImportBatch> CommitAsync(Guid companyId, Guid batchId, CancellationToken ct)
    {
        var batch = await GetAsync(companyId, batchId, ct);
        batch.EnsureCanCommit();
        ApplyResult result;
        await using (var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            var status = await db.Database.QuerySingleOrDefaultAsync(
                "SELECT status FROM import_batches WHERE id = @p0 FOR UPDATE", r => r.GetString(0), ct, batchId);
            if (status != nameof(ImportStatus.Validated))
                throw new ConflictException("import_not_validated", $"This import is {status?.ToLowerInvariant()}.");

            result = await ApplyAsync(batch, ct);
            if (result.Errors.Count == 0)
            {
                db.ChangeTracker.Clear();
                batch = await GetAsync(companyId, batchId, ct);
                batch.MarkCommitted(user.UserId, clock.GetUtcNow());
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return batch;
            }
            await transaction.RollbackAsync(ct);
        }

        db.ChangeTracker.Clear();
        batch = await GetAsync(companyId, batchId, ct);
        batch.RecordValidation(result.Rows, result.Errors, result.Summary, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        throw new DomainException("import_invalid", "The file no longer passes validation and nothing was imported. See the import's errors.");
    }

    public async Task<ImportBatch> DiscardAsync(Guid companyId, Guid batchId, CancellationToken ct)
    {
        var batch = await GetAsync(companyId, batchId, ct);
        batch.Discard(user.UserId, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return batch;
    }

    private sealed record ApplyResult(int Rows, List<string> Errors, List<string> Summary);

    private sealed class Row(int number, IReadOnlyDictionary<string, int> columns, IReadOnlyList<string> cells)
    {
        public int Number => number;

        public string? this[string column] =>
            columns.TryGetValue(column, out var i) && i < cells.Count && !string.IsNullOrWhiteSpace(cells[i]) ? cells[i].Trim() : null;

        public string Required(string column) =>
            this[column] ?? throw new DomainException("validation", $"{column} is required.");

        public decimal? Decimal(string column) => Wrap(column, () => Csv.Amount(this[column]));
        public DateOnly? Date(string column) => this[column] is null ? null : Wrap(column, () => Csv.Date(this[column]));

        public int? Int(string column) => this[column] is not { } text ? null
            : int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value
            : throw new DomainException("validation", $"{column}: '{text}' is not a whole number.");

        public bool? Bool(string column) => this[column]?.ToLowerInvariant() switch
        {
            null => null,
            "yes" or "y" or "true" or "1" => true,
            "no" or "n" or "false" or "0" => false,
            var other => throw new DomainException("validation", $"{column}: '{other}' is not yes or no."),
        };

        public TEnum? Enum<TEnum>(string column) where TEnum : struct, Enum =>
            this[column] is not { } text ? null
            : System.Enum.TryParse<TEnum>(text.Replace(" ", ""), ignoreCase: true, out var value) && System.Enum.IsDefined(value) ? value
            : throw new DomainException("validation", $"{column}: '{text}' is not one of {string.Join(", ", System.Enum.GetNames<TEnum>())}.");

        private static T Wrap<T>(string column, Func<T> parse)
        {
            try { return parse(); }
            catch (FormatException ex) { throw new DomainException("validation", $"{column}: {ex.Message}"); }
        }
    }

    private async Task<ApplyResult> DryRunAsync(ImportBatch batch, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            return await ApplyAsync(batch, ct);
        }
        finally
        {
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    private async Task<ApplyResult> ApplyAsync(ImportBatch batch, CancellationToken ct)
    {
        List<Row> rows;
        try
        {
            rows = Parse(batch.Kind, batch.Content);
        }
        catch (DomainException ex)
        {
            return new ApplyResult(0, [ex.Message], []);
        }

        var company = await companies.GetAsync(batch.CompanyId, ct);
        var errors = new List<string>();
        var summary = new List<string>();

        if (batch.Kind == ImportKind.MonthlyHistory)
        {
            await HistoryAsync(company, batch, rows, errors, summary, ct);
            return new ApplyResult(rows.Count, errors, summary);
        }

        if (batch.Kind == ImportKind.OpeningBalances)
        {
            await OpeningBalancesAsync(company, batch, rows, errors, summary, ct);
            return new ApplyResult(rows.Count, errors, summary);
        }

        Func<Row, Task> apply = batch.Kind switch
        {
            ImportKind.Accounts => row => AccountAsync(company, row, ct),
            ImportKind.Customers => row => PartyAsync(company, TradeLedger.Receivables, row, ct),
            ImportKind.Suppliers => row => PartyAsync(company, TradeLedger.Payables, row, ct),
            ImportKind.OpenReceivables => row => OpenItemAsync(company, batch, TradeLedger.Receivables, row, ct),
            ImportKind.OpenPayables => row => OpenItemAsync(company, batch, TradeLedger.Payables, row, ct),
            _ => throw new InvalidOperationException($"Unknown import kind {batch.Kind}."),
        };

        var transaction = db.Database.CurrentTransaction!;
        foreach (var row in rows)
        {
            await transaction.CreateSavepointAsync("import_row", ct);
            try
            {
                await apply(row);
                await transaction.ReleaseSavepointAsync("import_row", ct);
            }
            catch (Exception ex) when (ex is DomainException or DbUpdateException)
            {
                await transaction.RollbackToSavepointAsync("import_row", ct);
                db.ChangeTracker.Clear();
                errors.Add($"Row {row.Number}: {Message(ex)}");
                if (errors.Count >= ImportBatch.MaxErrors) break;
            }
        }

        if (errors.Count == 0) summary.AddRange(await SummaryAsync(company, batch, rows.Count, ct));
        return new ApplyResult(rows.Count, errors, summary);
    }

    private static string Message(Exception ex) => ex switch
    {
        DbUpdateException { InnerException: Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } } =>
            "duplicates a record that already exists.",
        DbUpdateException => "could not be saved: " + (ex.InnerException?.Message ?? ex.Message),
        _ => ex.Message,
    };

    private static List<Row> Parse(ImportKind kind, string content)
    {
        var table = Csv.ReadRows(content);
        if (table.Count < 2) throw new DomainException("validation", "The file has a heading row but no data.");
        if (table.Count > ImportBatch.MaxRows + 1)
            throw new DomainException("validation", $"A file can have at most {ImportBatch.MaxRows} rows. Split it into several files.");

        var header = table[0].Select(h => h.Trim().ToLowerInvariant().Replace(' ', '_')).ToList();
        var (required, optional) = Columns[kind];
        var missing = required.Where(c => !header.Contains(c)).ToList();
        if (missing.Count > 0) throw new DomainException("validation", $"Missing columns: {string.Join(", ", missing)}.");
        var unknown = header.Where(h => h.Length > 0 && !required.Contains(h) && !optional.Contains(h)).ToList();
        if (unknown.Count > 0)
            throw new DomainException("validation", $"Unknown columns: {string.Join(", ", unknown)}. Expected: {string.Join(", ", required.Concat(optional))}.");
        if (header.Count != header.Distinct().Count()) throw new DomainException("validation", "A column heading appears twice.");

        var columns = header.Select((h, i) => (h, i)).Where(x => x.h.Length > 0).ToDictionary(x => x.h, x => x.i);
        return table.Skip(1)
            .Select((cells, i) => new Row(i + 2, columns, cells))
            .Where((r, i) => table[i + 1].Any(c => !string.IsNullOrWhiteSpace(c)))
            .ToList();
    }

    // ---- Masters ----

    private async Task AccountAsync(Company company, Row row, CancellationToken ct)
    {
        Guid? parentId = null;
        if (row["parent_code"] is { } parentCode)
        {
            parentId = await db.Accounts.Where(a => a.CompanyId == company.Id && a.Code == parentCode).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct)
                ?? throw new DomainException("validation", $"Parent account {parentCode} does not exist. List parents before their children.");
        }
        var type = row.Enum<AccountType>("type") ?? throw new DomainException("validation", "type is required.");
        await accounts.CreateAsync(company.Id, new CreateAccountRequest(row.Required("code"), row.Required("name"), type, parentId,
            row.Bool("is_postable") ?? true, row.Bool("is_control_account") ?? false, row["currency"]?.ToUpperInvariant(),
            row.Enum<AccountCategory>("category")), ct);
    }

    private async Task PartyAsync(Company company, TradeLedger ledger, Row row, CancellationToken ct)
    {
        Guid? control = null;
        if (row["control_account_code"] is { } controlCode) control = await AccountIdAsync(company, controlCode, ct);
        await parties.CreateAsync(company.Id, ledger, new CreatePartyRequest(
            row.Required("code"), row.Required("name"), row["currency"]?.ToUpperInvariant(), control, row.Int("payment_terms_days"),
            row["tax_pin"], row["email"], row["phone"], row["address"], row.Decimal("credit_limit"),
            await TaxIdAsync(company, row["withholding_vat_code"], ct), await TaxIdAsync(company, row["withholding_tax_code"], ct),
            row["external_system"], row["external_id"]), ct);
    }

    private async Task<Guid> AccountIdAsync(Company company, string code, CancellationToken ct) =>
        await db.Accounts.Where(a => a.CompanyId == company.Id && a.Code == code).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct)
        ?? throw new DomainException("validation", $"Account {code} does not exist.");

    private async Task<Guid?> TaxIdAsync(Company company, string? code, CancellationToken ct) =>
        code is null ? null
        : await db.TaxCodes.Where(t => t.CompanyId == company.Id && t.Code == code).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct)
          ?? throw new DomainException("validation", $"Tax code {code} does not exist.");

    // ---- Open items ----

    /// <summary>
    /// An unpaid invoice or bill (positive amount) or unapplied credit note (negative), under its original number.
    /// It keeps its own date and due date for ageing; its journal is dated the opening date.
    /// </summary>
    private async Task OpenItemAsync(Company company, ImportBatch batch, TradeLedger ledger, Row row, CancellationToken ct)
    {
        var openingDate = batch.OpeningDate!.Value;
        var clearing = ClearingAccount(company);
        var code = row.Required("party_code");
        var party = await db.Parties.SingleOrDefaultAsync(p => p.CompanyId == company.Id && p.Ledger == ledger && p.Code == code, ct)
            ?? throw new DomainException("validation", $"{ledger.PartyName()} {code} does not exist. Import it first.");
        var number = row.Required("number");
        var date = row.Date("date")!.Value;
        if (date > openingDate)
            throw new DomainException("validation", $"The date {date:yyyy-MM-dd} is after the opening date {openingDate:yyyy-MM-dd}.");
        var amount = row.Decimal("amount")!.Value;
        if (amount == 0) throw new DomainException("validation", "amount must not be zero.");
        var kind = amount > 0 ? TradeDocumentKind.Invoice : TradeDocumentKind.CreditNote;
        var reference = row["reference"];
        if (ledger == TradeLedger.Payables && kind == TradeDocumentKind.Invoice && reference is null)
            throw new DomainException("validation", "reference (the supplier's invoice number) is required for a bill.");
        if (await db.TradeDocuments.AnyAsync(d => d.CompanyId == company.Id && d.Number == number, ct))
            throw new ConflictException("duplicate_number", $"Document number {number} already exists.");

        var rate = row.Decimal("exchange_rate");
        if (party.CurrencyCode == company.BaseCurrency && rate is not null && rate != 1m)
            throw new DomainException("validation", $"{party.Code} trades in {company.BaseCurrency}; leave exchange_rate empty.");
        rate ??= await resolver.ExchangeRateAsync(company, party.CurrencyCode, date, ct);

        var currencies = await companies.CurrenciesAsync(company, ct);
        var document = TradeDocument.CreateDraft(party, kind, date, row.Date("due_date"), rate.Value, reference,
            row["description"] ?? "Brought forward from the previous system", null, user.UserId, clock.GetUtcNow());
        document.SetLines([new TradeLineSpec(clearing, "Opening balance", 1m, Math.Abs(amount))],
            new Dictionary<Guid, TaxCode>(), currencies.DecimalsOf(party.CurrencyCode));
        db.TradeDocuments.Add(document);

        var journal = await posting.PostDocumentAsync(company, new DocumentPosting(
            ledger.SourceSystem(), number, TradeNaming.DocumentKey(document), openingDate,
            $"Opening {TradeNaming.DocumentName(ledger, kind).ToLowerInvariant()} {number} {party.Name}", reference ?? number,
            document.BuildJournal(party.ControlAccountId, new Dictionary<Guid, TaxCode>())), ct);
        document.MarkMigrated(batch.Id, number, journal.Id, party.ControlAccountId, user.UserId, clock.GetUtcNow(), currencies.BaseDecimals);
        await db.SaveChangesAsync(ct);
    }

    private static Guid ClearingAccount(Company company) =>
        company.SuspenseAccountId
        ?? throw new DomainException("no_clearing_account", "Set the company's suspense account: migration balances clear through it.");

    // ---- Opening trial balance ----

    private sealed record LedgerBalance(decimal Base, decimal Foreign);

    private sealed record BalanceLine(int Row, Account Account, decimal Debit, decimal Credit, decimal? Foreign, Guid? BranchId, string? Description)
    {
        public decimal Net => Debit - Credit;
    }

    /// <summary>
    /// The opening trial balance, posted as one journal on the opening date. Control account lines go to the
    /// clearing account instead, and must equal the open items already migrated to that control account.
    /// </summary>
    private async Task OpeningBalancesAsync(Company company, ImportBatch batch, List<Row> rows, List<string> errors, List<string> summary,
        CancellationToken ct)
    {
        var openingDate = batch.OpeningDate!.Value;
        var key = OpeningBalancesKey(company.Id);
        if (await db.JournalEntries.AnyAsync(j => j.CompanyId == company.Id && j.IdempotencyKey == key, ct))
        {
            errors.Add("Opening balances have already been imported for this company. Correct them with a journal.");
            return;
        }

        var accountsByCode = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == company.Id).ToDictionaryAsync(a => a.Code, ct);
        var branches = await db.Branches.AsNoTracking().Where(b => b.CompanyId == company.Id).ToDictionaryAsync(b => b.Code, b => b.Id, ct);
        var currencies = await companies.CurrenciesAsync(company, ct);
        var lines = new List<BalanceLine>();
        foreach (var row in rows)
        {
            try
            {
                var line = ReadLine(company, row, accountsByCode, branches, currencies.BaseDecimals);
                if (line.Debit + line.Credit != 0) lines.Add(line);
            }
            catch (DomainException ex)
            {
                errors.Add($"Row {row.Number}: {ex.Message}");
                if (errors.Count >= ImportBatch.MaxErrors) return;
            }
        }
        if (errors.Count > 0) return;

        var totalDebit = lines.Sum(l => l.Debit);
        var totalCredit = lines.Sum(l => l.Credit);
        if (totalDebit != totalCredit)
        {
            errors.Add($"The trial balance does not balance: debits {totalDebit:N2}, credits {totalCredit:N2}, difference {totalDebit - totalCredit:N2}.");
            return;
        }
        if (lines.Count == 0)
        {
            errors.Add("The trial balance has no balances.");
            return;
        }

        // Control accounts: the trial balance must agree with the open items migrated to each one.
        var clearing = company.SuspenseAccountId;
        var controlIds = accountsByCode.Values.Where(a => a.IsControlAccount).Select(a => a.Id).ToList();
        var subLedger = await (
                from line in db.JournalLines
                join journal in db.JournalEntries on line.JournalEntryId equals journal.Id
                where journal.CompanyId == company.Id && journal.Status == JournalStatus.Posted && journal.EntryDate <= openingDate
                      && controlIds.Contains(line.AccountId)
                group line by line.AccountId into g
                select new { AccountId = g.Key, Net = g.Sum(l => l.BaseDebit - l.BaseCredit) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Net, ct);
        var fileControl = lines.Where(l => l.Account.IsControlAccount).GroupBy(l => l.Account.Id).ToDictionary(g => g.Key, g => g.Sum(l => l.Net));
        foreach (var id in subLedger.Keys.Union(fileControl.Keys))
        {
            var account = accountsByCode.Values.Single(a => a.Id == id);
            var expected = fileControl.GetValueOrDefault(id);
            var migrated = subLedger.GetValueOrDefault(id);
            if (expected != migrated)
            {
                errors.Add($"Control account {account.Code} is {Side(expected)} in the trial balance, but its open items total {Side(migrated)}. " +
                           "Import the open items first, and make them agree.");
            }
        }
        if (errors.Count > 0) return;
        if (fileControl.Count > 0 && clearing is null)
        {
            errors.Add("Set the company's suspense account: migration balances clear through it.");
            return;
        }

        var hasHistory = await db.JournalEntries.AnyAsync(j => j.CompanyId == company.Id && j.IdempotencyKey!.StartsWith(HistoryKeyPrefix + company.Id), ct);
        List<JournalLineSpec> specs;
        if (hasHistory)
        {
            if (await DifferenceSpecsAsync(company, openingDate, lines, accountsByCode, errors, ct) is not { } difference) return;
            specs = difference;
            if (specs.Count == 0)
            {
                summary.Add("The ledger already holds these balances after the history; nothing more to post.");
                return;
            }
        }
        else
        {
            specs = lines.Select(l => l.Account.IsControlAccount
                ? new JournalLineSpec(clearing!.Value, l.Debit, l.Credit, company.BaseCurrency, 1m, l.BranchId,
                    $"Opening balance of {l.Account.Code}, carried by its open items")
                : Spec(company, l)).ToList();
        }

        try
        {
            await posting.PostDocumentAsync(company, new DocumentPosting(SourceSystem, $"Opening balances {openingDate:yyyy-MM-dd}",
                key, openingDate, "Opening balances from the previous system", batch.FileName.Length > 100 ? batch.FileName[..100] : batch.FileName,
                specs), ct);
            summary.Add($"{lines.Count} balances, debits {totalDebit:N2} and credits {totalCredit:N2} {company.BaseCurrency}, posted on {openingDate:yyyy-MM-dd}.");
            foreach (var (id, net) in fileControl)
                summary.Add($"Control account {accountsByCode.Values.Single(a => a.Id == id).Code}: {Side(net)}, matching its open items.");
        }
        catch (DomainException ex)
        {
            errors.Add(ex.Message);
        }
    }

    private const string HistoryKeyPrefix = "migration:history:";

    private static string HistoryKey(Guid companyId, DateOnly month) => $"{HistoryKeyPrefix}{companyId}:{month:yyyy-MM}";

    /// <summary>Reads one balance or movement row. Throws a DomainException with the problem.</summary>
    private static BalanceLine ReadLine(Company company, Row row, IReadOnlyDictionary<string, Account> accountsByCode,
        IReadOnlyDictionary<string, Guid> branches, int baseDecimals)
    {
        var code = row.Required("account_code");
        var account = accountsByCode.GetValueOrDefault(code) ?? throw new DomainException("validation", $"Account {code} does not exist.");
        if (!account.IsPostable || !account.IsActive)
            throw new DomainException("validation", $"Account {code} is a heading or inactive; balances go on postable accounts.");
        var debit = row.Decimal("debit") ?? 0m;
        var credit = row.Decimal("credit") ?? 0m;
        if (debit < 0 || credit < 0 || (debit != 0 && credit != 0))
            throw new DomainException("validation", "Give either a debit or a credit, not both, and no negative amounts.");
        if (!Money.HasAtMostDecimals(debit + credit, baseDecimals))
            throw new DomainException("validation", $"{company.BaseCurrency} amounts have at most {baseDecimals} decimal places.");
        var foreign = row.Decimal("foreign_amount");
        var foreignAccount = account.CurrencyCode is { } c && c != company.BaseCurrency;
        if (foreignAccount && (debit + credit) != 0 && foreign is not > 0)
            throw new DomainException("validation", $"Account {code} is in {account.CurrencyCode}: give its amount in foreign_amount too.");
        if (!foreignAccount && foreign is not null)
            throw new DomainException("validation", $"Account {code} is in {company.BaseCurrency}; leave foreign_amount empty.");
        Guid? branch = row["branch_code"] is { } branchCode
            ? branches.GetValueOrDefault(branchCode) is var id && id != Guid.Empty ? id
                : throw new DomainException("validation", $"Branch {branchCode} does not exist.")
            : null;
        return new BalanceLine(row.Number, account, debit, credit, foreign, branch, row["description"]);
    }

    private static JournalLineSpec Spec(Company company, BalanceLine l)
    {
        if (l.Foreign is { } foreign)
        {
            var rate = Math.Round((l.Debit + l.Credit) / foreign, 8, MidpointRounding.AwayFromZero);
            return new JournalLineSpec(l.Account.Id, l.Debit == 0 ? 0 : foreign, l.Credit == 0 ? 0 : foreign, l.Account.CurrencyCode!, rate,
                l.BranchId, l.Description);
        }
        return new JournalLineSpec(l.Account.Id, l.Debit, l.Credit, company.BaseCurrency, 1m, l.BranchId, l.Description);
    }

    /// <summary>
    /// Monthly history: one journal per month, dated its last day, from the net movement on each account. Control account
    /// movements go to the migration clearing account, as the history carries no invoice detail; the control accounts get
    /// their balances from the open items at go-live. History must come before the opening balances.
    /// </summary>
    private async Task HistoryAsync(Company company, ImportBatch batch, List<Row> rows, List<string> errors, List<string> summary,
        CancellationToken ct)
    {
        var opening = await db.JournalEntries.AsNoTracking()
            .Where(j => j.CompanyId == company.Id && j.IdempotencyKey == $"migration:opening:{company.Id}")
            .Select(j => (DateOnly?)j.EntryDate).SingleOrDefaultAsync(ct);
        if (opening is not null)
        {
            errors.Add($"Opening balances were already imported on {opening:yyyy-MM-dd}. Import history before them, or post corrections as journals.");
            return;
        }

        var accountsByCode = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == company.Id).ToDictionaryAsync(a => a.Code, ct);
        var branches = await db.Branches.AsNoTracking().Where(b => b.CompanyId == company.Id).ToDictionaryAsync(b => b.Code, b => b.Id, ct);
        var currencies = await companies.CurrenciesAsync(company, ct);
        var today = BusinessDate.Today(clock);
        var months = new SortedDictionary<DateOnly, List<BalanceLine>>();
        foreach (var row in rows)
        {
            try
            {
                var period = row.Required("period");
                if (!DateOnly.TryParseExact(period + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first))
                    throw new DomainException("validation", $"period: '{period}' is not a month like 2025-03.");
                var monthEnd = first.AddMonths(1).AddDays(-1);
                if (monthEnd >= today) throw new DomainException("validation", $"Period {period} has not ended; history is for past months.");
                var line = ReadLine(company, row, accountsByCode, branches, currencies.BaseDecimals);
                if (line.Debit + line.Credit == 0) continue;
                if (!months.TryGetValue(monthEnd, out var list)) months[monthEnd] = list = [];
                list.Add(line);
            }
            catch (DomainException ex)
            {
                errors.Add($"Row {row.Number}: {ex.Message}");
                if (errors.Count >= ImportBatch.MaxErrors) return;
            }
        }
        if (errors.Count > 0) return;
        if (months.Count == 0)
        {
            errors.Add("The file has no movements.");
            return;
        }

        var keys = months.Keys.Select(m => HistoryKey(company.Id, m)).ToList();
        var done = await db.JournalEntries.AsNoTracking().Where(j => j.CompanyId == company.Id && keys.Contains(j.IdempotencyKey!))
            .Select(j => j.EntryDate).ToListAsync(ct);
        foreach (var month in done) errors.Add($"History for {month:yyyy-MM} was already imported.");
        foreach (var (month, lines) in months)
        {
            var net = lines.Sum(l => l.Net);
            if (net != 0) errors.Add($"Period {month:yyyy-MM} does not balance: debits less credits is {net:N2}.");
        }
        if (errors.Count > 0) return;

        var clearing = company.SuspenseAccountId;
        if (months.Values.Any(ls => ls.Any(l => l.Account.IsControlAccount)) && clearing is null)
        {
            errors.Add("Set the company's suspense account: control account movements in the history clear through it.");
            return;
        }

        foreach (var (month, lines) in months)
        {
            var specs = lines.Select(l => l.Account.IsControlAccount
                    ? new JournalLineSpec(clearing!.Value, l.Debit, l.Credit, company.BaseCurrency, 1m, l.BranchId, $"{l.Account.Code} movement (history)")
                    : Spec(company, l))
                .ToList();
            try
            {
                await posting.PostDocumentAsync(company, new DocumentPosting(SourceSystem, $"History {month:yyyy-MM}", HistoryKey(company.Id, month),
                    month, $"Monthly history for {month:MMMM yyyy} from the previous system",
                    batch.FileName.Length > 100 ? batch.FileName[..100] : batch.FileName, specs), ct);
            }
            catch (DomainException ex)
            {
                errors.Add($"Period {month:yyyy-MM}: {ex.Message}");
                if (errors.Count >= ImportBatch.MaxErrors) return;
            }
        }
        if (errors.Count > 0) return;
        summary.Add($"{Count(months.Count, "month")} of history, {months.Keys.First():yyyy-MM} to {months.Keys.Last():yyyy-MM}, " +
                    $"{Count(months.Values.Sum(l => l.Count), "line")}.");
        if (months.Values.Any(ls => ls.Any(l => l.Account.IsControlAccount)))
            summary.Add("Control account movements went to the suspense account; the opening balances import clears it.");
    }

    /// <summary>
    /// With history in the ledger, the opening balances post the difference between the ledger and the file for each
    /// account, and the residual to the clearing account, which then nets to zero.
    /// </summary>
    private async Task<List<JournalLineSpec>?> DifferenceSpecsAsync(Company company, DateOnly openingDate, List<BalanceLine> lines,
        Dictionary<string, Account> accountsByCode, List<string> errors, CancellationToken ct)
    {
        var clearing = company.SuspenseAccountId;
        if (clearing is null)
        {
            errors.Add("Set the company's suspense account: migration balances clear through it.");
            return null;
        }
        if (lines.Any(l => l.Account.Id == clearing))
        {
            errors.Add("The suspense account is the migration clearing account; leave it out of the opening balances.");
            return null;
        }
        var lastHistory = await db.JournalEntries.AsNoTracking()
            .Where(j => j.CompanyId == company.Id && j.IdempotencyKey!.StartsWith(HistoryKeyPrefix + company.Id))
            .MaxAsync(j => j.EntryDate, ct);
        if (lastHistory >= openingDate)
        {
            errors.Add($"History runs to {lastHistory:yyyy-MM-dd}; the opening date must be after it.");
            return null;
        }

        // Income and expenses from earlier fiscal years are part of retained earnings at go-live, whether or not those
        // years have been closed in this ledger; only the current year's are compared account by account.
        var yearStart = await db.FiscalYears.AsNoTracking()
            .Where(y => y.CompanyId == company.Id && y.StartDate <= openingDate && y.EndDate >= openingDate)
            .Select(y => (DateOnly?)y.StartDate).SingleOrDefaultAsync(ct) ?? openingDate;
        var rows = await (
                from line in db.JournalLines
                join journal in db.JournalEntries on line.JournalEntryId equals journal.Id
                join account in db.Accounts on line.AccountId equals account.Id
                where journal.CompanyId == company.Id && journal.Status == JournalStatus.Posted && journal.EntryDate <= openingDate
                let prior = (account.Type == AccountType.Revenue || account.Type == AccountType.Expense) && journal.EntryDate < yearStart
                group line by new { line.AccountId, Prior = prior } into g
                select new
                {
                    g.Key.AccountId,
                    g.Key.Prior,
                    Base = g.Sum(l => l.BaseDebit - l.BaseCredit),
                    Foreign = g.Sum(l => l.IsBaseOnly ? 0m : l.Debit - l.Credit),
                })
            .ToListAsync(ct);
        var ledger = rows.Where(r => !r.Prior).ToDictionary(r => r.AccountId, r => new LedgerBalance(r.Base, r.Foreign));
        var priorProfit = rows.Where(r => r.Prior).Sum(r => r.Base);
        if (priorProfit != 0)
        {
            if (company.RetainedEarningsAccountId is not { } retained)
            {
                errors.Add("Set the company's retained earnings account: earlier years' history is carried there.");
                return null;
            }
            var current = ledger.GetValueOrDefault(retained) ?? new LedgerBalance(0m, 0m);
            ledger[retained] = new LedgerBalance(current.Base + priorProfit, current.Foreign + priorProfit);
        }
        var byId = accountsByCode.Values.ToDictionary(a => a.Id);
        var file = lines.Where(l => !l.Account.IsControlAccount).GroupBy(l => l.Account.Id)
            .ToDictionary(g => g.Key, g => (Base: g.Sum(l => l.Net), Foreign: g.Sum(l => l.Foreign is { } f ? (l.Debit > 0 ? f : -f) : 0m)));

        var specs = new List<JournalLineSpec>();
        var journalBase = 0m;
        var baseDecimals = (await companies.CurrenciesAsync(company, ct)).BaseDecimals;
        var ids = file.Keys.Union(ledger.Keys).Where(id => id != clearing && !byId[id].IsControlAccount);
        foreach (var id in ids)
        {
            var account = byId[id];
            var target = file.GetValueOrDefault(id);
            var current = ledger.GetValueOrDefault(id);
            var deltaBase = target.Base - (current?.Base ?? 0m);
            var foreignAccount = account.CurrencyCode is { } c && c != company.BaseCurrency;
            const string description = "Opening balance, after history";
            if (!foreignAccount)
            {
                if (deltaBase != 0)
                    specs.Add(new JournalLineSpec(id, Math.Max(deltaBase, 0m), Math.Max(-deltaBase, 0m), company.BaseCurrency, 1m, null, description));
                journalBase += deltaBase;
                continue;
            }

            var deltaForeign = target.Foreign - (current?.Foreign ?? 0m);
            var posted = 0m;
            if (deltaForeign != 0)
            {
                // At the file's closing rate, or the ledger's average rate when the file closes the account at nil.
                var rate = target.Foreign != 0 ? target.Base / target.Foreign
                    : current is { Foreign: not 0 } ? current.Base / current.Foreign : 1m;
                rate = Math.Round(Math.Abs(rate), 8, MidpointRounding.AwayFromZero);
                specs.Add(new JournalLineSpec(id, Math.Max(deltaForeign, 0m), Math.Max(-deltaForeign, 0m), account.CurrencyCode!, rate, null, description));
                posted = Money.Round(deltaForeign * rate, baseDecimals);
            }
            var remainder = deltaBase - posted;
            if (remainder != 0)
                specs.Add(new JournalLineSpec(id, Math.Max(remainder, 0m), Math.Max(-remainder, 0m), account.CurrencyCode!, 0m, null,
                    "Opening balance, exchange difference after history", BaseOnly: true));
            journalBase += deltaBase;
        }

        // The clearing account takes the rest. With the control accounts already equal to their open items, every account
        // then holds its go-live balance and the clearing account ends at nil.
        if (journalBase != 0)
            specs.Add(new JournalLineSpec(clearing.Value, Math.Max(-journalBase, 0m), Math.Max(journalBase, 0m), company.BaseCurrency, 1m, null,
                "Migration clearing"));
        return specs;
    }

    private static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

    private static string Side(decimal net) => net == 0 ? "nil" : net > 0 ? $"{net:N2} debit" : $"{-net:N2} credit";

    private async Task<List<string>> SummaryAsync(Company company, ImportBatch batch, int rowCount, CancellationToken ct)
    {
        switch (batch.Kind)
        {
            case ImportKind.Accounts: return [$"{Count(rowCount, "account")}."];
            case ImportKind.Customers: return [$"{Count(rowCount, "customer")}."];
            case ImportKind.Suppliers: return [$"{Count(rowCount, "supplier")}."];
        }

        var items = await db.TradeDocuments.AsNoTracking().Where(d => d.ImportBatchId == batch.Id)
            .Select(d => new { d.Kind, d.ControlAccountId, d.BaseTotal }).ToListAsync(ct);
        var ledger = batch.Kind == ImportKind.OpenReceivables ? TradeLedger.Receivables : TradeLedger.Payables;
        var controls = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == company.Id && a.IsControlAccount).ToDictionaryAsync(a => a.Id, a => a.Code, ct);
        var result = new List<string>
        {
            $"{Count(items.Count(i => i.Kind == TradeDocumentKind.Invoice), ledger == TradeLedger.Receivables ? "invoice" : "bill")} and " +
            $"{Count(items.Count(i => i.Kind == TradeDocumentKind.CreditNote), "credit note")}, posted on {batch.OpeningDate:yyyy-MM-dd}.",
        };
        foreach (var group in items.GroupBy(i => i.ControlAccountId!.Value))
        {
            var net = group.Sum(i => ledger.DebitsControl(i.Kind) ? i.BaseTotal : -i.BaseTotal);
            result.Add($"Control account {controls[group.Key]}: {Side(net)} {company.BaseCurrency}.");
        }
        return result;
    }
}
