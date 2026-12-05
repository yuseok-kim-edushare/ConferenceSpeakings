using Demo.Erp;
using Demo.WriteHost.Authorization;
using Demo.WriteHost.Hosting;

namespace Demo.Tests;

public sealed class ExecutionTests
{
    private readonly SqlServerDemoDbConnectionFactory _database = new(TestHost.ConnectionString);
    private readonly SalesOrderReadRepository _orders;
    private readonly WriteAuditLogRepository _audit;
    private readonly WriteControlService _service;

    public ExecutionTests()
    {
        _orders = new SalesOrderReadRepository(_database, 30);
        _audit = new WriteAuditLogRepository(_database, 30);
        _service = TestHost.Create(_database, _audit);
    }

    [Fact]
    public async Task Preview_does_not_modify_the_order_and_execute_changes_one_row()
    {
        await RestoreAsync();
        try
        {
            var draftId = await ReadyDraftAsync(DemoPrincipals.Sales1, "SO-2026-0044", "2026-12-28", "test-happy");
            var preview = await _service.PreviewAsync(DemoPrincipals.Sales1, draftId, CancellationToken.None);

            Assert.Equal("1.0.0", preview.ModuleVersion);
            Assert.Equal(1, preview.EstimatedAffectedRows);
            using (var diff = System.Text.Json.JsonDocument.Parse(preview.DiffSummaryJson))
            {
                var changes = diff.RootElement.GetProperty("changes").EnumerateArray()
                    .First(change => change.GetProperty("field").GetString() == "requested_delivery_date");
                Assert.Equal("2026-12-20", changes.GetProperty("before").GetString());
                Assert.Equal("2026-12-28", changes.GetProperty("after").GetString());
                Assert.Contains("ERP는 아직 수정되지 않았습니다", diff.RootElement.GetProperty("note").GetString());
            }

            var duringPreview = await _orders.FindAsync("SO-2026-0044", CancellationToken.None);
            Assert.NotNull(duringPreview);
            Assert.Equal(new DateOnly(2026, 12, 20), duringPreview.RequestedDeliveryDate);
            Assert.Null(duringPreview.UpdatedAtUtc);

            var executed = await _service.ExecuteAsync(
                DemoPrincipals.Sales1,
                draftId,
                preview.ConfirmationToken,
                CancellationToken.None);

            Assert.True(executed.Success);
            Assert.Equal(1, executed.AffectedRows);
            Assert.Contains("1 row affected", executed.Message);

            var after = await _orders.FindAsync("SO-2026-0044", CancellationToken.None);
            Assert.NotNull(after);
            Assert.Equal(new DateOnly(2026, 12, 28), after.RequestedDeliveryDate);
            Assert.Equal(DemoPrincipals.Sales1, after.UpdatedBy);
            Assert.Equal("test-happy", after.UpdatedRequestId);

            var audit = await _audit.ListRecentAsync(20, CancellationToken.None);
            Assert.Contains(audit, row => row.RequestId == "test-happy" && row.Stage == "Execute" && row.Outcome == "Committed");

            var reuse = await Assert.ThrowsAsync<WriteControlException>(() =>
                _service.ExecuteAsync(DemoPrincipals.Sales1, draftId, preview.ConfirmationToken, CancellationToken.None));
            Assert.Equal(StatusCodes.Status409Conflict, reuse.StatusCode);
            Assert.Equal("confirmation_token_already_consumed", reuse.ErrorCode);
        }
        finally
        {
            await RestoreAsync();
        }
    }

    [Fact]
    public async Task Changing_the_draft_after_preview_does_not_change_the_row()
    {
        await RestoreAsync();
        try
        {
            var draftId = await ReadyDraftAsync(DemoPrincipals.Sales1, "SO-2026-0044", "2026-12-21", "test-tamper");
            var preview = await _service.PreviewAsync(DemoPrincipals.Sales1, draftId, CancellationToken.None);
            await _service.SetFieldAsync(DemoPrincipals.Sales1, draftId, "requestedDeliveryDate", "2026-12-22", CancellationToken.None);

            var exception = await Assert.ThrowsAsync<WriteControlException>(() =>
                _service.ExecuteAsync(DemoPrincipals.Sales1, draftId, preview.ConfirmationToken, CancellationToken.None));

            Assert.Equal(StatusCodes.Status403Forbidden, exception.StatusCode);
            Assert.Equal("input_hash_mismatch", exception.ErrorCode);

            var order = await _orders.FindAsync("SO-2026-0044", CancellationToken.None);
            Assert.NotNull(order);
            Assert.Equal(new DateOnly(2026, 12, 20), order.RequestedDeliveryDate);

            var replay = await Assert.ThrowsAsync<WriteControlException>(() =>
                _service.ExecuteAsync(DemoPrincipals.Sales1, draftId, preview.ConfirmationToken, CancellationToken.None));
            Assert.Equal("confirmation_token_already_consumed", replay.ErrorCode);
        }
        finally
        {
            await RestoreAsync();
        }
    }

