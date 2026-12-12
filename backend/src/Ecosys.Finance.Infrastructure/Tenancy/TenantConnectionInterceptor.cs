using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Ecosys.Finance.Infrastructure.Tenancy;

/// <summary>
/// Sets the PostgreSQL session variable <c>app.tenant_id</c> every time EF Core opens a connection.
/// Row-level security policies compare each row's tenant_id with it, so the database itself
/// hides and refuses other tenants' rows. With no tenant, the variable is empty and every policy denies.
/// </summary>
public sealed class TenantConnectionInterceptor(ICurrentUser currentUser) : DbConnectionInterceptor
{
    public const string SettingName = "app.tenant_id";

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = CreateCommand(connection);
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await using var command = CreateCommand(connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private DbCommand CreateCommand(DbConnection connection)
    {
        var command = connection.CreateCommand();
        command.CommandText = $"SELECT set_config('{SettingName}', @tenant, false)";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "tenant";
        parameter.Value = currentUser.TenantIdOrNull?.ToString() ?? "";
        command.Parameters.Add(parameter);
        return command;
    }
}
