using System.Security.Cryptography;
using System.Text;
using Ecosys.Finance.Domain.Assets;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Assets;

public sealed record AssetCategoryRequest(string Code, AssetCategorySettings Settings, bool IsActive = true);

/// <summary>An asset already depreciated in another system: its depreciation to date and tax written down value.</summary>
public sealed record AssetOpeningRequest(decimal AccumulatedDepreciation, DateOnly DepreciatedThrough, int MonthsDepreciated,
    decimal? TaxWrittenDownValue = null, DateOnly? TaxValueDate = null);

/// <summary>Method, life, rate and residual value default from the category.</summary>
public sealed record FixedAssetRequest(
    Guid CategoryId,
    string Name,
    DateOnly AcquisitionDate,
    DateOnly InServiceDate,
    decimal Cost,
    string? Description = null,
    string? SerialNumber = null,
    Guid? BranchId = null,
    Guid? CostCentreId = null,
    Guid? DepartmentId = null,
    Guid? ProjectId = null,
    string? Location = null,
    string? CustodianUserId = null,
    DepreciationMethod? Method = null,
    int? UsefulLifeMonths = null,
    decimal? ReducingRatePercent = null,
    decimal? ResidualValue = null,
    Guid? SourceDocumentId = null,
    AssetOpeningRequest? Opening = null,
    string? TagNumber = null,
    IReadOnlyList<string>? Tags = null);

public sealed record AssetTagsRequest(string? TagNumber, IReadOnlyList<string>? Tags);

/// <summary>
/// OffsetAccountId: the account credited with the cost (bank, accrual, suspense). Leave it out when the cost is already
/// in the ledger, posted on a supplier bill to the category's cost account or by the opening balances import.
/// </summary>
public sealed record CapitaliseRequest(Guid? OffsetAccountId = null);

public sealed record RevalueRequest(DateOnly Date, decimal FairValue, int? RemainingLifeMonths = null, decimal? ResidualValue = null, string? Notes = null);

public sealed record ImpairRequest(DateOnly Date, decimal RecoverableAmount, string Reason);

public sealed record AssetTransferRequest(DateOnly Date, Guid? BranchId, Guid? CostCentreId, Guid? DepartmentId, Guid? ProjectId, string? Location,
    string? CustodianUserId, string? Notes = null);

/// <summary>ProceedsAccountId: where the proceeds went (bank or other receivable); not needed for a write-off with no proceeds.</summary>
public sealed record DisposeRequest(DateOnly Date, decimal Proceeds, Guid? ProceedsAccountId, string Reason);

public sealed record DepreciationLine(Guid AssetId, string Number, string Name, string Category, decimal Amount, int Months);

public sealed record DepreciationPreview(DateOnly MonthEnd, IReadOnlyList<DepreciationLine> Lines, decimal Total);

public sealed record DepreciationRun(DateOnly MonthEnd, Guid JournalId, string JournalNumber, int Assets, decimal Total);

