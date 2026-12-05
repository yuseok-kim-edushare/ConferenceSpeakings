using System.Data;
using System.Globalization;
using Demo.CdcWorker.Transforms;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace Demo.CdcWorker.Replication;

public sealed record CdcTransformStatus(string Column, string Mode);

public sealed record CdcTableStatus(
    string TableName,
    string CaptureInstance,
    string? LastLsn,
    long RowsApplied,
    DateTimeOffset? LastSyncedAtUtc,
    IReadOnlyList<CdcTransformStatus> Transforms);

public sealed record CdcStatusReport(IReadOnlyList<CdcTableStatus> Tables);

public sealed class CdcReplicationEngine
{
    private const int CommandTimeoutSeconds = 30;

    private readonly string _sourceConnectionString;
    private readonly string _readConnectionString;
    private readonly ColumnTransformPolicy _policy;
    private readonly ILogger<CdcReplicationEngine> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CdcReplicationEngine(
        string sourceConnectionString,
        string readConnectionString,
        ColumnTransformPolicy policy,
        ILogger<CdcReplicationEngine> logger)
    {
        if (string.IsNullOrWhiteSpace(sourceConnectionString))
            throw new ArgumentException("A DemoERP connection string is required.", nameof(sourceConnectionString));
        if (string.IsNullOrWhiteSpace(readConnectionString))
            throw new ArgumentException("A DemoERP_Read connection string is required.", nameof(readConnectionString));

        _sourceConnectionString = sourceConnectionString;
        _readConnectionString = readConnectionString;
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        CdcTableCatalog.EnsureMatches(_policy);
    }

    public async Task<CdcStatusReport> SyncOnceAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await SyncCoreAsync(ct);
            return await ReadStatusAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<CdcStatusReport> GetStatusAsync(CancellationToken ct) => ReadStatusAsync(ct);

    public async Task<bool> CheckHealthAsync(CancellationToken ct)
    {
        try
        {
            await using var source = await OpenAsync(_sourceConnectionString, ct);
            await using var read = await OpenAsync(_readConnectionString, ct);
            await using var ping = read.CreateCommand();
            ping.CommandText = "SELECT 1";
            ping.CommandTimeout = CommandTimeoutSeconds;
            await ping.ExecuteScalarAsync(ct);

            await using var cdc = source.CreateCommand();
            cdc.CommandText = "SELECT is_cdc_enabled FROM sys.databases WHERE name = N'DemoERP'";
            cdc.CommandTimeout = CommandTimeoutSeconds;
            var enabled = await cdc.ExecuteScalarAsync(ct);
            return enabled switch
            {
                bool flag => flag,
                byte bit => bit != 0,
                short number => number != 0,
                int number => number != 0,
                long number => number != 0,
                _ => false
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "CDC health check failed.");
            return false;
        }
    }

    private async Task SyncCoreAsync(CancellationToken ct)
    {
        await using var source = await OpenAsync(_sourceConnectionString, ct);
        await using var read = await OpenAsync(_readConnectionString, ct);
        var maxLsn = await ReadMaxLsnAsync(source, ct);

        foreach (var table in CdcTableCatalog.Tables)
            await SyncTableAsync(source, read, table, maxLsn, ct);
    }

