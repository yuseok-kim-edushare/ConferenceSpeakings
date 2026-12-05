using Microsoft.Data.SqlClient;

namespace Demo.Mcp.Read;

/// <summary>
/// Opens DemoERP_Read only. The source ERP (DemoERP) is not a legal target for a read tool.
/// </summary>
public sealed class ReadDb
{
    private readonly string _connectionString;

    public ReadDb(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("ReadDatabase:ConnectionString is required.", nameof(connectionString));

        var builder = new SqlConnectionStringBuilder(connectionString);
        if (!builder.InitialCatalog.Equals("DemoERP_Read", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Read MCP refuses to open anything except DemoERP_Read. DemoERP is the source ERP and stays behind the write host.");
        }

        _connectionString = builder.ConnectionString;
    }

    public async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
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

        throw new InvalidOperationException("Failed to open DemoERP_Read connection.");
    }
}