public sealed class FixedAssetService(
    FinanceDbContext db,
    CompanyContext companies,
    PostingEngine posting,
    DocumentNumbering numbering,
    ICurrentUser user,
    TimeProvider clock)
{
    public const string SourceSystem = "FA";
    public const string NumberSeries = "FA";

    // ---- Categories

    public async Task<List<AssetCategory>> CategoriesAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.AssetCategories.AsNoTracking().Where(c => c.CompanyId == companyId).OrderBy(c => c.Code).ToListAsync(ct);
    }

    public async Task<AssetCategory> CreateCategoryAsync(Guid companyId, AssetCategoryRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        await ValidateAccountsAsync(companyId, request.Settings, ct);
        var category = AssetCategory.Create(companyId, request.Code, request.Settings);
        if (!request.IsActive) category.Update(request.Settings, false);
        if (await db.AssetCategories.AnyAsync(c => c.CompanyId == companyId && c.Code == category.Code, ct))
            throw new ConflictException("duplicate_code", $"Asset category {category.Code} already exists.");
        db.AssetCategories.Add(category);
        await db.SaveChangesAsync(ct);
        return category;
    }

    public async Task<AssetCategory> UpdateCategoryAsync(Guid companyId, Guid id, AssetCategoryRequest request, CancellationToken ct)
    {
        var category = await db.AssetCategories.SingleOrDefaultAsync(c => c.Id == id && c.CompanyId == companyId, ct) ?? throw new NotFoundException("Asset category", id);
        await ValidateAccountsAsync(companyId, request.Settings, ct);
        // Accounts that hold the balances of capitalised assets cannot move without a reclassification journal.
        if ((category.CostAccountId != request.Settings.CostAccountId || category.AccumulatedDepreciationAccountId != request.Settings.AccumulatedDepreciationAccountId)
            && await db.FixedAssets.AnyAsync(a => a.CategoryId == id && a.Status != AssetStatus.Draft, ct))
            throw new DomainException("category_in_use", "The cost and accumulated depreciation accounts cannot change while the category has capitalised assets.");
        category.Update(request.Settings, request.IsActive);
        await db.SaveChangesAsync(ct);
        return category;
    }

    private async Task ValidateAccountsAsync(Guid companyId, AssetCategorySettings s, CancellationToken ct)
    {
        var ids = new[] { s.CostAccountId, s.AccumulatedDepreciationAccountId, s.DepreciationExpenseAccountId, s.DisposalAccountId, s.ImpairmentAccountId }
            .Concat(s.RevaluationSurplusAccountId is { } r ? [r] : []).Distinct().ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == companyId && ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        Account Get(Guid id, string role) => accounts.TryGetValue(id, out var a) ? a : throw new NotFoundException($"{role} account", id);
        void Expect(Guid id, string role, params AccountType[] types)
        {
            var a = Get(id, role);
            if (!types.Contains(a.Type)) throw new DomainException("validation", $"The {role} account must be {string.Join(" or ", types).ToLowerInvariant()}; {a.Code} is {a.Type.ToString().ToLowerInvariant()}.");
            if (!a.IsPostable || a.IsControlAccount) throw new DomainException("validation", $"The {role} account {a.Code} must be a postable, non-control account.");
        }
        Expect(s.CostAccountId, "cost", AccountType.Asset);
        Expect(s.AccumulatedDepreciationAccountId, "accumulated depreciation", AccountType.Asset);
        Expect(s.DepreciationExpenseAccountId, "depreciation expense", AccountType.Expense);
        Expect(s.DisposalAccountId, "disposal gain or loss", AccountType.Revenue, AccountType.Expense);
        Expect(s.ImpairmentAccountId, "impairment", AccountType.Expense);
        if (s.RevaluationSurplusAccountId is { } surplus) Expect(surplus, "revaluation surplus", AccountType.Equity);
        if (s.CostAccountId == s.AccumulatedDepreciationAccountId)
            throw new DomainException("validation", "Use separate cost and accumulated depreciation accounts.");
    }

    // ---- Register

    public async Task<List<FixedAsset>> ListAsync(Guid companyId, AssetStatus? status, Guid? categoryId, CancellationToken ct, string? tag = null)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.FixedAssets.AsNoTracking().Where(a => a.CompanyId == companyId);
        if (status is { } s) query = query.Where(a => a.Status == s);
        if (categoryId is { } c) query = query.Where(a => a.CategoryId == c);
        if (!string.IsNullOrWhiteSpace(tag))
        {
            var t = tag.Trim();
            query = query.Where(a => a.TagNumber == t || a.Tags.Contains(t));
        }
        return await query.OrderBy(a => a.Number == null).ThenBy(a => a.Number).ThenBy(a => a.CreatedAt).Take(5000).ToListAsync(ct);
    }

    /// <summary>For scanning: the asset carrying a tag number.</summary>
    public async Task<FixedAsset> ByTagAsync(Guid companyId, string tagNumber, CancellationToken ct) =>
        await db.FixedAssets.AsNoTracking().SingleOrDefaultAsync(a => a.CompanyId == companyId && a.TagNumber == tagNumber.Trim(), ct)
        ?? throw new NotFoundException("Fixed asset with tag", tagNumber);

    public async Task<FixedAsset> SetTagsAsync(Guid companyId, Guid id, AssetTagsRequest request, CancellationToken ct)
    {
        var asset = await GetAsync(companyId, id, ct);
        asset.SetTags(request.TagNumber, request.Tags);
        await EnsureUniqueTagAsync(asset, ct);
        await db.SaveChangesAsync(ct);
        return asset;
    }

    private async Task EnsureUniqueTagAsync(FixedAsset asset, CancellationToken ct)
    {
        if (asset.TagNumber is { } tag && await db.FixedAssets.AnyAsync(a => a.CompanyId == asset.CompanyId && a.Id != asset.Id && a.TagNumber == tag, ct))
            throw new ConflictException("duplicate_tag", $"Tag {tag} is already on another asset.");
    }

    public async Task<FixedAsset> GetAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.FixedAssets.SingleOrDefaultAsync(a => a.Id == id && a.CompanyId == companyId, ct) ?? throw new NotFoundException("Fixed asset", id);

    public async Task<List<AssetEvent>> HistoryAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        await GetAsync(companyId, id, ct);
        return await db.AssetEvents.AsNoTracking().Where(e => e.AssetId == id).OrderBy(e => e.Date).ThenBy(e => e.CreatedAt).ToListAsync(ct);
    }

    public async Task<FixedAsset> RegisterAsync(Guid companyId, FixedAssetRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var category = await CategoryAsync(companyId, request.CategoryId, ct);
        await ValidateLocationAsync(companyId, Location(request), ct);
        var asset = FixedAsset.Register(companyId, category, request.Name, request.Description, request.SerialNumber, request.AcquisitionDate,
            request.InServiceDate, request.Cost, (await companies.CurrenciesAsync(company, ct)).BaseDecimals, Location(request),
            request.Method, request.UsefulLifeMonths, request.ReducingRatePercent, request.ResidualValue, user.UserId, clock.GetUtcNow());
        await ApplyExtrasAsync(companyId, asset, request, ct);
        db.FixedAssets.Add(asset);
        await db.SaveChangesAsync(ct);
        return asset;
    }

    public async Task<FixedAsset> UpdateAsync(Guid companyId, Guid id, FixedAssetRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var asset = await GetAsync(companyId, id, ct);
        var category = await CategoryAsync(companyId, request.CategoryId, ct);
        await ValidateLocationAsync(companyId, Location(request), ct);
        asset.UpdateDraft(category, request.Name, request.Description, request.SerialNumber, request.AcquisitionDate, request.InServiceDate,
            request.Cost, (await companies.CurrenciesAsync(company, ct)).BaseDecimals, Location(request), request.Method, request.UsefulLifeMonths,
            request.ReducingRatePercent, request.ResidualValue);
        await ApplyExtrasAsync(companyId, asset, request, ct);
        await db.SaveChangesAsync(ct);
        return asset;
    }

    private async Task ApplyExtrasAsync(Guid companyId, FixedAsset asset, FixedAssetRequest request, CancellationToken ct)
    {
        if (request.SourceDocumentId is { } doc && !await db.TradeDocuments.AnyAsync(d => d.Id == doc && d.CompanyId == companyId, ct))
            throw new NotFoundException("Document", doc);
        asset.LinkSourceDocument(request.SourceDocumentId);
        asset.SetTags(request.TagNumber, request.Tags);
        await EnsureUniqueTagAsync(asset, ct);
        if (request.Opening is { } o)
            asset.SetOpeningPosition(o.AccumulatedDepreciation, o.DepreciatedThrough, o.MonthsDepreciated, o.TaxWrittenDownValue, o.TaxValueDate);
    }

    public async Task DeleteAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var asset = await GetAsync(companyId, id, ct);
        if (asset.Status != AssetStatus.Draft) throw new DomainException("asset_state", "Only a draft asset can be deleted; dispose of a capitalised one.");
        db.FixedAssets.Remove(asset);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Adds the asset to the register with its number, posting the cost when an offset account is given.</summary>
    public async Task<FixedAsset> CapitaliseAsync(Guid companyId, Guid id, CapitaliseRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var asset = await GetAsync(companyId, id, ct);
        var category = await CategoryAsync(companyId, asset.CategoryId, ct);
        if (asset.Status != AssetStatus.Draft) throw new DomainException("asset_state", "The asset is already capitalised.");
        var today = BusinessDate.Today(clock);

        await posting.ExecuteInTransactionAsync(async () =>
        {
            var number = await numbering.NextAsync(company.TenantId, companyId, today, NumberSeries, ct);
            Guid? journalId = null;
            if (request.OffsetAccountId is { } offset)
            {
                var lines = new List<JournalLineSpec>();
                Add(lines, company, category.CostAccountId, asset.Cost, asset.CurrentLocation, $"{number} {asset.Name}");
                Add(lines, company, offset, -asset.Cost, asset.CurrentLocation, $"{number} {asset.Name}");
                var journal = await posting.PostDocumentAsync(company, new DocumentPosting(SourceSystem, number, $"fa:acquisition:{asset.Id}",
                    asset.AcquisitionDate, $"Acquisition of {number} {asset.Name}", number, lines), ct);
                journalId = journal.Id;
            }
            asset.Capitalise(number, journalId);
            db.AssetEvents.Add(new AssetEvent(companyId, asset.Id, AssetEventType.Acquisition, asset.AcquisitionDate, asset.Cost,
                asset.AccumulatedDepreciation, 0m, 0m, journalId, journalId is null ? "Cost already in the ledger" : null, user.UserId, clock.GetUtcNow()));
            await db.SaveChangesAsync(ct);
        }, ct);
        return asset;
    }

    // ---- Depreciation

    public async Task<DepreciationPreview> PreviewDepreciationAsync(Guid companyId, DateOnly monthEnd, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        EnsureMonthEnd(monthEnd);
        var decimals = (await companies.CurrenciesAsync(company, ct)).BaseDecimals;
        var assets = await DueAsync(companyId, monthEnd, tracked: false, ct);
        var categories = await db.AssetCategories.AsNoTracking().Where(c => c.CompanyId == companyId).ToDictionaryAsync(c => c.Id, ct);
        var lines = new List<DepreciationLine>();
        foreach (var asset in assets)
        {
            var charges = asset.Depreciate(monthEnd, decimals);
            if (charges.Count > 0)
                lines.Add(new DepreciationLine(asset.Id, asset.Number!, asset.Name, categories[asset.CategoryId].Code, charges.Sum(c => c.Amount), charges.Count));
        }
        return new DepreciationPreview(monthEnd, lines, lines.Sum(l => l.Amount));
    }

    /// <summary>
    /// Posts depreciation through the month end for every active asset, catching up months an asset missed (for example
    /// one capitalised late), in one journal dated at the month end.
    /// </summary>
    public async Task<DepreciationRun> RunDepreciationAsync(Guid companyId, DateOnly monthEnd, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        EnsureMonthEnd(monthEnd);
        var decimals = (await companies.CurrenciesAsync(company, ct)).BaseDecimals;
        DepreciationRun? run = null;
        await posting.ExecuteInTransactionAsync(async () =>
        {
            var assets = await DueAsync(companyId, monthEnd, tracked: true, ct);
            var categories = await db.AssetCategories.AsNoTracking().Where(c => c.CompanyId == companyId).ToDictionaryAsync(c => c.Id, ct);
            var key = $"fa:depreciation:{monthEnd:yyyy-MM}:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                string.Join(",", assets.Select(a => $"{a.Id}:{a.DepreciatedThrough}")))))[..16];
            var lines = new List<JournalLineSpec>();
            var charged = new List<(FixedAsset Asset, decimal Amount, int Months)>();
            foreach (var asset in assets)
            {
                var charges = asset.Depreciate(monthEnd, decimals);
                var total = charges.Sum(c => c.Amount);
                if (total == 0) continue;
                charged.Add((asset, total, charges.Count));
                DepreciationLines(lines, company, categories[asset.CategoryId], asset, total, charges.Count == 1 ? null : $"{charges.Count} months");
            }
            if (charged.Count == 0) throw new DomainException("nothing_to_depreciate", $"Every active asset is already depreciated through {monthEnd:yyyy-MM-dd}.");

            var journal = await posting.PostDocumentAsync(company, new DocumentPosting(SourceSystem, $"DEP-{monthEnd:yyyy-MM}", key, monthEnd,
                $"Depreciation for {monthEnd:MMMM yyyy}", $"DEP-{monthEnd:yyyy-MM}", Consolidate(lines)), ct);
            foreach (var (asset, amount, months) in charged)
            {
                db.AssetEvents.Add(new AssetEvent(companyId, asset.Id, AssetEventType.Depreciation, monthEnd, 0m, amount, 0m, 0m, journal.Id,
                    months == 1 ? null : $"{months} months", user.UserId, clock.GetUtcNow()));
            }
            await db.SaveChangesAsync(ct);
            run = new DepreciationRun(monthEnd, journal.Id, journal.Number!, charged.Count, charged.Sum(c => c.Amount));
        }, ct);
        return run!;
    }

    /// <summary>Depreciation journals posted, newest first.</summary>
    public async Task<List<JournalEntry>> DepreciationJournalsAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.JournalEntries.AsNoTracking()
            .Where(j => j.CompanyId == companyId && j.IdempotencyKey != null && j.IdempotencyKey.StartsWith("fa:depreciation:"))
            .OrderByDescending(j => j.EntryDate).ThenByDescending(j => j.PostedAt).Take(120).ToListAsync(ct);
    }

    private async Task<List<FixedAsset>> DueAsync(Guid companyId, DateOnly monthEnd, bool tracked, CancellationToken ct)
    {
        var query = db.FixedAssets.Where(a => a.CompanyId == companyId && a.Status == AssetStatus.Active && a.Method != DepreciationMethod.None
                                              && a.InServiceDate <= monthEnd && (a.DepreciatedThrough == null || a.DepreciatedThrough < monthEnd));
        if (!tracked) query = query.AsNoTracking();
        return await query.OrderBy(a => a.Number).ToListAsync(ct);
    }

    // ---- Revaluation, impairment, transfer, disposal

    public async Task<FixedAsset> RevalueAsync(Guid companyId, Guid id, RevalueRequest request, CancellationToken ct) =>
        await ChangeAsync(companyId, id, request.Date, ct, (company, category, asset, lines, decimals) =>
        {
            if (category.RevaluationSurplusAccountId is not { } surplusAccount)
                throw new DomainException("revaluation_account_missing", $"Set the revaluation surplus account on category {category.Code} first.");
            if (!Money.HasAtMostDecimals(request.FairValue, decimals)) throw new DomainException("validation", $"Fair value has at most {decimals} decimals.");
            var (depreciation, impairment) = (asset.AccumulatedDepreciation, asset.AccumulatedImpairment);
            var r = asset.Revalue(request.FairValue, request.RemainingLifeMonths, request.ResidualValue);
            var text = $"Revaluation of {asset.Number} to {request.FairValue:N2}";
            // Eliminate accumulated depreciation and impairment against cost, then restate cost to fair value.
            Add(lines, company, category.AccumulatedDepreciationAccountId, r.Eliminated, asset.CurrentLocation, text);
            Add(lines, company, category.CostAccountId, r.Change - r.Eliminated, asset.CurrentLocation, text);
            Add(lines, company, surplusAccount, -r.ToSurplus, asset.CurrentLocation, text);
            Add(lines, company, category.ImpairmentAccountId, -r.ToProfit, asset.CurrentLocation, text);
            return (AssetEventType.Revaluation, r.Change - r.Eliminated, -depreciation, -impairment, r.ToSurplus, request.Notes, "Revaluation");
        });

    public async Task<FixedAsset> ImpairAsync(Guid companyId, Guid id, ImpairRequest request, CancellationToken ct) =>
        await ChangeAsync(companyId, id, request.Date, ct, (company, category, asset, lines, decimals) =>
        {
            if (!Money.HasAtMostDecimals(request.RecoverableAmount, decimals)) throw new DomainException("validation", $"Amount has at most {decimals} decimals.");
            if (string.IsNullOrWhiteSpace(request.Reason)) throw new DomainException("validation", "Give a reason.");
            var (fromSurplus, toProfit) = asset.Impair(request.RecoverableAmount);
            if (fromSurplus > 0 && category.RevaluationSurplusAccountId is null)
                throw new DomainException("revaluation_account_missing", $"Set the revaluation surplus account on category {category.Code} first.");
            var text = $"Impairment of {asset.Number}: {request.Reason}";
            if (fromSurplus > 0) Add(lines, company, category.RevaluationSurplusAccountId!.Value, fromSurplus, asset.CurrentLocation, text);
            Add(lines, company, category.ImpairmentAccountId, toProfit, asset.CurrentLocation, text);
            Add(lines, company, category.AccumulatedDepreciationAccountId, -(fromSurplus + toProfit), asset.CurrentLocation, text);
            return (AssetEventType.Impairment, 0m, 0m, fromSurplus + toProfit, -fromSurplus, request.Reason, "Impairment");
        });

    /// <summary>Moves an asset to another branch, cost centre, location or custodian; the ledger balances follow it.</summary>
    public async Task<FixedAsset> TransferAsync(Guid companyId, Guid id, AssetTransferRequest request, CancellationToken ct)
    {
        var to = new AssetLocation(request.BranchId, request.CostCentreId, request.DepartmentId, request.ProjectId, request.Location, request.CustodianUserId);
        await ValidateLocationAsync(companyId, to, ct);
        var current = await GetAsync(companyId, id, ct);
        if (current.Status == AssetStatus.Draft)
        {
            current.Transfer(to);
            await db.SaveChangesAsync(ct);
            return current;
        }
        return await ChangeAsync(companyId, id, request.Date, ct, (company, category, asset, lines, _) =>
        {
            var from = asset.CurrentLocation;
            var moves = from.BranchId != to.BranchId || from.CostCentreId != to.CostCentreId || from.DepartmentId != to.DepartmentId || from.ProjectId != to.ProjectId;
            asset.Transfer(to);
            if (moves)
            {
                var text = $"Transfer of {asset.Number}";
                var depreciation = asset.AccumulatedDepreciation + asset.AccumulatedImpairment;
                Add(lines, company, category.CostAccountId, asset.Cost, to, text);
                Add(lines, company, category.CostAccountId, -asset.Cost, from, text);
                Add(lines, company, category.AccumulatedDepreciationAccountId, depreciation, from, text);
                Add(lines, company, category.AccumulatedDepreciationAccountId, -depreciation, to, text);
            }
            var notes = string.Join("; ", new[] { request.Notes, from.Location != to.Location ? $"to {to.Location ?? "(none)"}" : null,
                from.CustodianUserId != to.CustodianUserId ? $"custodian {to.CustodianUserId ?? "(none)"}" : null }.OfType<string>());
            return (AssetEventType.Transfer, 0m, 0m, 0m, 0m, notes.Length == 0 ? null : notes, "Transfer");
        }, catchUp: false);
    }

    /// <summary>
    /// Sells or writes off the asset. Depreciation is charged through the end of the month before disposal; the
    /// revaluation surplus is transferred to retained earnings (IAS 16.41).
    /// </summary>
    public async Task<FixedAsset> DisposeAsync(Guid companyId, Guid id, DisposeRequest request, CancellationToken ct) =>
        await ChangeAsync(companyId, id, request.Date, ct, (company, category, asset, lines, decimals) =>
        {
            if (string.IsNullOrWhiteSpace(request.Reason)) throw new DomainException("validation", "Give a reason.");
            if (!Money.HasAtMostDecimals(request.Proceeds, decimals)) throw new DomainException("validation", $"Proceeds have at most {decimals} decimals.");
            if (request.Proceeds > 0 && request.ProceedsAccountId is null) throw new DomainException("validation", "Give the account that received the proceeds.");
            var (cost, depreciation, impairment, surplus) = (asset.Cost, asset.AccumulatedDepreciation, asset.AccumulatedImpairment, asset.RevaluationSurplus);
            var gain = asset.Dispose(request.Date, request.Proceeds);
            var text = $"Disposal of {asset.Number}: {request.Reason}";
            var at = asset.CurrentLocation;
            Add(lines, company, category.AccumulatedDepreciationAccountId, depreciation + impairment, at, text);
            if (request.Proceeds > 0) Add(lines, company, request.ProceedsAccountId!.Value, request.Proceeds, at, text);
            Add(lines, company, category.CostAccountId, -cost, at, text);
            Add(lines, company, category.DisposalAccountId, -gain, at, gain >= 0 ? $"Gain on {text}" : $"Loss on {text}");
            if (surplus != 0)
            {
                if (category.RevaluationSurplusAccountId is not { } surplusAccount || company.RetainedEarningsAccountId is not { } retained)
                    throw new DomainException("validation", "Set the revaluation surplus and retained earnings accounts first.");
                Add(lines, company, surplusAccount, surplus, at, $"Surplus realised on {asset.Number}");
                Add(lines, company, retained, -surplus, at, $"Surplus realised on {asset.Number}");
            }
            return (AssetEventType.Disposal, -cost, -depreciation, -impairment, -surplus, request.Reason, "Disposal");
        }, depreciateThrough: new DateOnly(request.Date.Year, request.Date.Month, 1).AddDays(-1));

    private delegate (AssetEventType Type, decimal Cost, decimal Depreciation, decimal Impairment, decimal Surplus, string? Notes, string Label) Change(
        Company company, AssetCategory category, FixedAsset asset, List<JournalLineSpec> lines, int decimals);

    /// <summary>
    /// Applies a change in one journal, first catching up depreciation: through the month end before the date for
    /// a disposal, otherwise through the month end on or before the date.
    /// </summary>
    private async Task<FixedAsset> ChangeAsync(Guid companyId, Guid id, DateOnly date, CancellationToken ct, Change change, bool catchUp = true,
        DateOnly? depreciateThrough = null)
    {
        var company = await companies.GetAsync(companyId, ct);
        var decimals = (await companies.CurrenciesAsync(company, ct)).BaseDecimals;
        var asset = await GetAsync(companyId, id, ct);
        var category = await CategoryAsync(companyId, asset.CategoryId, ct);
        if (asset.Status == AssetStatus.Disposed) throw new DomainException("asset_disposed", $"{asset.Number} has been disposed of.");
        if (asset.Status != AssetStatus.Active) throw new DomainException("asset_state", "Capitalise the asset first.");
        if (date < asset.InServiceDate) throw new DomainException("validation", "The date is before the asset came into use.");
        if (asset.DepreciatedThrough is { } done && date < done && catchUp)
            throw new DomainException("validation", $"{asset.Number} is depreciated through {done:yyyy-MM-dd}; date the change on or after that.");

        await posting.ExecuteInTransactionAsync(async () =>
        {
            var lines = new List<JournalLineSpec>();
            var now = clock.GetUtcNow();
            decimal caughtUp = 0;
            var through = depreciateThrough ?? (FixedAsset.MonthEnd(date) == date ? date : new DateOnly(date.Year, date.Month, 1).AddDays(-1));
            if (catchUp && asset.Method != DepreciationMethod.None)
            {
                if (through >= asset.DepreciationStart)
                {
                    caughtUp = asset.Depreciate(through, decimals).Sum(c => c.Amount);
                    if (caughtUp > 0) DepreciationLines(lines, company, category, asset, caughtUp, "to date");
                }
            }
            var (type, cost, depreciation, impairment, surplus, notes, label) = change(company, category, asset, lines, decimals);

            Guid? journalId = null;
            var consolidated = Consolidate(lines);
            if (consolidated.Count > 0)
            {
                var journal = await posting.PostDocumentAsync(company, new DocumentPosting(SourceSystem, asset.Number!,
                    $"fa:{type.ToString().ToLowerInvariant()}:{asset.Id}:{date:yyyyMMdd}:{asset.Version}", date, $"{label} of {asset.Number} {asset.Name}",
                    asset.Number, consolidated), ct);
                journalId = journal.Id;
            }
            if (caughtUp > 0)
                db.AssetEvents.Add(new AssetEvent(companyId, asset.Id, AssetEventType.Depreciation, through, 0m, caughtUp, 0m, 0m, journalId, $"Charged with {label.ToLowerInvariant()}", user.UserId, now));
            db.AssetEvents.Add(new AssetEvent(companyId, asset.Id, type, date, cost, depreciation, impairment, surplus, journalId, notes, user.UserId, now));
            await db.SaveChangesAsync(ct);
        }, ct);
        return asset;
    }

    // ---- Helpers

    private static void DepreciationLines(List<JournalLineSpec> lines, Company company, AssetCategory category, FixedAsset asset, decimal amount, string? note)
    {
        var text = $"Depreciation {asset.Number}{(note is null ? "" : $" ({note})")}";
        Add(lines, company, category.DepreciationExpenseAccountId, amount, asset.CurrentLocation, text);
        Add(lines, company, category.AccumulatedDepreciationAccountId, -amount, asset.CurrentLocation, text);
    }

    /// <summary>A line in the base currency: positive is a debit, negative a credit, zero adds nothing.</summary>
    private static void Add(List<JournalLineSpec> lines, Company company, Guid accountId, decimal amount, AssetLocation at, string description)
    {
        if (amount == 0) return;
        lines.Add(new JournalLineSpec(accountId, Math.Max(amount, 0), Math.Max(-amount, 0), company.BaseCurrency, 1m, at.BranchId, description, false,
            new LineDimensions(at.CostCentreId, at.DepartmentId, at.ProjectId)));
    }

    /// <summary>Nets lines on the same account and location, so a run over many assets stays readable.</summary>
    private static List<JournalLineSpec> Consolidate(List<JournalLineSpec> lines)
    {
        if (lines.Count <= 40) return lines.Where(l => l.Debit != l.Credit).ToList();
        return lines.GroupBy(l => (l.AccountId, l.BranchId, l.Dimensions))
            .Select(g =>
            {
                var net = g.Sum(l => l.Debit - l.Credit);
                var first = g.First();
                return first with { Debit = Math.Max(net, 0), Credit = Math.Max(-net, 0), Description = g.Count() == 1 ? first.Description : $"{first.Description?.Split(' ')[0]} ({g.Count()} assets)" };
            })
            .Where(l => l.Debit != l.Credit).ToList();
    }

    private static AssetLocation Location(FixedAssetRequest r) =>
        new(r.BranchId, r.CostCentreId, r.DepartmentId, r.ProjectId, r.Location, r.CustodianUserId);

    private async Task ValidateLocationAsync(Guid companyId, AssetLocation l, CancellationToken ct)
    {
        if (l.BranchId is { } b && !await db.Branches.AnyAsync(x => x.Id == b && x.CompanyId == companyId, ct)) throw new NotFoundException("Branch", b);
        async Task Dim(Guid? id, Domain.Dimensions.DimensionType type)
        {
            if (id is { } d && !await db.Dimensions.AnyAsync(x => x.Id == d && x.CompanyId == companyId && x.Type == type, ct))
                throw new NotFoundException(type.ToString(), d);
        }
        await Dim(l.CostCentreId, Domain.Dimensions.DimensionType.CostCentre);
        await Dim(l.DepartmentId, Domain.Dimensions.DimensionType.Department);
        await Dim(l.ProjectId, Domain.Dimensions.DimensionType.Project);
    }

    internal async Task<AssetCategory> CategoryAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.AssetCategories.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Asset category", id);

    private static void EnsureMonthEnd(DateOnly date)
    {
        if (FixedAsset.MonthEnd(date) != date) throw new DomainException("validation", "Depreciation runs to a month end.");
    }
}