    [Fact]
    public async Task Execute_as_a_different_sales_user_is_rejected()
    {
        await RestoreAsync();
        try
        {
            var draftId = await ReadyDraftAsync(DemoPrincipals.Sales1, "SO-2026-0044", "2026-12-27", "test-actor");
            var preview = await _service.PreviewAsync(DemoPrincipals.Sales1, draftId, CancellationToken.None);

            var exception = await Assert.ThrowsAsync<WriteControlException>(() =>
                _service.ExecuteAsync(DemoPrincipals.Sales2, draftId, preview.ConfirmationToken, CancellationToken.None));

            Assert.Equal(StatusCodes.Status403Forbidden, exception.StatusCode);
            Assert.Equal("actor_mismatch", exception.ErrorCode);

            var order = await _orders.FindAsync("SO-2026-0044", CancellationToken.None);
            Assert.NotNull(order);
            Assert.Equal(new DateOnly(2026, 12, 20), order.RequestedDeliveryDate);
        }
        finally
        {
            await RestoreAsync();
        }
    }

    [Fact]
    public async Task Execute_rechecks_permission_after_the_token_is_consumed()
    {
        await RestoreAsync();
        var permissions = new RolePermissionStore(DemoPrincipals.CreateMap());
        var service = TestHost.Create(_database, _audit, permissions);
        try
        {
            var draftId = await ReadyDraftAsync(service, DemoPrincipals.Sales1, "SO-2026-0044", "2026-12-27", "test-revoke");
            var preview = await service.PreviewAsync(DemoPrincipals.Sales1, draftId, CancellationToken.None);
            permissions.RemoveGrant(DemoPrincipals.Sales1, Demo.Contracts.PermissionType.Sales);

            var exception = await Assert.ThrowsAsync<WriteControlException>(() =>
                service.ExecuteAsync(DemoPrincipals.Sales1, draftId, preview.ConfirmationToken, CancellationToken.None));

            Assert.Equal("forbidden", exception.ErrorCode);
            var order = await _orders.FindAsync("SO-2026-0044", CancellationToken.None);
            Assert.NotNull(order);
            Assert.Equal(new DateOnly(2026, 12, 20), order.RequestedDeliveryDate);

            var replay = await Assert.ThrowsAsync<WriteControlException>(() =>
                service.ExecuteAsync(DemoPrincipals.Sales1, draftId, preview.ConfirmationToken, CancellationToken.None));
            Assert.Equal("confirmation_token_already_consumed", replay.ErrorCode);
        }
        finally
        {
            await RestoreAsync();
        }
    }

    [Fact]
    public async Task Viewer_execute_consumes_the_token_and_does_not_update_the_row()
    {
        await RestoreAsync();
        try
        {
            var draftId = await ReadyDraftAsync(DemoPrincipals.Sales1, "SO-2026-0044", "2026-12-27", "test-viewer-exec");
            var preview = await _service.PreviewAsync(DemoPrincipals.Sales1, draftId, CancellationToken.None);

            var exception = await Assert.ThrowsAsync<WriteControlException>(() =>
                _service.ExecuteAsync(DemoPrincipals.Viewer, draftId, preview.ConfirmationToken, CancellationToken.None));

            Assert.Equal(StatusCodes.Status403Forbidden, exception.StatusCode);
            Assert.Equal("forbidden", exception.ErrorCode);

            var replay = await Assert.ThrowsAsync<WriteControlException>(() =>
                _service.ExecuteAsync(DemoPrincipals.Viewer, draftId, preview.ConfirmationToken, CancellationToken.None));
            Assert.Equal("confirmation_token_already_consumed", replay.ErrorCode);
        }
        finally
        {
            await RestoreAsync();
        }
    }

