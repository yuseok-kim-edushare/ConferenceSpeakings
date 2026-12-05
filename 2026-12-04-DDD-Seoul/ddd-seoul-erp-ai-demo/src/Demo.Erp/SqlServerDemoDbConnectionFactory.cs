using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace Demo.Erp;

public sealed class SqlServerDemoDbConnectionFactory : IDemoDbConnectionFactory
{
    private readonly string _connectionString;

    public SqlServerDemoDbConnectionFactory(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A DemoERP connection string is required.", nameof(connectionString));
        _connectionString = connectionString;
    }

    public async Task<DbConnection> OpenConnectionAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var connection = new SqlConnection(_connectionString);
            try
            {
                await connection.OpenAsync(ct);
                return connection;
            }
            catch (SqlException) when (attempt == 0)
            {
                SqlConnection.ClearPool(connection);
                await connection.DisposeAsync();
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }

        throw new InvalidOperationException("Failed to open DemoERP connection.");
    }
}