    private async Task SyncTableAsync(
        SqlConnection source,
        SqlConnection read,
        CdcTable table,
        byte[]? maxLsn,
        CancellationToken ct)
    {
        var checkpoint = await ReadCheckpointAsync(read, table.Name, ct);
        if (checkpoint is null)
        {
            await SnapshotAsync(source, read, table, maxLsn ?? Lsn.Zero, ct);
            return;
        }

        if (maxLsn is null || Lsn.Compare(checkpoint.LastLsn, maxLsn) >= 0)
        {
            await SaveCheckpointAsync(read, null, table, checkpoint.LastLsn, 0, ct);
            return;
        }

        var fromLsn = await IncrementLsnAsync(source, checkpoint.LastLsn, ct);
        var minLsn = await ReadMinLsnAsync(source, table.CaptureInstance, ct);
        if (minLsn is null)
        {
            await SaveCheckpointAsync(read, null, table, maxLsn, 0, ct);
            return;
        }

        if (Lsn.Compare(fromLsn, minLsn) < 0)
        {
            _logger.LogWarning(
                "CDC {Table} checkpoint {From} is below the capture minimum {Min}. Reloading the current rows.",
                table.Name,
                Lsn.Hex(fromLsn),
                Lsn.Hex(minLsn));
            await SnapshotAsync(source, read, table, maxLsn, ct);
            return;
        }

        if (Lsn.Compare(fromLsn, maxLsn) > 0)
        {
            await SaveCheckpointAsync(read, null, table, maxLsn, 0, ct);
            return;
        }

        List<ChangeRow> changes;
        try
        {
            changes = await ReadChangesAsync(source, table, fromLsn, maxLsn, ct);
        }
        catch (SqlException ex)
        {
            _logger.LogWarning(ex, "CDC {Table} change read failed. Reloading the current rows.", table.Name);
            await SnapshotAsync(source, read, table, maxLsn, ct);
            return;
        }
        await using var transaction = await read.BeginTransactionAsync(ct);
        try
        {
            var applied = 0;
            foreach (var change in changes)
            {
                if (change.Operation == 3)
                    continue;

                if (change.Operation == 1)
                    await DeleteAsync(read, (SqlTransaction)transaction, table, change.Values, ct);
                else if (change.Operation is 2 or 4)
                    await MergeAsync(read, (SqlTransaction)transaction, table, change.Values, ct);
                else
                    throw new InvalidOperationException($"Unsupported CDC operation {change.Operation} on {table.Name}.");

                applied++;
            }

            await SaveCheckpointAsync(read, (SqlTransaction)transaction, table, maxLsn, applied, ct);
            await transaction.CommitAsync(ct);
            if (applied > 0)
            {
                _logger.LogInformation(
                    "CDC {Table} applied {Count} change(s) through LSN {Lsn}.",
                    table.Name,
                    applied,
                    Lsn.Hex(maxLsn));
            }
        }
        catch
        {
            await RollbackAsync(transaction, ct);
            throw;
        }
    }

    private async Task SnapshotAsync(
        SqlConnection source,
        SqlConnection read,
        CdcTable table,
        byte[] checkpointLsn,
        CancellationToken ct)
    {
        var rows = await ReadCurrentRowsAsync(source, table, ct);
        await using var transaction = await read.BeginTransactionAsync(ct);
        try
        {
            foreach (var row in rows)
                await MergeAsync(read, (SqlTransaction)transaction, table, row, ct);

            await SaveCheckpointAsync(read, (SqlTransaction)transaction, table, checkpointLsn, rows.Count, ct);
            await transaction.CommitAsync(ct);
            _logger.LogInformation(
                "CDC {Table} initial load wrote {Count} row(s) at LSN {Lsn}.",
                table.Name,
                rows.Count,
                Lsn.Hex(checkpointLsn));
        }
        catch
        {
            await RollbackAsync(transaction, ct);
            throw;
        }
    }

    private async Task<List<Dictionary<string, object?>>> ReadCurrentRowsAsync(
        SqlConnection source,
        CdcTable table,
        CancellationToken ct)
    {
        var rows = new List<Dictionary<string, object?>>();
        await using var command = source.CreateCommand();
        command.CommandText = $"SELECT {ColumnList(table.TargetColumns)} FROM {table.Schema}.{table.Table}";
        command.CommandTimeout = CommandTimeoutSeconds;
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            rows.Add(ReadValues(reader, table.TargetColumns, 0));

        return rows;
    }

    private async Task<List<ChangeRow>> ReadChangesAsync(
        SqlConnection source,
        CdcTable table,
        byte[] fromLsn,
        byte[] toLsn,
        CancellationToken ct)
    {
        var changes = new List<ChangeRow>();
        await using var command = source.CreateCommand();
        command.CommandText =
            $"""
            SELECT __$operation, {ColumnList(table.TargetColumns)}
            FROM cdc.fn_cdc_get_all_changes_{table.CaptureInstance}(@fromLsn, @toLsn, N'all')
            ORDER BY __$start_lsn, __$seqval, __$operation
            """;
        command.CommandTimeout = CommandTimeoutSeconds;
        AddLsn(command, "@fromLsn", fromLsn);
        AddLsn(command, "@toLsn", toLsn);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            changes.Add(new ChangeRow(reader.GetInt32(0), ReadValues(reader, table.TargetColumns, 1)));
        }

