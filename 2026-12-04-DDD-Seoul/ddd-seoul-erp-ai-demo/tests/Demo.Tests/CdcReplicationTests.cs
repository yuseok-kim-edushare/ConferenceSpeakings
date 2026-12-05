using System.Data;
using Demo.CdcWorker.Replication;
using Demo.CdcWorker.Transforms;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demo.Tests;

public sealed class CdcReplicationTests
{
    [Fact]
    public async Task Initial_load_strips_pii_and_incremental_cdc_updates_delivery_date()
    {
        var policy = new ColumnTransformPolicy(ColumnTransformPolicy.DefaultHmacKey);
        var engine = new CdcReplicationEngine(
            TestHost.ConnectionString,
            TestHost.ReadConnectionString,
            policy,
            NullLogger<CdcReplicationEngine>.Instance);

        await RequireCdcAsync();
        await ClearReplicaAsync();

        Exception? failure = null;
        try
        {
            var initial = await engine.SyncOnceAsync(CancellationToken.None);
            var customerStatus = Assert.Single(initial.Tables, table => table.TableName == "dbo.Customer");
            var orderStatus = Assert.Single(initial.Tables, table => table.TableName == "dbo.SalesOrder");
            Assert.NotNull(customerStatus.LastLsn);
            Assert.True(customerStatus.RowsApplied >= 2);
            Assert.Contains(customerStatus.Transforms, rule => rule.Column == "ContactPhone" && rule.Mode == "Drop");
            Assert.Contains(customerStatus.Transforms, rule => rule.Column == "ContactEmail" && rule.Mode == "Drop");
            Assert.Contains(customerStatus.Transforms, rule => rule.Column == "TaxRegistrationNo" && rule.Mode == "Drop");
            Assert.Contains(customerStatus.Transforms, rule => rule.Column == "ContactName" && rule.Mode == "Static");
            Assert.Contains(customerStatus.Transforms, rule => rule.Column == "LegacyPartnerKey" && rule.Mode == "Hash");

            Assert.Equal(0, await ColumnCountAsync(TestHost.ReadConnectionString, "ContactPhone", "ContactEmail", "TaxRegistrationNo"));
            Assert.Equal(3, await ColumnCountAsync(TestHost.ConnectionString, "ContactPhone", "ContactEmail", "TaxRegistrationNo"));
            await AssertMissingPiiColumnAsync("ContactPhone");
            await AssertMissingPiiColumnAsync("ContactEmail");

            var (name, email, phone, partnerKey) = await ReadSourceContactAsync();
            Assert.Equal("Kim Minsoo", name);
            Assert.Equal("minsoo.kim@demo-mfg.invalid", email);
            Assert.Equal("010-0000-1042", phone);
            Assert.Equal("LEGACY-ERP-P001", partnerKey);

            var (redactedName, hashedKey) = await ReadReplicaContactAsync();
            Assert.Equal(ColumnTransformPolicy.RedactedPlaceholder, redactedName);
            Assert.Equal(policy.Transform("dbo.Customer", "LegacyPartnerKey", partnerKey), hashedKey);

            var beforeRows = orderStatus.RowsApplied;
            await SetSourceDateAsync(new DateTime(2026, 12, 15));
            await WaitForReplicaDateAsync(engine, "2026-12-15");
            var after = await engine.GetStatusAsync(CancellationToken.None);
            var afterRows = Assert.Single(after.Tables, table => table.TableName == "dbo.SalesOrder").RowsApplied;
            Assert.True(afterRows > beforeRows);
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            try
            {
                await SetSourceDateAsync(new DateTime(2026, 12, 5));
                await WaitForReplicaDateAsync(engine, "2026-12-05");
            }
            catch (Exception restoreEx)
            {
                failure = failure is null
                    ? restoreEx
                    : new AggregateException(failure, restoreEx);
            }
        }

        if (failure is not null)
            throw failure;
    }

    private static async Task RequireCdcAsync()
    {
        await using var connection = await OpenAsync(TestHost.ConnectionString);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT is_cdc_enabled FROM sys.databases WHERE name = N'DemoERP'";
        var enabled = await command.ExecuteScalarAsync();
        if (enabled is not bool flag || !flag)
            throw new InvalidOperationException("DemoERP CDC is not enabled. Run scripts/Reset-Demo.ps1 against localhost.");
    }

