using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Planning;

public sealed record AllocationRuleRequest(
    string Name,
    IReadOnlyList<Guid> SourceAccountIds,
    DimensionType TargetType,
    AllocationBasis Basis,
    IReadOnlyList<AllocationTarget> Targets,
    Guid? SourceCostCentreId = null,
    int Sequence = 10,
    string? Description = null,
    bool IsActive = true);

public sealed record AllocationPeriodRequest(DateOnly From, DateOnly To);

public sealed record UndoAllocationRequest(DateOnly? Date = null);

/// <summary>One target's share of one source account (and branch).</summary>
public sealed record AllocationShare(Guid AccountId, Guid? BranchId, Guid TargetId, decimal Amount);

public sealed record AllocationTargetShare(Guid DimensionId, string Code, string Name, decimal BasisAmount, decimal Percent, decimal Amount);

/// <summary>What a run would post: the pool on each source account and each target's share.</summary>
public sealed record AllocationPreview(Guid RuleId, string RuleName, DateOnly From, DateOnly To, decimal Pool,
    IReadOnlyList<AllocationTargetShare> Targets, IReadOnlyList<AllocationShare> Lines);

public sealed class AllocationService(FinanceDbContext db, CompanyContext companies, PostingEngine posting, ICurrentUser user, TimeProvider clock)
{
    public const string SourceSystem = "Allocation";

