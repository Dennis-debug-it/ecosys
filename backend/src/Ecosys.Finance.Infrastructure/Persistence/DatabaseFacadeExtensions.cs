using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ecosys.Finance.Infrastructure.Persistence;

internal static class DatabaseFacadeExtensions
{
    /// <summary>
    /// Runs SQL that must share the current EF Core transaction, such as row locks and counters.
    /// Parameters are referenced as @p0, @p1 and so on. Returns default when no row comes back.
    /// </summary>
    public static async Task<T?> QuerySingleOrDefaultAsync<T>(
        this DatabaseFacade database,
        string sql,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken,
        params object[] parameters)
    {
        var transaction = database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("This query must run inside a transaction.");

        await using var command = database.GetDbConnection().CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = $"p{i}";
            parameter.Value = parameters[i];
            command.Parameters.Add(parameter);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        // Multi-statement SQL: return the first row of the first result set that has one.
        do
        {
            if (await reader.ReadAsync(cancellationToken)) return map(reader);
        }
        while (await reader.NextResultAsync(cancellationToken));
        return default;
    }
}
