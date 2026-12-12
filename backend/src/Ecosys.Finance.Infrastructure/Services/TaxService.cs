using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services;

public sealed record CreateTaxCodeRequest(
    string Code,
    string Name,
    TaxKind Kind,
    VatTreatment? VatTreatment,
    decimal RatePercent,
    DateOnly EffectiveFrom,
    Guid? SalesAccountId,
    Guid? PurchaseAccountId,
    string? EtimsTaxType);

public sealed record UpdateTaxCodeRequest(string Name, Guid? SalesAccountId, Guid? PurchaseAccountId, string? EtimsTaxType, bool IsActive);

public sealed record AddTaxRateRequest(DateOnly EffectiveFrom, decimal RatePercent);

public sealed class TaxService(FinanceDbContext db, CompanyContext companies)
{
    public async Task<List<TaxCode>> ListAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.TaxCodes.AsNoTracking().Where(t => t.CompanyId == companyId).OrderBy(t => t.Code).ToListAsync(ct);
    }

    public async Task<TaxCode> GetAsync(Guid companyId, Guid taxCodeId, CancellationToken ct) =>
        await db.TaxCodes.SingleOrDefaultAsync(t => t.Id == taxCodeId && t.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Tax code", taxCodeId);

    /// <summary>Loads tax codes by id for document calculations; throws if any is missing.</summary>
    public async Task<Dictionary<Guid, TaxCode>> LoadAsync(Guid companyId, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        var codes = await db.TaxCodes.AsNoTracking().Where(t => t.CompanyId == companyId && wanted.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        foreach (var id in wanted.Where(id => !codes.ContainsKey(id)))
            throw new NotFoundException("Tax code", id);
        return codes;
    }

    public async Task<TaxCode> CreateAsync(Guid companyId, CreateTaxCodeRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var tax = TaxCode.Create(companyId, request.Code, request.Name, request.Kind, request.VatTreatment, request.RatePercent,
            request.EffectiveFrom, request.SalesAccountId, request.PurchaseAccountId, request.EtimsTaxType);
        if (await db.TaxCodes.AnyAsync(t => t.CompanyId == companyId && t.Code == tax.Code, ct))
            throw new ConflictException("duplicate_code", $"Tax code {tax.Code} already exists.");
        await EnsureAccountsAsync(companyId, tax, ct);

        db.TaxCodes.Add(tax);
        await db.SaveChangesAsync(ct);
        return tax;
    }

    public async Task<TaxCode> UpdateAsync(Guid companyId, Guid taxCodeId, UpdateTaxCodeRequest request, CancellationToken ct)
    {
        var tax = await GetAsync(companyId, taxCodeId, ct);
        tax.Update(request.Name, request.SalesAccountId, request.PurchaseAccountId, request.EtimsTaxType, request.IsActive);
        await EnsureAccountsAsync(companyId, tax, ct);
        await db.SaveChangesAsync(ct);
        return tax;
    }

    /// <summary>A change in legislation: a new rate from a date. Existing rates are never edited.</summary>
    public async Task<TaxCode> AddRateAsync(Guid companyId, Guid taxCodeId, AddTaxRateRequest request, CancellationToken ct)
    {
        var tax = await GetAsync(companyId, taxCodeId, ct);
        tax.AddRate(request.EffectiveFrom, request.RatePercent);
        await db.SaveChangesAsync(ct);
        return tax;
    }

    private async Task EnsureAccountsAsync(Guid companyId, TaxCode tax, CancellationToken ct)
    {
        var needsAccounts = tax.Kind != TaxKind.Vat || tax.VatTreatment == VatTreatment.Standard;
        if (needsAccounts && (tax.SalesAccountId is null || tax.PurchaseAccountId is null))
            throw new DomainException("validation", $"Tax code {tax.Code} needs both a sales-side and a purchase-side account.");

        foreach (var id in new[] { tax.SalesAccountId, tax.PurchaseAccountId }.OfType<Guid>())
        {
            var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.CompanyId == companyId, ct)
                ?? throw new NotFoundException("Account", id);
            if (!account.IsPostable || account.IsControlAccount)
                throw new DomainException("validation", $"Account {account.Code} must be postable and not a control account to hold tax.");
        }
    }
}