    public async Task<List<AllocationRule>> ListAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.AllocationRules.AsNoTracking().Where(r => r.CompanyId == companyId).OrderBy(r => r.Sequence).ThenBy(r => r.Name).ToListAsync(ct);
    }

    public async Task<AllocationRule> GetAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.AllocationRules.SingleOrDefaultAsync(r => r.Id == id && r.CompanyId == companyId, ct) ?? throw new NotFoundException("Allocation rule", id);

    public async Task<AllocationRule> CreateAsync(Guid companyId, AllocationRuleRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var rule = AllocationRule.Create(companyId, request.Name, request.Sequence, request.SourceAccountIds, request.SourceCostCentreId,
            request.TargetType, request.Basis, request.Targets, user.UserId, clock.GetUtcNow());
        rule.Update(request.Name, request.Description, request.Sequence, request.SourceAccountIds, request.SourceCostCentreId, request.TargetType,
            request.Basis, request.Targets, request.IsActive);
        await ValidateAsync(rule, ct);
        db.AllocationRules.Add(rule);
        await db.SaveChangesAsync(ct);
        return rule;
    }

    public async Task<AllocationRule> UpdateAsync(Guid companyId, Guid id, AllocationRuleRequest request, CancellationToken ct)
    {
        var rule = await GetAsync(companyId, id, ct);
        rule.Update(request.Name, request.Description, request.Sequence, request.SourceAccountIds, request.SourceCostCentreId, request.TargetType,
            request.Basis, request.Targets, request.IsActive);
        await ValidateAsync(rule, ct);
        await db.SaveChangesAsync(ct);
        return rule;
    }

    /// <summary>A rule that has run is kept for its history; deactivate it instead.</summary>
    public async Task DeleteAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var rule = await GetAsync(companyId, id, ct);
        if (await db.AllocationRuns.AnyAsync(r => r.RuleId == id, ct))
            throw new ConflictException("rule_has_runs", "This rule has posted allocations. Deactivate it instead.");
        db.AllocationRules.Remove(rule);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<AllocationRun>> RunsAsync(Guid companyId, Guid? ruleId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.AllocationRuns.AsNoTracking().Where(r => r.CompanyId == companyId && (ruleId == null || r.RuleId == ruleId))
            .OrderByDescending(r => r.RunAt).Take(500).ToListAsync(ct);
    }

    public async Task<AllocationPreview> PreviewAsync(Guid companyId, Guid id, AllocationPeriodRequest period, CancellationToken ct)
    {
        var rule = await GetAsync(companyId, id, ct);
        return await PreviewAsync(rule, period, ct);
    }

    /// <summary>Posts the rule's allocation for the period, dated its last day.</summary>
    public async Task<AllocationRun> RunAsync(Guid companyId, Guid id, AllocationPeriodRequest period, CancellationToken ct)
    {
        var rule = await GetAsync(companyId, id, ct);
        if (!rule.IsActive) throw new DomainException("rule_inactive", $"Allocation rule {rule.Name} is inactive.");
        var preview = await PreviewAsync(rule, period, ct);
        return await PostAsync(rule, preview, ct)
            ?? throw new DomainException("nothing_to_allocate", $"Nothing is left to allocate for {rule.Name} between {period.From:yyyy-MM-dd} and {period.To:yyyy-MM-dd}.");
    }

    /// <summary>Runs every active rule in sequence order, so earlier rules' results feed later ones (step-down). Rules with nothing to move are skipped.</summary>
    public async Task<List<AllocationRun>> RunAllAsync(Guid companyId, AllocationPeriodRequest period, CancellationToken ct)
    {
        var rules = await db.AllocationRules.Where(r => r.CompanyId == companyId && r.IsActive).OrderBy(r => r.Sequence).ThenBy(r => r.Name).ToListAsync(ct);
        var runs = new List<AllocationRun>();
        foreach (var rule in rules)
        {
            if (await PostAsync(rule, await PreviewAsync(rule, period, ct), ct) is { } run) runs.Add(run);
        }
        return runs;
    }

    public async Task<AllocationRun> UndoAsync(Guid companyId, Guid runId, UndoAllocationRequest request, CancellationToken ct)
    {
        var run = await db.AllocationRuns.SingleOrDefaultAsync(r => r.Id == runId && r.CompanyId == companyId, ct) ?? throw new NotFoundException("Allocation run", runId);
        if (run.ReversalJournalId is not null) throw new ConflictException("already_undone", "This allocation run has already been undone.");
        var reversal = await posting.ReverseAsync(companyId, run.JournalId!.Value, new ReverseJournalRequest(request.Date ?? run.To, "Allocation undone"), ct);
        run.Undone(reversal.Id);
        await db.SaveChangesAsync(ct);
        return run;
    }

    private async Task<AllocationRun?> PostAsync(AllocationRule rule, AllocationPreview preview, CancellationToken ct)
    {
        if (preview.Lines.Count == 0) return null;
        var run = new AllocationRun(rule, preview.From, preview.To, preview.Pool, user.UserId, clock.GetUtcNow());
        var lines = new List<JournalLineRequest>();
        foreach (var share in preview.Lines)
        {
            var (debit, credit) = share.Amount > 0 ? (share.Amount, 0m) : (0m, -share.Amount);
            // The target picks the cost up; the pool gives it away, on the same account and branch.
            lines.Add(Line(rule, share.AccountId, share.BranchId, share.TargetId, debit, credit));
            lines.Add(Line(rule, share.AccountId, share.BranchId, null, credit, debit));
        }
        var (journal, _) = await posting.PostSystemAsync(rule.CompanyId, new SystemPostingRequest($"allocation:{run.Id}", SourceSystem, rule.Name.Length > 100 ? rule.Name[..100] : rule.Name,
            preview.To, $"Overhead allocation: {rule.Name}, {preview.From:dd MMM} to {preview.To:dd MMM yyyy}", "ALLOC", lines), ct);
        run.Posted(journal.Id);
        db.AllocationRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return run;
    }

    /// <summary>A target line carries the target dimension; a pool line carries the source cost centre (or none).</summary>
    private static JournalLineRequest Line(AllocationRule rule, Guid account, Guid? branch, Guid? target, decimal debit, decimal credit)
    {
        var costCentre = rule.TargetType == DimensionType.CostCentre && target is not null ? target : rule.SourceCostCentreId;
        return new JournalLineRequest(account, debit, credit, BranchId: branch, Description: target is null ? "Overhead allocated out" : "Overhead allocated in",
            CostCentreId: costCentre,
            DepartmentId: rule.TargetType == DimensionType.Department ? target : null,
            ProjectId: rule.TargetType == DimensionType.Project ? target : null);
    }

    private async Task<AllocationPreview> PreviewAsync(AllocationRule rule, AllocationPeriodRequest period, CancellationToken ct)
    {
        if (period.From > period.To) throw new DomainException("validation", "The start date must not be after the end date.");
        var company = await companies.GetAsync(rule.CompanyId, ct);
        var currencies = await companies.CurrenciesAsync(company, ct);
        var lines = await (
                from line in db.JournalLines.AsNoTracking()
                join journal in db.JournalEntries on line.JournalEntryId equals journal.Id
                join account in db.Accounts on line.AccountId equals account.Id
                where journal.CompanyId == rule.CompanyId && journal.Status == JournalStatus.Posted && journal.EntryDate >= period.From && journal.EntryDate <= period.To
                      && journal.Type != JournalType.Closing && (account.Type == AccountType.Revenue || account.Type == AccountType.Expense)
                select new
                {
                    line.AccountId, account.Type, account.CostType, line.BranchId, line.CostCentreId, line.DepartmentId, line.ProjectId,
                    Allocation = journal.SourceSystem == SourceSystem, Net = line.BaseDebit - line.BaseCredit,
                })
            .ToListAsync(ct);
        Guid? TargetOf(Guid? costCentre, Guid? department, Guid? project) =>
            rule.TargetType switch { DimensionType.CostCentre => costCentre, DimensionType.Department => department, _ => project };

        var sources = rule.SourceAccountIds.ToHashSet();
        var pool = lines
            .Where(l => sources.Contains(l.AccountId)
                        && (rule.SourceCostCentreId is { } sc
                            ? l.CostCentreId == sc && (rule.TargetType == DimensionType.CostCentre || TargetOf(l.CostCentreId, l.DepartmentId, l.ProjectId) is null)
                            : TargetOf(l.CostCentreId, l.DepartmentId, l.ProjectId) is null))
            .GroupBy(l => (l.AccountId, l.BranchId))
            .Select(g => (g.Key.AccountId, g.Key.BranchId, Amount: g.Sum(l => l.Net)))
            .Where(p => p.Amount != 0)
            .ToList();

        var dimensions = await db.Dimensions.AsNoTracking().Where(d => d.CompanyId == rule.CompanyId && d.Type == rule.TargetType).ToDictionaryAsync(d => d.Id, ct);
        // Basis figures leave out allocations themselves, so a rerun shares the same way.
        decimal Basis(Guid target) => rule.Basis switch
        {
            AllocationBasis.Revenue => -lines.Where(l => !l.Allocation && l.Type == AccountType.Revenue && TargetOf(l.CostCentreId, l.DepartmentId, l.ProjectId) == target).Sum(l => l.Net),
            AllocationBasis.DirectCost => lines.Where(l => !l.Allocation && l.Type == AccountType.Expense && l.CostType != CostType.Overhead && !sources.Contains(l.AccountId)
                                                         && TargetOf(l.CostCentreId, l.DepartmentId, l.ProjectId) == target).Sum(l => l.Net),
            AllocationBasis.DirectLabour => lines.Where(l => !l.Allocation && l.Type == AccountType.Expense && l.CostType == CostType.Labour
                                                           && TargetOf(l.CostCentreId, l.DepartmentId, l.ProjectId) == target).Sum(l => l.Net),
            _ => 0m,
        };
        var basis = rule.Targets.Select(t => (t.DimensionId, Amount: rule.Basis == AllocationBasis.FixedPercent ? t.Percent!.Value : Math.Max(Basis(t.DimensionId), 0m))).ToList();
        var basisTotal = basis.Sum(b => b.Amount);
        var total = pool.Sum(p => p.Amount);
        if (total != 0 && basisTotal == 0)
            throw new DomainException("no_basis", $"None of the targets has any {rule.Basis switch { AllocationBasis.Revenue => "revenue", AllocationBasis.DirectLabour => "labour cost", _ => "direct cost" }} in the period to share by.");

        var shares = new List<AllocationShare>();
        foreach (var (account, branch, amount) in pool)
        {
            var left = amount;
            for (var i = 0; i < basis.Count; i++)
            {
                var part = i == basis.Count - 1 ? left : Money.Round(amount * basis[i].Amount / basisTotal, currencies.BaseDecimals);
                left -= part;
                if (part != 0) shares.Add(new AllocationShare(account, branch, basis[i].DimensionId, part));
            }
        }
        var targets = basis.Select(b => new AllocationTargetShare(b.DimensionId, dimensions.GetValueOrDefault(b.DimensionId)?.Code ?? "?",
            dimensions.GetValueOrDefault(b.DimensionId)?.Name ?? "Unknown", b.Amount, basisTotal == 0 ? 0 : Math.Round(b.Amount / basisTotal * 100, 2),
            shares.Where(s => s.TargetId == b.DimensionId).Sum(s => s.Amount))).ToList();
        return new AllocationPreview(rule.Id, rule.Name, period.From, period.To, total, targets, shares);
    }

    private async Task ValidateAsync(AllocationRule rule, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == rule.CompanyId && rule.SourceAccountIds.Contains(a.Id)).ToListAsync(ct);
        if (accounts.Count != rule.SourceAccountIds.Count) throw new NotFoundException("Account", rule.SourceAccountIds.Except(accounts.Select(a => a.Id)).First());
        if (accounts.FirstOrDefault(a => a.Type != AccountType.Expense || !a.IsPostable) is { } bad)
            throw new DomainException("validation", $"Account {bad.Code} is not a postable expense account.");

        var ids = rule.Targets.Select(t => t.DimensionId).Append(rule.SourceCostCentreId ?? Guid.Empty).ToList();
        var dims = await db.Dimensions.AsNoTracking().Where(d => d.CompanyId == rule.CompanyId && ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        foreach (var target in rule.Targets)
        {
            if (!dims.TryGetValue(target.DimensionId, out var d) || d.Type != rule.TargetType) throw new NotFoundException(rule.TargetType.ToString(), target.DimensionId);
            d.EnsureCanPost();
        }
        if (rule.SourceCostCentreId is { } source && (!dims.TryGetValue(source, out var s) || s.Type != DimensionType.CostCentre))
            throw new NotFoundException("Cost centre", source);
    }
}
