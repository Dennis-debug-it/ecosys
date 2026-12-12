using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Setup;

public sealed class Branch : ITenantOwned
{
    private Branch() { }

    public static Branch Create(Guid companyId, string code, string name) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        Code = Guard.Required(code, "Branch code", 20).ToUpperInvariant(),
        Name = Guard.Required(name, "Branch name", 200),
        IsActive = true,
    };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string Code { get; private set; } = null!;
    public string Name { get; private set; } = null!;
    public bool IsActive { get; private set; }

    public void Update(string name, bool isActive)
    {
        Name = Guard.Required(name, "Branch name", 200);
        IsActive = isActive;
    }
}
