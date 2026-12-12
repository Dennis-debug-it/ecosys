using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Trade;

/// <summary>Customers and suppliers, and the maker-checker flow for supplier bank details.</summary>
public sealed class PartyService(FinanceDbContext db, CompanyContext companies, ICurrentUser user, TimeProvider clock)
{
    public const int DefaultPaymentTermsDays = 30;

    public async Task<List<Party>> ListAsync(Guid companyId, TradeLedger ledger, string? search, bool includeInactive, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.Parties.AsNoTracking().Where(p => p.CompanyId == companyId && p.Ledger == ledger);
        if (!includeInactive) query = query.Where(p => p.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim().Replace("%", "\\%").Replace("_", "\\_")}%";
            query = query.Where(p => EF.Functions.ILike(p.Code, pattern) || EF.Functions.ILike(p.Name, pattern)
                || (p.TaxPin != null && EF.Functions.ILike(p.TaxPin, pattern)));
        }
        return await query.OrderBy(p => p.Code).Take(500).ToListAsync(ct);
    }

    public async Task<Party> GetAsync(Guid companyId, TradeLedger ledger, Guid partyId, CancellationToken ct) =>
        await db.Parties.SingleOrDefaultAsync(p => p.Id == partyId && p.CompanyId == companyId && p.Ledger == ledger, ct)
        ?? throw new NotFoundException(ledger.PartyName(), partyId);

    public async Task<Party> CreateAsync(Guid companyId, TradeLedger ledger, CreatePartyRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var currency = string.IsNullOrWhiteSpace(request.CurrencyCode) ? company.BaseCurrency : request.CurrencyCode.Trim().ToUpperInvariant();
        if (!await db.Currencies.AnyAsync(c => c.Code == currency, ct))
            throw new DomainException("unknown_currency", $"Currency {currency} is not set up.");

        var control = request.ControlAccountId ?? DefaultControl(company, ledger);
        var party = Party.Create(companyId, ledger, request.Code, request.Name, currency, control, request.PaymentTermsDays ?? DefaultPaymentTermsDays);
        party.Update(party.Name, request.TaxPin, request.Email, request.Phone, request.Address, party.PaymentTermsDays, control,
            request.CreditLimit, request.WithholdingVatTaxCodeId, request.WithholdingIncomeTaxCodeId, isActive: true);
        party.LinkExternal(request.ExternalSystem, request.ExternalId);
        await ValidateAsync(companyId, party, ct);

        if (await db.Parties.AnyAsync(p => p.CompanyId == companyId && p.Ledger == ledger && p.Code == party.Code, ct))
            throw new ConflictException("duplicate_code", $"{ledger.PartyName()} {party.Code} already exists.");
        if (party.ExternalSystem is not null && await db.Parties.AnyAsync(p => p.CompanyId == companyId && p.Ledger == ledger
                && p.ExternalSystem == party.ExternalSystem && p.ExternalId == party.ExternalId, ct))
            throw new ConflictException("duplicate_external_id", $"{ledger.PartyName()} {party.ExternalSystem}/{party.ExternalId} is already linked.");

        db.Parties.Add(party);
        await db.SaveChangesAsync(ct);
        return party;
    }

    public async Task<Party> UpdateAsync(Guid companyId, TradeLedger ledger, Guid partyId, UpdatePartyRequest request, CancellationToken ct)
    {
        var party = await GetAsync(companyId, ledger, partyId, ct);
        party.Update(request.Name, request.TaxPin, request.Email, request.Phone, request.Address, request.PaymentTermsDays,
            request.ControlAccountId, request.CreditLimit, request.WithholdingVatTaxCodeId, request.WithholdingIncomeTaxCodeId, request.IsActive);
        await ValidateAsync(companyId, party, ct);
        await db.SaveChangesAsync(ct);
        return party;
    }

    public async Task<List<BankDetailChange>> ListBankChangesAsync(Guid companyId, Guid supplierId, CancellationToken ct)
    {
        await GetAsync(companyId, TradeLedger.Payables, supplierId, ct);
        return await db.BankDetailChanges.AsNoTracking().Where(c => c.PartyId == supplierId).OrderByDescending(c => c.RequestedAt).ToListAsync(ct);
    }

    public async Task<BankDetailChange> RequestBankChangeAsync(Guid companyId, Guid supplierId, BankDetailChangeRequest request, CancellationToken ct)
    {
        var supplier = await GetAsync(companyId, TradeLedger.Payables, supplierId, ct);
        if (await db.BankDetailChanges.AnyAsync(c => c.PartyId == supplierId && c.ApprovedBy == null, ct))
            throw new ConflictException("pending_change", $"Supplier {supplier.Code} already has a bank detail change awaiting approval.");
        var change = BankDetailChange.Request(supplier, request.BankName, request.BankAccountName, request.BankAccountNumber,
            request.BankBranchCode, user.UserId, clock.GetUtcNow());
        db.BankDetailChanges.Add(change);
        await db.SaveChangesAsync(ct);
        return change;
    }

    public async Task<BankDetailChange> ApproveBankChangeAsync(Guid companyId, Guid supplierId, Guid changeId, CancellationToken ct)
    {
        var supplier = await GetAsync(companyId, TradeLedger.Payables, supplierId, ct);
        var change = await db.BankDetailChanges.SingleOrDefaultAsync(c => c.Id == changeId && c.PartyId == supplierId, ct)
            ?? throw new NotFoundException("Bank detail change", changeId);
        change.Approve(supplier, user.UserId, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return change;
    }

    public async Task RejectBankChangeAsync(Guid companyId, Guid supplierId, Guid changeId, CancellationToken ct)
    {
        await GetAsync(companyId, TradeLedger.Payables, supplierId, ct);
        var change = await db.BankDetailChanges.SingleOrDefaultAsync(c => c.Id == changeId && c.PartyId == supplierId, ct)
            ?? throw new NotFoundException("Bank detail change", changeId);
        if (change.ApprovedBy is not null)
            throw new DomainException("already_approved", "An approved change cannot be rejected. Request a new change instead.");
        db.BankDetailChanges.Remove(change);
        await db.SaveChangesAsync(ct);
    }

    private static Guid DefaultControl(Company company, TradeLedger ledger) =>
        (ledger == TradeLedger.Receivables ? company.ReceivablesAccountId : company.PayablesAccountId)
        ?? throw new DomainException("control_account_missing",
            $"Give a control account, or set the company's default {(ledger == TradeLedger.Receivables ? "receivables" : "payables")} account.");

    private async Task ValidateAsync(Guid companyId, Party party, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == party.ControlAccountId && a.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Account", party.ControlAccountId);
        var expected = party.Ledger == TradeLedger.Receivables ? AccountType.Asset : AccountType.Liability;
        if (!account.IsControlAccount || !account.IsPostable || !account.IsActive || account.Type != expected)
            throw new DomainException("validation", $"Account {account.Code} must be an active, postable {expected.ToString().ToLowerInvariant()} control account.");
        if (account.CurrencyCode is not null && account.CurrencyCode != party.CurrencyCode)
            throw new DomainException("validation", $"Control account {account.Code} only accepts {account.CurrencyCode}.");

        await EnsureTaxAsync(companyId, party.WithholdingVatTaxCodeId, TaxKind.WithholdingVat, ct);
        await EnsureTaxAsync(companyId, party.WithholdingIncomeTaxCodeId, TaxKind.WithholdingIncomeTax, ct);
    }

    private async Task EnsureTaxAsync(Guid companyId, Guid? taxCodeId, TaxKind kind, CancellationToken ct)
    {
        if (taxCodeId is not { } id) return;
        var tax = await db.TaxCodes.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id && t.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Tax code", id);
        tax.EnsureUsable(kind);
    }
}