        return changes;
    }

    private async Task MergeAsync(
        SqlConnection read,
        SqlTransaction transaction,
        CdcTable table,
        IReadOnlyDictionary<string, object?> values,
        CancellationToken ct)
    {
        await using var command = read.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = CommandTimeoutSeconds;
        command.CommandText = MergeSql(table);
        Bind(command, table, values, keyOnly: false);
        await command.ExecuteNonQueryAsync(ct);
    }

    private async Task DeleteAsync(
        SqlConnection read,
        SqlTransaction transaction,
        CdcTable table,
        IReadOnlyDictionary<string, object?> values,
        CancellationToken ct)
    {
        await using var command = read.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = CommandTimeoutSeconds;
        var where = string.Join(
            " AND ",
            table.PrimaryKey.Select(column => $"{Bracket(column)} = {Param(IndexOf(table, column))}"));
        command.CommandText = $"DELETE FROM {table.Schema}.{table.Table} WHERE {where}";
        Bind(command, table, values, keyOnly: true);
        await command.ExecuteNonQueryAsync(ct);
    }

    private void Bind(
        SqlCommand command,
        CdcTable table,
        IReadOnlyDictionary<string, object?> values,
        bool keyOnly)
    {
        for (var i = 0; i < table.TargetColumns.Length; i++)
        {
            var column = table.TargetColumns[i];
            if (keyOnly && !table.IsKey(column))
                continue;

            if (!values.TryGetValue(column, out var raw))
                throw new InvalidOperationException($"CDC row for {table.Name} did not include {column}.");

            var transformed = _policy.Transform(table.Name, column, raw);
            command.Parameters.Add(new SqlParameter(Param(i), transformed ?? DBNull.Value));
        }
    }

    private async Task SaveCheckpointAsync(
        SqlConnection read,
        SqlTransaction? transaction,
        CdcTable table,
        byte[] lastLsn,
        int delta,
        CancellationToken ct)
    {
        await using var command = read.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = CommandTimeoutSeconds;
        command.CommandText =
            """
            MERGE dbo.CdcCheckpoint AS target
            USING (SELECT @tableName AS TableName) AS source
            ON target.TableName = source.TableName
            WHEN MATCHED THEN UPDATE SET
                CaptureInstance = @captureInstance,
                LastLsn = @lastLsn,
                RowsApplied = target.RowsApplied + @delta,
                LastSyncedAtUtc = SYSDATETIMEOFFSET()
            WHEN NOT MATCHED THEN INSERT
                (TableName, CaptureInstance, LastLsn, RowsApplied, LastSyncedAtUtc)
            VALUES
                (@tableName, @captureInstance, @lastLsn, @delta, SYSDATETIMEOFFSET());
            """;
        command.Parameters.Add(new SqlParameter("@tableName", SqlDbType.NVarChar, 128) { Value = table.Name });
        command.Parameters.Add(new SqlParameter("@captureInstance", SqlDbType.NVarChar, 128) { Value = table.CaptureInstance });
        AddLsn(command, "@lastLsn", lastLsn);
        command.Parameters.Add(new SqlParameter("@delta", SqlDbType.BigInt) { Value = delta });
        await command.ExecuteNonQueryAsync(ct);
    }

    private async Task<CdcStatusReport> ReadStatusAsync(CancellationToken ct)
    {
        await using var read = await OpenAsync(_readConnectionString, ct);
        var tables = new List<CdcTableStatus>(CdcTableCatalog.Tables.Count);
        foreach (var table in CdcTableCatalog.Tables)
        {
            var checkpoint = await ReadCheckpointAsync(read, table.Name, ct);
            tables.Add(new CdcTableStatus(
                table.Name,
                table.CaptureInstance,
                checkpoint is null ? null : Lsn.Hex(checkpoint.LastLsn),
                checkpoint?.RowsApplied ?? 0,
                checkpoint?.LastSyncedAtUtc,
                _policy.RulesFor(table.Name)
                    .Select(rule => new CdcTransformStatus(rule.Column, rule.Mode.ToString()))
                    .ToArray()));
        }

        return new CdcStatusReport(tables);
    }

    private static async Task<CheckpointRow?> ReadCheckpointAsync(SqlConnection read, string tableName, CancellationToken ct)
    {
        await using var command = read.CreateCommand();
        command.CommandText =
            """
            SELECT LastLsn, RowsApplied, LastSyncedAtUtc
            FROM dbo.CdcCheckpoint
            WHERE TableName = @tableName
            """;
        command.CommandTimeout = CommandTimeoutSeconds;
        command.Parameters.Add(new SqlParameter("@tableName", SqlDbType.NVarChar, 128) { Value = tableName });
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;

        return new CheckpointRow(
            (byte[])reader.GetValue(0),
            reader.GetInt64(1),
            reader.GetFieldValue<DateTimeOffset>(2));
    }

    private static async Task<byte[]?> ReadMaxLsnAsync(SqlConnection source, CancellationToken ct)
    {
        await using var command = source.CreateCommand();
        command.CommandText = "SELECT sys.fn_cdc_get_max_lsn()";
        command.CommandTimeout = CommandTimeoutSeconds;
        var value = await command.ExecuteScalarAsync(ct);
        return value is byte[] lsn ? lsn : null;
    }

    private static async Task<byte[]?> ReadMinLsnAsync(SqlConnection source, string captureInstance, CancellationToken ct)
    {
        await using var command = source.CreateCommand();
        command.CommandText = "SELECT sys.fn_cdc_get_min_lsn(@captureInstance)";
        command.CommandTimeout = CommandTimeoutSeconds;
        command.Parameters.Add(new SqlParameter("@captureInstance", SqlDbType.NVarChar, 128) { Value = captureInstance });
        var value = await command.ExecuteScalarAsync(ct);
        return value is byte[] lsn ? lsn : null;
    }

    private static async Task<byte[]> IncrementLsnAsync(SqlConnection source, byte[] lsn, CancellationToken ct)
    {
        await using var command = source.CreateCommand();
        command.CommandText = "SELECT sys.fn_cdc_increment_lsn(@lsn)";
        command.CommandTimeout = CommandTimeoutSeconds;
        AddLsn(command, "@lsn", lsn);
        var value = await command.ExecuteScalarAsync(ct);
        if (value is not byte[] next)
            throw new InvalidOperationException("sys.fn_cdc_increment_lsn returned no LSN.");

        return next;
    }

    private static async Task<SqlConnection> OpenAsync(string connectionString, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var connection = new SqlConnection(connectionString);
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

        throw new InvalidOperationException("Failed to open SQL connection.");
    }

    private static async Task RollbackAsync(System.Data.Common.DbTransaction transaction, CancellationToken ct)
    {
        try
        {
            await transaction.RollbackAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The original failure is the one the caller needs.
        }
    }

    private static Dictionary<string, object?> ReadValues(SqlDataReader reader, IReadOnlyList<string> columns, int ordinalOffset)
    {
        var values = new Dictionary<string, object?>(columns.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < columns.Count; i++)
        {
            var raw = reader.GetValue(i + ordinalOffset);
            values[columns[i]] = raw is DBNull ? null : raw;
        }

        return values;
    }

    private static string MergeSql(CdcTable table)
    {
        var usingClause = string.Join(
            ", ",
            table.PrimaryKey.Select(column => $"{Param(IndexOf(table, column))} AS {Bracket(column)}"));
        var on = string.Join(
            " AND ",
            table.PrimaryKey.Select(column => $"target.{Bracket(column)} = source.{Bracket(column)}"));
        var set = string.Join(
            ", ",
            table.TargetColumns.Where(column => !table.IsKey(column)).Select(column => $"{Bracket(column)} = {Param(IndexOf(table, column))}"));
        var insertColumns = string.Join(", ", table.TargetColumns.Select(Bracket));
        var insertValues = string.Join(", ", table.TargetColumns.Select((_, index) => Param(index)));
        return
            $"""
            MERGE {table.Schema}.{table.Table} AS target
            USING (SELECT {usingClause}) AS source
            ON {on}
            WHEN MATCHED THEN UPDATE SET {set}
            WHEN NOT MATCHED THEN INSERT ({insertColumns}) VALUES ({insertValues});
            """;
    }

    private static string ColumnList(IReadOnlyList<string> columns) =>
        string.Join(", ", columns.Select(Bracket));

    private static string Bracket(string name) => "[" + name + "]";

    private static string Param(int index) => "@p" + index.ToString(CultureInfo.InvariantCulture);

    private static int IndexOf(CdcTable table, string column)
    {
        for (var i = 0; i < table.TargetColumns.Length; i++)
        {
            if (table.TargetColumns[i].Equals(column, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        throw new InvalidOperationException($"{table.Name} has no target column {column}.");
    }

    private static void AddLsn(SqlCommand command, string name, byte[] lsn)
    {
        command.Parameters.Add(new SqlParameter(name, SqlDbType.VarBinary, lsn.Length) { Value = lsn });
    }

    private sealed record CheckpointRow(byte[] LastLsn, long RowsApplied, DateTimeOffset LastSyncedAtUtc);

    private sealed record ChangeRow(int Operation, Dictionary<string, object?> Values);

    private static class Lsn
    {
        public static readonly byte[] Zero = new byte[10];

        public static string Hex(byte[] value) => "0x" + Convert.ToHexString(value);

        public static int Compare(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
        {
            var length = Math.Max(left.Length, right.Length);
            for (var i = 0; i < length; i++)
            {
                var l = i < left.Length ? left[i] : (byte)0;
                var r = i < right.Length ? right[i] : (byte)0;
                var diff = l - r;
                if (diff != 0)
                    return diff;
            }

            return 0;
        }
    }
}
