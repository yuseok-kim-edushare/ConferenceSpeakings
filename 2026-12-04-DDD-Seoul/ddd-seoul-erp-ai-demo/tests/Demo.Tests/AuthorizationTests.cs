using System.Data.Common;
using Demo.Contracts;
using Demo.Modules.Sales;
using Demo.Modules.Sales.Operations;
using Demo.WriteHost.Authorization;
using Demo.WriteHost.Hosting;

namespace Demo.Tests;

public sealed class AuthorizationTests
{
    [Fact]
    public void Sales_module_version_comes_from_the_assembly()
    {
        var module = new SalesWriteModule();

        Assert.Equal(SalesWriteModule.ModuleName, module.Descriptor.Name);
        Assert.Equal("1.0.0", module.Descriptor.Version);
        Assert.Contains(module.Descriptor.Operations, operation => operation.Name == ChangeDeliveryDateOperation.OperationName);
        Assert.Contains(PermissionType.Sales, module.Descriptor.Permissions);
    }

    [Fact]
    public void Registered_viewer_has_common_but_not_sales()
    {
        var store = new RolePermissionStore();

        Assert.True(store.IsRegistered(DemoPrincipals.Viewer));
        Assert.Contains(PermissionType.Common, store.GetPermissions(DemoPrincipals.Viewer));
        Assert.False(store.HasPermission(DemoPrincipals.Viewer, [PermissionType.Sales]));
        Assert.True(store.HasPermission(DemoPrincipals.Sales1, [PermissionType.Sales]));
        Assert.True(store.HasPermission(DemoPrincipals.Sales2, [PermissionType.Sales]));
        Assert.False(store.IsRegistered("stranger@demo.local"));
        Assert.False(store.HasPermission("stranger@demo.local", [PermissionType.Common]));
    }

    [Fact]
    public void Privileged_and_sysadmin_cover_sales_but_not_each_other()
    {
        var privileged = new HashSet<PermissionType> { PermissionType.Common, PermissionType.Privileged };
        var admin = new HashSet<PermissionType> { PermissionType.Common, PermissionType.SysAdmin };

        Assert.True(RolePermissionStore.HasPermission(privileged, [PermissionType.Sales]));
        Assert.False(RolePermissionStore.HasPermission(privileged, [PermissionType.SysAdmin]));
        Assert.True(RolePermissionStore.HasPermission(admin, [PermissionType.SysAdmin]));
    }

    [Fact]
    public async Task Viewer_cannot_start_a_sales_draft_and_sql_is_not_opened()
    {
        var audit = new RecordingAudit();
        var service = TestHost.Create(new ThrowingDatabase(), audit);

        var exception = await Assert.ThrowsAsync<WriteControlException>(() =>
            service.StartDraftAsync(DemoPrincipals.Viewer, "sales", "change-delivery-date", "test-viewer", CancellationToken.None));

        Assert.Equal(StatusCodes.Status403Forbidden, exception.StatusCode);
        Assert.Equal("forbidden", exception.ErrorCode);
        Assert.Contains(audit.Entries, entry => entry.Stage == WriteControlService.StageRejected && entry.ErrorCode == "forbidden");
    }

    [Fact]
    public async Task Unknown_actor_is_rejected_before_a_draft_exists()
    {
        var service = TestHost.Create(new ThrowingDatabase(), new RecordingAudit());

        var exception = await Assert.ThrowsAsync<WriteControlException>(() =>
            service.StartDraftAsync("stranger@demo.local", "sales", "change-delivery-date", "test-stranger", CancellationToken.None));

        Assert.Equal("unknown_actor", exception.ErrorCode);
    }

    [Fact]
    public async Task Sales_user_can_start_a_draft_without_touching_erp_rows()
    {
        var audit = new RecordingAudit();
        var service = TestHost.Create(new ThrowingDatabase(), audit);

        var draft = await service.StartDraftAsync(
            DemoPrincipals.Sales1,
            "sales",
            "change-delivery-date",
            "test-start",
            CancellationToken.None);

        Assert.False(draft.IsReady);
        Assert.Contains("orderNo", draft.MissingRequiredFields);
        Assert.Contains("requestedDeliveryDate", draft.MissingRequiredFields);
        Assert.Contains(audit.Entries, entry => entry.Stage == WriteControlService.StageDraft && entry.Outcome == "Started");
    }

    [Fact]
    public async Task Request_id_cannot_start_a_second_draft()
    {
        var service = TestHost.Create(new ThrowingDatabase(), new RecordingAudit());

        await service.StartDraftAsync(DemoPrincipals.Sales1, "sales", "change-delivery-date", "test-once", CancellationToken.None);
        var exception = await Assert.ThrowsAsync<WriteControlException>(() =>
            service.StartDraftAsync(DemoPrincipals.Sales1, "sales", "change-delivery-date", "test-once", CancellationToken.None));

        Assert.Equal(StatusCodes.Status409Conflict, exception.StatusCode);
        Assert.Equal("request_id_already_used", exception.ErrorCode);
    }

    [Fact]
    public async Task Another_user_cannot_edit_a_draft_they_do_not_own()
    {
        var service = TestHost.Create(new ThrowingDatabase(), new RecordingAudit());
        var draft = await service.StartDraftAsync(
            DemoPrincipals.Sales1,
            "sales",
            "change-delivery-date",
            "test-owner",
            CancellationToken.None);

        var exception = await Assert.ThrowsAsync<WriteControlException>(() =>
            service.SetFieldAsync(DemoPrincipals.Sales2, draft.DraftId, "orderNo", "SO-2026-0042", CancellationToken.None));

        Assert.Equal("forbidden", exception.ErrorCode);
    }

    [Fact]
    public async Task Operation_rejects_an_actor_that_does_not_match_the_host_context()
    {
        var operation = new ChangeDeliveryDateOperation();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            operation.PreviewAsync(
                new ModuleRequest("change-delivery-date", "{}", "test-actor", DemoPrincipals.Sales1),
                new StubContext("demo.sales2@demo.local"),
                CancellationToken.None));

        Assert.Contains("Actor identity mismatch", exception.Message);
    }

    private sealed class StubContext(string actor) : IModuleExecutionContext
    {
        public string Actor { get; } = actor;
        public int CommandTimeoutSeconds => 30;

        public Task<DbConnection> OpenConnectionAsync(CancellationToken ct)
            => throw new InvalidOperationException("Actor mismatch must be detected before SQL.");
    }
}
