using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Ecosys.Finance.Infrastructure.Persistence;

/// <summary>Used only by the dotnet-ef tool to create migrations.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<FinanceDbContext>
{
    public FinanceDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<FinanceDbContext>();
        DependencyInjection.ConfigureDbContext(options,
            Environment.GetEnvironmentVariable("ECOSYS_FINANCE_DB") ?? "Host=localhost;Database=ecosys_finance_design;Username=postgres");
        return new FinanceDbContext(options.Options, new SystemUser(Guid.Empty, "design-time"), TimeProvider.System);
    }
}
