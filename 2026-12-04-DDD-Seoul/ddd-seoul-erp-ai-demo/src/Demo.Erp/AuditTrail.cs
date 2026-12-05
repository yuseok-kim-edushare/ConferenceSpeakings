using System.Data;
using System.Data.Common;

namespace Demo.Erp;

public sealed record AuditEntry(
    string ActorEmail,
    string Stage,
    string? ModuleName,
    string? OperationName,
    string? TargetKey,
    string? RequestId,
    string? PayloadHash,
    string Outcome,
    string? ErrorCode,
    int? AffectedRows,
    string? DetailsJson);

public sealed record AuditRecord(
    long AuditId,
    DateTimeOffset OccurredAtUtc,
    string ActorEmail,
    string Stage,
    string? ModuleName,
    string? OperationName,
    string? TargetKey,
    string? RequestId,
    string? PayloadHash,
    string Outcome,
    string? ErrorCode,
    int? AffectedRows,
    string? DetailsJson);

public interface IAuditTrail
{
    Task AppendAsync(AuditEntry entry, CancellationToken ct);
    Task<IReadOnlyList<AuditRecord>> ListRecentAsync(int take, CancellationToken ct);
}

public sealed class WriteAuditLogRepository : IAuditTrail
{
    private readonly IDemoDbConnectionFactory _connections;
    private readonly int _commandTimeoutSeconds;

    public WriteAuditLogRepository(IDemoDbConnectionFactory connections, int commandTimeoutSeconds)
    {
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        if (commandTimeoutSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(commandTimeoutSeconds));
        _commandTimeoutSeconds = commandTimeoutSeconds;
    }

    public async Task AppendAsync(AuditEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using var connection = await _connections.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = _commandTimeoutSeconds;
        command.CommandText =
            """
            INSERT INTO dbo.WriteAuditLog
                (ActorEmail, Stage, ModuleName, OperationName, TargetKey, RequestId,
                 PayloadHash, Outcome, ErrorCode, AffectedRows, DetailsJson)
            VALUES
                (@actorEmail, @stage, @moduleName, @operationName, @targetKey, @requestId,
                 @payloadHash, @outcome, @errorCode, @affectedRows, @detailsJson);
            """;

        Add(command, "@actorEmail", entry.ActorEmail, DbType.String, 200);
        Add(command, "@stage", entry.Stage, DbType.String, 20);
        Add(command, "@moduleName", entry.ModuleName, DbType.String, 80);
        Add(command, "@operationName", entry.OperationName, DbType.String, 80);
        Add(command, "@targetKey", entry.TargetKey, DbType.String, 40);
        Add(command, "@requestId", entry.RequestId, DbType.String, 64);
        Add(command, "@payloadHash", entry.PayloadHash, DbType.AnsiString, 64);
        Add(command, "@outcome", entry.Outcome, DbType.String, 40);
        Add(command, "@errorCode", entry.ErrorCode, DbType.String, 80);
        Add(command, "@affectedRows", entry.AffectedRows, DbType.Int32, null);
        Add(command, "@detailsJson", entry.DetailsJson, DbType.String, -1);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<AuditRecord>> ListRecentAsync(int take, CancellationToken ct)
    {
        if (take < 1)
            take = 1;

        await using var connection = await _connections.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = _commandTimeoutSeconds;
        command.CommandText =
            """
            SELECT TOP (@take)
                AuditId,
                OccurredAtUtc,
                ActorEmail,
                Stage,
                ModuleName,
                OperationName,
                TargetKey,
                RequestId,
                PayloadHash,
                Outcome,
                ErrorCode,
                AffectedRows,
                DetailsJson
            FROM dbo.WriteAuditLog
            ORDER BY AuditId DESC;
            """;
        Add(command, "@take", take, DbType.Int32, null);

        var rows = new List<AuditRecord>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new AuditRecord(
                reader.GetInt64(reader.GetOrdinal("AuditId")),
                reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("OccurredAtUtc")),
                reader.GetString(reader.GetOrdinal("ActorEmail")),
                reader.GetString(reader.GetOrdinal("Stage")),
                ReadString(reader, "ModuleName"),
                ReadString(reader, "OperationName"),
                ReadString(reader, "TargetKey"),
                ReadString(reader, "RequestId"),
                ReadString(reader, "PayloadHash"),
                reader.GetString(reader.GetOrdinal("Outcome")),
                ReadString(reader, "ErrorCode"),
                reader.IsDBNull(reader.GetOrdinal("AffectedRows"))
                    ? null
                    : reader.GetInt32(reader.GetOrdinal("AffectedRows")),
                ReadString(reader, "DetailsJson")));
        }

        return rows;
    }

    private static string? ReadString(DbDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static void Add(DbCommand command, string name, object? value, DbType dbType, int? size)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = dbType;
        if (size is { } length)
            parameter.Size = length;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
