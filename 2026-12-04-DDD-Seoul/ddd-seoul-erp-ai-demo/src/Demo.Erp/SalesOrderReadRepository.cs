using System.Data;
using System.Data.Common;

namespace Demo.Erp;

public sealed class SalesOrderReadRepository
{
    private readonly IDemoDbConnectionFactory _connections;
    private readonly int _commandTimeoutSeconds;

    public SalesOrderReadRepository(IDemoDbConnectionFactory connections, int commandTimeoutSeconds)
    {
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        if (commandTimeoutSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(commandTimeoutSeconds));
        _commandTimeoutSeconds = commandTimeoutSeconds;
    }

    public async Task<SalesOrderRecord?> FindAsync(string orderNo, CancellationToken ct)
    {
        await using var connection = await _connections.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = _commandTimeoutSeconds;
        command.CommandText =
            """
            SELECT
                o.OrderNo,
                o.CustomerCode,
                c.CustomerName,
                o.ItemCode,
                i.ItemName,
                o.Qty,
                o.RequestedDeliveryDate,
                o.Status,
                o.LastChangeReason,
                o.UpdatedBy,
                o.UpdatedRequestId,
                o.UpdatedAtUtc
            FROM dbo.SalesOrder AS o
            INNER JOIN dbo.Customer AS c ON c.CustomerCode = o.CustomerCode
            INNER JOIN dbo.Item AS i ON i.ItemCode = o.ItemCode
            WHERE o.OrderNo = @orderNo;
            """;

        var parameter = command.CreateParameter();
        parameter.ParameterName = "@orderNo";
        parameter.DbType = DbType.String;
        parameter.Size = 20;
        parameter.Value = orderNo;
        command.Parameters.Add(parameter);

        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;

        return new SalesOrderRecord(
            reader.GetString(reader.GetOrdinal("OrderNo")),
            reader.GetString(reader.GetOrdinal("CustomerCode")),
            reader.GetString(reader.GetOrdinal("CustomerName")),
            reader.GetString(reader.GetOrdinal("ItemCode")),
            reader.GetString(reader.GetOrdinal("ItemName")),
            reader.GetInt32(reader.GetOrdinal("Qty")),
            DateOnly.FromDateTime(reader.GetDateTime(reader.GetOrdinal("RequestedDeliveryDate"))),
            reader.GetString(reader.GetOrdinal("Status")),
            ReadString(reader, "LastChangeReason"),
            ReadString(reader, "UpdatedBy"),
            ReadString(reader, "UpdatedRequestId"),
            ReadDateTimeOffset(reader, "UpdatedAtUtc"));
    }

    private static string? ReadString(DbDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static DateTimeOffset? ReadDateTimeOffset(DbDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);
    }
}