    [Fact]
    public async Task Shipped_order_is_rejected_at_preview()
    {
        await RestoreAsync();
        try
        {
            var draftId = await ReadyDraftAsync(DemoPrincipals.Sales1, "SO-2026-0043", "2026-12-18", "test-shipped");

            var exception = await Assert.ThrowsAsync<WriteControlException>(() =>
                _service.PreviewAsync(DemoPrincipals.Sales1, draftId, CancellationToken.None));

            Assert.Equal(StatusCodes.Status400BadRequest, exception.StatusCode);
            Assert.Equal("module_validation_failed", exception.ErrorCode);

            var order = await _orders.FindAsync("SO-2026-0043", CancellationToken.None);
            Assert.NotNull(order);
            Assert.Equal("Shipped", order.Status);
            Assert.Equal(new DateOnly(2026, 12, 12), order.RequestedDeliveryDate);
        }
        finally
        {
            await RestoreAsync();
        }
    }

    [Fact]
    public async Task Status_change_between_preview_and_execute_rolls_back()
    {
        await RestoreAsync();
        try
        {
            var draftId = await ReadyDraftAsync(DemoPrincipals.Sales1, "SO-2026-0044", "2026-12-29", "test-race");
            var preview = await _service.PreviewAsync(DemoPrincipals.Sales1, draftId, CancellationToken.None);
            await SetStatusAsync("SO-2026-0044", "Shipped");

            var exception = await Assert.ThrowsAsync<WriteControlException>(() =>
                _service.ExecuteAsync(DemoPrincipals.Sales1, draftId, preview.ConfirmationToken, CancellationToken.None));

            Assert.Equal(StatusCodes.Status409Conflict, exception.StatusCode);
            Assert.Equal("plan_mismatch", exception.ErrorCode);

            var order = await _orders.FindAsync("SO-2026-0044", CancellationToken.None);
            Assert.NotNull(order);
            Assert.Equal("Shipped", order.Status);
            Assert.Equal(new DateOnly(2026, 12, 20), order.RequestedDeliveryDate);
        }
        finally
        {
            await RestoreAsync();
        }
    }

    private async Task<string> ReadyDraftAsync(string actor, string orderNo, string date, string requestId)
        => await ReadyDraftAsync(_service, actor, orderNo, date, requestId);

    private static async Task<string> ReadyDraftAsync(
        WriteControlService service,
        string actor,
        string orderNo,
        string date,
        string requestId)
    {
        var draft = await service.StartDraftAsync(actor, "sales", "change-delivery-date", requestId, CancellationToken.None);
        await service.SetFieldAsync(actor, draft.DraftId, "orderNo", orderNo, CancellationToken.None);
        await service.SetFieldAsync(actor, draft.DraftId, "requestedDeliveryDate", date, CancellationToken.None);
        await service.SetFieldAsync(actor, draft.DraftId, "reason", "demo test", CancellationToken.None);
        return draft.DraftId;
    }

    private async Task SetStatusAsync(string orderNo, string status)
    {
        await using var connection = await _database.OpenConnectionAsync(CancellationToken.None);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 30;
        command.CommandText = "UPDATE dbo.SalesOrder SET Status = @status WHERE OrderNo = @orderNo;";
        var statusParameter = command.CreateParameter();
        statusParameter.ParameterName = "@status";
        statusParameter.Value = status;
        command.Parameters.Add(statusParameter);
        var orderParameter = command.CreateParameter();
        orderParameter.ParameterName = "@orderNo";
        orderParameter.Value = orderNo;
        command.Parameters.Add(orderParameter);
        var affected = await command.ExecuteNonQueryAsync();
        if (affected != 1)
            throw new InvalidOperationException($"Expected to update {orderNo}.");
    }

    private async Task RestoreAsync()
    {
        await using var connection = await _database.OpenConnectionAsync(CancellationToken.None);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 30;
        command.CommandText =
            """
            UPDATE dbo.SalesOrder
            SET RequestedDeliveryDate = '2026-12-20',
                Status = N'Confirmed',
                LastChangeReason = NULL,
                UpdatedBy = NULL,
                UpdatedRequestId = NULL,
                UpdatedAtUtc = NULL
            WHERE OrderNo = N'SO-2026-0044';

            UPDATE dbo.SalesOrder
            SET RequestedDeliveryDate = '2026-12-12',
                Status = N'Shipped',
                LastChangeReason = NULL,
                UpdatedBy = NULL,
                UpdatedRequestId = NULL,
                UpdatedAtUtc = NULL
            WHERE OrderNo = N'SO-2026-0043';

            DELETE FROM dbo.WriteAuditLog
            WHERE RequestId LIKE N'test-%'
               OR TargetKey IN (N'SO-2026-0043', N'SO-2026-0044');
            """;
        await command.ExecuteNonQueryAsync();
        _service.ResetState();
    }
}
