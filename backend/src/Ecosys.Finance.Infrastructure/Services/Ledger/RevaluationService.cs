using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Reporting;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Ledger;

public enum RevaluationSource
{
    Receivables,
    Payables,
    Bank,
}

/// <summary>
/// One account and currency to revalue. ForeignBalance and CarryingBase are signed the natural way for the source:
/// receivables and bank balances as debits, payables as credits. Adjustment is what the base balance moves by.
/// </summary>
public sealed record RevaluationLine(
    RevaluationSource Source,
    Guid AccountId,
    string AccountCode,
    string AccountName,
    string? Name,
    string CurrencyCode,
    decimal ForeignBalance,
    decimal CarryingBase,
    decimal Rate,
    decimal RevaluedBase,
    decimal Adjustment,
    decimal GainOrLoss);

public sealed record RevaluationPreview(
    Guid CompanyId,
    string BaseCurrency,
    DateOnly AsOf,
    DateOnly ReverseOn,
    IReadOnlyList<RevaluationLine> Lines,
    decimal NetGain,
    Guid? JournalId,
    string? JournalNumber);

/// <summary>
/// Unrealised exchange differences at a period end (IAS 21): open foreign-currency receivables and payables and
/// foreign-currency bank balances are restated at the closing rate. The journal posts on the date and reverses the
/// next day, so documents keep their historical rates and realised differences are still measured from them.
/// One revaluation per company and date.
/// </summary>
public sealed class RevaluationService(
    FinanceDbContext db,
    CompanyContext companies,
    JournalLineResolver resolver,
    TradeReports trade,
    PostingEngine engine)
{
    public const string KeyPrefix = "gl:revaluation:";

    public async Task<RevaluationPreview> PreviewAsync(Guid companyId, DateOnly asOf, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var currencies = await companies.CurrenciesAsync(company, ct);
        var rates = new Dictionary<string, decimal>();
        async Task<decimal> Rate(string currency)
        {
            if (!rates.TryGetValue(currency, out var rate))
                rates[currency] = rate = await resolver.ExchangeRateAsync(company, currency, asOf, ct);
            return rate;
        }

        var lines = new List<RevaluationLine>();
        var accountIds = new HashSet<Guid>();
        var pending = new List<(RevaluationSource Source, Guid AccountId, string? Name, string Currency, decimal Foreign, decimal Carrying)>();

        foreach (var ledger in new[] { TradeLedger.Receivables, TradeLedger.Payables })
        {
            var items = await trade.SnapshotAsync(companyId, ledger, asOf, null, ct);
            foreach (var g in items.Where(i => i.CurrencyCode != company.BaseCurrency).GroupBy(i => (i.ControlAccountId, i.CurrencyCode)))
            {
                pending.Add((ledger == TradeLedger.Receivables ? RevaluationSource.Receivables : RevaluationSource.Payables,
                    g.Key.ControlAccountId, null, g.Key.CurrencyCode, g.Sum(i => i.SignedOutstanding), g.Sum(i => i.SignedBase)));
            }
        }

        var banks = await db.BankAccounts.AsNoTracking()
            .Where(b => b.CompanyId == companyId && b.CurrencyCode != company.BaseCurrency)
            .ToListAsync(ct);
        foreach (var bank in banks)
        {
            var sums = await (
                    from line in db.JournalLines
                    join journal in db.JournalEntries on line.JournalEntryId equals journal.Id
                    where journal.CompanyId == companyId && journal.Status == JournalStatus.Posted && journal.EntryDate <= asOf
                        && line.AccountId == bank.GlAccountId
                    group line by 1 into g
                    select new
                    {
                        Foreign = g.Sum(l => l.CurrencyCode == bank.CurrencyCode ? l.Debit - l.Credit : 0m),
                        Base = g.Sum(l => l.BaseDebit - l.BaseCredit),
                    })
                .SingleOrDefaultAsync(ct);
            if (sums is null) continue;
            pending.Add((RevaluationSource.Bank, bank.GlAccountId, bank.Name, bank.CurrencyCode, sums.Foreign, sums.Base));
        }

        foreach (var p in pending) accountIds.Add(p.AccountId);
        var accounts = await db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        foreach (var p in pending)
        {
            var rate = await Rate(p.Currency);
            var revalued = Money.Round(p.Foreign * rate, currencies.BaseDecimals);
            var adjustment = revalued - p.Carrying;
            if (adjustment == 0m) continue;
            // An increase is a gain on assets (receivables, bank) and a loss on liabilities (payables).
            var gain = p.Source == RevaluationSource.Payables ? -adjustment : adjustment;
            var account = accounts[p.AccountId];
            lines.Add(new RevaluationLine(p.Source, p.AccountId, account.Code, account.Name, p.Name, p.Currency, p.Foreign, p.Carrying,
                rate, revalued, adjustment, gain));
        }

        var key = Key(asOf);
        var existing = await db.JournalEntries.AsNoTracking()
            .Where(j => j.CompanyId == companyId && j.IdempotencyKey == key)
            .Select(j => new { j.Id, j.Number })
            .SingleOrDefaultAsync(ct);
        return new RevaluationPreview(companyId, company.BaseCurrency, asOf, asOf.AddDays(1),
            lines.OrderBy(l => l.Source).ThenBy(l => l.AccountCode).ThenBy(l => l.CurrencyCode).ToList(),
            lines.Sum(l => l.GainOrLoss), existing?.Id, existing?.Number);
    }

    /// <summary>Posts the revaluation journal on the date, with its reversal on the next day.</summary>
    public async Task<JournalEntry> PostAsync(Guid companyId, DateOnly asOf, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        if (company.ExchangeGainLossAccountId is not { } fxAccount)
            throw new DomainException("exchange_account_missing", "Set the company's exchange gain and loss account first.");

        JournalEntry? journal = null;
        await engine.ExecuteInTransactionAsync(async () =>
        {
            var preview = await PreviewAsync(companyId, asOf, ct);
            if (preview.JournalId is not null)
                throw new ConflictException("already_revalued", $"Balances at {asOf:yyyy-MM-dd} were already revalued (journal {preview.JournalNumber}).");
            if (preview.Lines.Count == 0)
                throw new DomainException("nothing_to_revalue", "No foreign-currency balance differs from its value at the closing rate.");

            var specs = new List<JournalLineSpec>();
            foreach (var l in preview.Lines)
            {
                // Signed as a debit to the account: payables carry credit balances, so their adjustment is negated.
                var debit = l.Source == RevaluationSource.Payables ? -l.Adjustment : l.Adjustment;
                var description = $"Revaluation of {l.CurrencyCode} {l.Source.ToString().ToLowerInvariant()} at {l.Rate}";
                specs.Add(l.Source == RevaluationSource.Bank
                    ? new JournalLineSpec(l.AccountId, Math.Max(debit, 0m), Math.Max(-debit, 0m), l.CurrencyCode, 0m, null, description, BaseOnly: true)
                    : new JournalLineSpec(l.AccountId, Math.Max(debit, 0m), Math.Max(-debit, 0m), company.BaseCurrency, 1m, null, description));
            }
            var net = preview.Lines.Sum(l => l.GainOrLoss);
            if (net != 0m)
                specs.Add(new JournalLineSpec(fxAccount, Math.Max(-net, 0m), Math.Max(net, 0m), company.BaseCurrency, 1m, null, "Unrealised exchange difference"));

            journal = await engine.PostDocumentAsync(company, new DocumentPosting("GL", $"REVAL-{asOf:yyyy-MM-dd}", Key(asOf), asOf,
                $"Unrealised exchange revaluation at {asOf:yyyy-MM-dd}", null, specs, AutoReverseOn: asOf.AddDays(1)), ct);
        }, ct);
        return journal!;
    }

    /// <summary>Revaluation journals posted for the company, newest first.</summary>
    public async Task<List<JournalEntry>> ListAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.JournalEntries.AsNoTracking()
            .Where(j => j.CompanyId == companyId && j.IdempotencyKey != null && j.IdempotencyKey.StartsWith(KeyPrefix))
            .Include(j => j.Lines.OrderBy(l => l.LineNumber))
            .OrderByDescending(j => j.EntryDate)
            .ToListAsync(ct);
    }

    private static string Key(DateOnly asOf) => $"{KeyPrefix}{asOf:yyyy-MM-dd}";
}
