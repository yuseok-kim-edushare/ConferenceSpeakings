using System.ComponentModel;
using System.Text.Json;
using Demo.Contracts;
using ModelContextProtocol.Server;

namespace Demo.Mcp;

/// <summary>
/// Thin MCP adapter. These tools do not contain SQL or delivery-date rules.
/// They forward the demo actor to the write host, which owns draft, preview, and execute.
/// </summary>
[McpServerToolType]
public sealed class SalesMcpTools(IHttpContextAccessor http, WriteHostClient host)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [McpServerTool(Name = "erp_sales_order_get", ReadOnly = true, Destructive = false)]
    [Description("Reads one synthetic sales order. Does not modify ERP data.")]
    public Task<string> GetOrderAsync(
        [Description("Sales order number, for example SO-2026-0042.")] string orderNo,
        CancellationToken ct = default)
        => Forward(actor => host.PostAsync("/api/erp/orders/get", new SalesOrderGetRequest(actor, orderNo), ct), ct);

    [McpServerTool(Name = "erp_write_enabled_list", ReadOnly = true, Destructive = false)]
    [Description("Lists write modules the current demo actor is allowed to call.")]
    public Task<string> EnabledListAsync(CancellationToken ct = default)
        => Forward(actor => host.PostAsync("/api/write/modules/list", new ModuleListRequest(actor), ct), ct);

    [McpServerTool(Name = "erp_write_get_schema", ReadOnly = true, Destructive = false)]
    [Description("Returns the input schema for one write operation. Call this before starting a draft.")]
    public Task<string> GetSchemaAsync(
        [Description("Module name, for example sales.")] string moduleName,
        [Description("Operation name, for example change-delivery-date.")] string operationName,
        CancellationToken ct = default)
        => Forward(actor => host.PostAsync(
            "/api/write/modules/schema",
            new ModuleSchemaRequest(actor, moduleName, operationName),
            ct), ct);

    [McpServerTool(Name = "erp_write_draft_start", ReadOnly = true, Destructive = false)]
    [Description("Starts a draft for one write operation. ERP data is not modified.")]
    public Task<string> StartDraftAsync(
        [Description("Module name from erp_write_enabled_list.")] string moduleName,
        [Description("Operation name from erp_write_get_schema.")] string operationName,
        [Description("Optional request id. The host generates one when omitted.")] string? requestId = null,
        CancellationToken ct = default)
        => Forward(actor => host.PostAsync(
            "/api/write/draft/start",
            new ModuleDraftStartRequest(actor, moduleName, operationName, requestId),
            ct), ct);

    [McpServerTool(Name = "erp_write_draft_set_field", ReadOnly = true, Destructive = false)]
    [Description("Sets one scalar field on a draft. Does not modify ERP data.")]
    public Task<string> SetDraftFieldAsync(
        [Description("Draft id returned by erp_write_draft_start.")] string draftId,
        [Description("Field name from the operation schema.")] string fieldName,
        [Description("Field value as plain text. The host stores it as a JSON string.")] string valueText,
        CancellationToken ct = default)
        => Forward(actor => host.PostAsync(
            "/api/write/draft/set-field",
            new ModuleDraftSetFieldRequest(actor, draftId, fieldName, valueText),
            ct), ct);

    [McpServerTool(Name = "erp_write_draft_preview", ReadOnly = true, Destructive = false)]
    [Description("Previews a ready draft and returns a one-time confirmation token. ERP data is not modified.")]
    public Task<string> PreviewDraftAsync(
        [Description("Draft id returned by erp_write_draft_start.")] string draftId,
        CancellationToken ct = default)
        => Forward(actor => host.PostAsync(
            "/api/write/draft/preview",
            new ModuleDraftPreviewRequest(actor, draftId),
            ct), ct);

    [McpServerTool(Name = "erp_audit_recent", ReadOnly = true, Destructive = false)]
    [Description("Reads the recent write-host audit trail. Does not modify ERP data.")]
    public Task<string> AuditRecentAsync(
        [Description("Maximum rows to return, from 1 to 100.")] int take = 20,
        CancellationToken ct = default)
        => Forward(actor => host.PostAsync("/api/audit", new AuditQueryRequest(actor, take), ct), ct);

    [McpServerTool(Name = "erp_write_draft_execute", ReadOnly = false, Destructive = true)]
    [Description("Executes a previewed draft. Requires the confirmation token from erp_write_draft_preview. This is the only tool that can modify ERP data.")]
    public Task<string> ExecuteDraftAsync(
        [Description("Draft id returned by erp_write_draft_start.")] string draftId,
        [Description("Confirmation token returned by erp_write_draft_preview.")] string confirmationToken,
        CancellationToken ct = default)
        => Forward(actor => host.PostAsync(
            "/api/write/draft/execute",
            new ModuleDraftExecuteRequest(actor, draftId, confirmationToken),
            ct), ct);

    private async Task<string> Forward(Func<string, Task<string>> call, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            return await call(Caller());
        }
        catch (UnauthorizedAccessException ex)
        {
            return JsonSerializer.Serialize(new
            {
                status = StatusCodes.Status401Unauthorized,
                error = "actor_required",
                message = ex.Message
            }, Json);
        }
    }

    private string Caller()
    {
        var actor = http.HttpContext?.Items["DemoActor"] as string;
        if (string.IsNullOrWhiteSpace(actor))
            throw new UnauthorizedAccessException("X-Demo-Actor header is required.");
        return actor;
    }
}