    private static async Task ClearReplicaAsync()
    {
        await using var connection = await OpenAsync(TestHost.ReadConnectionString);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            DELETE FROM dbo.SalesOrder;
            DELETE FROM dbo.CdcCheckpoint;
            DELETE FROM dbo.Item;
            DELETE FROM dbo.Customer;
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SetSourceDateAsync(DateTime date)
    {
        await using var connection = await OpenAsync(TestHost.ConnectionString);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE dbo.SalesOrder SET RequestedDeliveryDate = @date WHERE OrderNo = N'SO-2026-0042'";
        command.Parameters.Add(new SqlParameter("@date", SqlDbType.Date) { Value = date.Date });
        var affected = await command.ExecuteNonQueryAsync();
        if (affected != 1)
            throw new InvalidOperationException($"Expected to update SO-2026-0042, affected {affected}.");
    }

    private static async Task WaitForReplicaDateAsync(CdcReplicationEngine engine, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        string? last = null;
        Exception? lastError = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                await engine.SyncOnceAsync(CancellationToken.None);
                lastError = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
            }

            last = await TryReadReplicaDateAsync();
            if (last == expected)
                return;

            await Task.Delay(1000);
        }

        throw new TimeoutException(
            $"DemoERP_Read SO-2026-0042 is '{last ?? "(missing)"}', expected {expected}. SQLSERVERAGENT capture may be stopped. {lastError?.Message}");
    }

    private static async Task<string?> TryReadReplicaDateAsync()
    {
        await using var connection = await OpenAsync(TestHost.ReadConnectionString);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT CONVERT(char(10), RequestedDeliveryDate, 23)
            FROM dbo.SalesOrder
            WHERE OrderNo = N'SO-2026-0042'
            """;
        var value = await command.ExecuteScalarAsync();
        return value is string text ? text.Trim() : null;
    }

    private static async Task<(string Name, string Email, string Phone, string PartnerKey)> ReadSourceContactAsync()
    {
        await using var connection = await OpenAsync(TestHost.ConnectionString);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT ContactName, ContactEmail, ContactPhone, LegacyPartnerKey
            FROM dbo.Customer
            WHERE CustomerCode = N'CUST-DEMO-01'
            """;
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            throw new InvalidOperationException("CUST-DEMO-01 is missing from DemoERP.");

        return (reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
    }

    private static async Task<(string Name, string PartnerKeyHash)> ReadReplicaContactAsync()
    {
        await using var connection = await OpenAsync(TestHost.ReadConnectionString);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT ContactName, LegacyPartnerKey
            FROM dbo.Customer
            WHERE CustomerCode = N'CUST-DEMO-01'
            """;
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            throw new InvalidOperationException("CUST-DEMO-01 is missing from DemoERP_Read.");

        return (reader.GetString(0).Trim(), reader.GetString(1).Trim());
    }

    private static async Task AssertMissingPiiColumnAsync(string columnName)
    {
        await using var connection = await OpenAsync(TestHost.ReadConnectionString);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT [{columnName}] FROM dbo.Customer";
        var ex = await Assert.ThrowsAsync<SqlException>(async () => await command.ExecuteScalarAsync());
        Assert.Contains(columnName, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<int> ColumnCountAsync(string connectionString, string first, string second, string third)
    {
        await using var connection = await OpenAsync(connectionString);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT COUNT(*)
            FROM INFORMATION_SCHEMA.COLUMNS
            WHERE TABLE_SCHEMA = N'dbo'
              AND TABLE_NAME = N'Customer'
              AND COLUMN_NAME IN (@first, @second, @third)
            """;
        command.Parameters.Add(new SqlParameter("@first", SqlDbType.NVarChar, 128) { Value = first });
        command.Parameters.Add(new SqlParameter("@second", SqlDbType.NVarChar, 128) { Value = second });
        command.Parameters.Add(new SqlParameter("@third", SqlDbType.NVarChar, 128) { Value = third });
        return (int)(await command.ExecuteScalarAsync() ?? 0);
    }

    private static async Task<SqlConnection> OpenAsync(string connectionString)
    {
        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        return connection;
    }
}
