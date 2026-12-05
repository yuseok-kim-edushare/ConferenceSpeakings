using System.Data.Common;
using System.Text;
using System.Text.Json;
using Demo.Contracts;
using Demo.Erp;
using Demo.WriteHost.Authorization;

namespace Demo.WriteHost.Hosting;

/// <summary>
/// Draft, preview, and execute. The confirmation token is consumed before any binding check.
/// Permission is checked when the draft starts and checked again at execute.
/// </summary>
public sealed class WriteControlService
{
    public const string StageDraft = "Draft";
    public const string StagePreview = "Preview";
    public const string StageExecute = "Execute";
    public const string StageRejected = "Rejected";

    private static readonly TimeSpan DraftTtl = TimeSpan.FromMinutes(10);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly DemoModuleRegistry _modules;
    private readonly RolePermissionStore _permissions;
    private readonly IDemoSessionStore _session;
    private readonly DemoExecutionContextFactory _contexts;
    private readonly SalesOrderReadRepository _orders;
    private readonly IAuditTrail _audit;
    private readonly ILogger<WriteControlService> _logger;

    public WriteControlService(
        DemoModuleRegistry modules,
        RolePermissionStore permissions,
        IDemoSessionStore session,
        DemoExecutionContextFactory contexts,
        SalesOrderReadRepository orders,
        IAuditTrail audit,
        ILogger<WriteControlService> logger)
    {
        _modules = modules ?? throw new ArgumentNullException(nameof(modules));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));
        _orders = orders ?? throw new ArgumentNullException(nameof(orders));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public void ResetState() => _session.Clear();

    public async Task<SalesOrderRecord> GetOrderAsync(string? actorEmail, string? orderNo, CancellationToken ct)
    {
        var actor = actorEmail?.Trim() ?? string.Empty;
        try
        {
            RequireActor(actor);
            if (string.IsNullOrWhiteSpace(orderNo))
            {
                throw new WriteControlException(
                    StatusCodes.Status400BadRequest,
                    "order_no_required",
                    "orderNo is required.");
            }

            var order = await _orders.FindAsync(orderNo.Trim(), ct);
            if (order is null)
            {
                throw new WriteControlException(
                    StatusCodes.Status404NotFound,
                    "order_not_found",
                    $"주문 {orderNo.Trim()} 이(가) 없습니다.");
            }

            return order;
        }
        catch (WriteControlException ex)
        {
            await RecordRejectionAsync(actor, null, null, orderNo, null, null, ex, ct);
            throw;
        }
    }

    public async Task<IReadOnlyList<AuditRecord>> GetAuditAsync(string? actorEmail, int take, CancellationToken ct)
    {
        var actor = actorEmail?.Trim() ?? string.Empty;
        try
        {
            RequireActor(actor);
            take = Math.Clamp(take, 1, 100);
            return await _audit.ListRecentAsync(take, ct);
        }
        catch (WriteControlException ex)
        {
            await RecordRejectionAsync(actor, null, null, null, null, null, ex, ct);
            throw;
        }
    }

    public async Task<ModuleListResponse> ListAsync(string? actorEmail, CancellationToken ct)
    {
        var actor = actorEmail?.Trim() ?? string.Empty;
        try
        {
            RequireActor(actor);
            var items = new List<ModuleListItem>();
            foreach (var module in _modules.All)
            {
                var descriptor = module.Descriptor;
                if (!descriptor.Operations.Any(operation => _permissions.HasPermission(actor, operation.Permissions)))
                    continue;

                var description = descriptor.Operations.FirstOrDefault()?.Description ?? descriptor.Name;
                items.Add(new ModuleListItem(
                    descriptor.Name,
                    descriptor.Version,
                    description,
                    descriptor.Permissions));
            }

            return new ModuleListResponse(items);
        }
        catch (WriteControlException ex)
        {
            await RecordRejectionAsync(actor, null, null, null, null, null, ex, ct);
            throw;
        }
    }

    public async Task<ModuleSchemaResponse> GetSchemaAsync(
        string? actorEmail,
        string? moduleName,
        string? operationName,
        CancellationToken ct)
    {
        var actor = actorEmail?.Trim() ?? string.Empty;
        try
        {
            RequireActor(actor);
            var module = _modules.GetRequired(moduleName ?? string.Empty);
            var operation = FindOperation(module, operationName);
            EnsurePermission(actor, operation);
            return new ModuleSchemaResponse(
                module.Descriptor.Name,
                operation.Name,
                operation.Version,
                operation.Description,
                operation.Permissions,
                operation.InputSchemaJson);
        }
        catch (WriteControlException ex)
        {
            await RecordRejectionAsync(actor, moduleName, operationName, null, null, null, ex, ct);
            throw;
        }
    }

    public async Task<ModuleDraftStateResponse> StartDraftAsync(
        string? actorEmail,
        string? moduleName,
        string? operationName,
        string? requestId,
        CancellationToken ct)
    {
        var actor = actorEmail?.Trim() ?? string.Empty;
        try
        {
            RequireActor(actor);
            var module = _modules.GetRequired(moduleName ?? string.Empty);
            var operation = FindOperation(module, operationName);
            EnsurePermission(actor, operation);

            var normalizedRequestId = NormalizeRequestId(requestId);
            var draftId = Guid.NewGuid().ToString("N");
            if (!_session.TryReserve(actor, normalizedRequestId))
            {
                throw new WriteControlException(
                    StatusCodes.Status409Conflict,
                    "request_id_already_used",
                    $"RequestId '{normalizedRequestId}' was already used by {actor}.");
            }

            var schema = ParseSchema(operation.InputSchemaJson);
            var draft = new DraftState
            {
                DraftId = draftId,
                ActorEmail = actor,
                ModuleName = module.Descriptor.Name,
                OperationName = operation.Name,
                RequestId = normalizedRequestId,
                FieldOrder = schema.FieldOrder,
                RequiredFields = schema.RequiredFields,
                ExpiresAtUtc = DateTimeOffset.UtcNow.Add(DraftTtl)
            };
            _session.SaveDraft(draft);

            await AppendAsync(new AuditEntry(
                actor,
                StageDraft,
                draft.ModuleName,
                draft.OperationName,
                null,
                draft.RequestId,
                null,
                "Started",
                null,
                null,
                JsonSerializer.Serialize(new { draftId }, JsonOptions)), ct);

            return ToState(draft);
        }
        catch (WriteControlException ex)
        {
            await RecordRejectionAsync(actor, moduleName, operationName, null, requestId, null, ex, ct);
            throw;
        }
    }

    public async Task<ModuleDraftStateResponse> SetFieldAsync(
        string? actorEmail,
        string? draftId,
        string? fieldName,
        string? valueText,
        CancellationToken ct)
    {
        var actor = actorEmail?.Trim() ?? string.Empty;
        try
        {
            RequireActor(actor);
            if (string.IsNullOrWhiteSpace(fieldName))
            {
                throw new WriteControlException(
                    StatusCodes.Status400BadRequest,
                    "field_name_required",
                    "fieldName is required.");
            }

            if (valueText is null)
            {
                throw new WriteControlException(
                    StatusCodes.Status400BadRequest,
                    "field_value_required",
                    "valueText is required.");
            }

            var name = fieldName.Trim();
            using var lease = LockDraft(draftId);
            var draft = GetOwnedDraft(draftId, actor);
            if (!draft.FieldOrder.Contains(name, StringComparer.Ordinal))
            {
                throw new WriteControlException(
                    StatusCodes.Status400BadRequest,
                    "field_not_allowed",
                    $"Field '{name}' is not defined in the operation schema.");
            }

            draft.Fields[name] = JsonSerializer.Serialize(valueText, JsonOptions);
            draft.Revision++;
            draft.ExpiresAtUtc = DateTimeOffset.UtcNow.Add(DraftTtl);
            _session.SaveDraft(draft);
            return ToState(draft);
        }
        catch (WriteControlException ex)
        {
            await RecordRejectionAsync(actor, null, null, null, null, null, ex, ct);
            throw;
        }
    }

    public async Task<ModulePreviewResponse> PreviewAsync(string? actorEmail, string? draftId, CancellationToken ct)
    {
        var actor = actorEmail?.Trim() ?? string.Empty;
        string? payload = null;
        string? requestId = null;
        string? moduleName = null;
        string? operationName = null;
        try
        {
            RequireActor(actor);
            DraftState draft;
            using (var lease = LockDraft(draftId))
            {
                draft = GetOwnedDraft(draftId, actor);
                payload = BuildReadyPayload(draft);
            }

            requestId = draft.RequestId;
            moduleName = draft.ModuleName;
            operationName = draft.OperationName;
            var module = _modules.GetRequired(draft.ModuleName);
            var operation = FindOperation(module, draft.OperationName);
            EnsurePermission(actor, operation);
            var hash = PreviewConfirmationTokenStore.HashPayload(payload);
            var context = _contexts.Create(actor);
            var request = new ModuleRequest(operation.Name, payload, draft.RequestId, actor);
            var preview = await InvokeModuleAsync(() => module.PreviewAsync(request, context, ct));
            var version = module.Descriptor.Version;
            var token = _session.IssueToken(new PreviewTokenBinding(
                actor,
                module.Descriptor.Name,
                operation.Name,
                hash,
                draft.RequestId,
                version));

            await AppendAsync(new AuditEntry(
                actor,
                StagePreview,
                module.Descriptor.Name,
                operation.Name,
                TryOrderNo(payload),
                draft.RequestId,
                hash,
                "Issued",
                null,
                preview.EstimatedAffectedRows,
                JsonSerializer.Serialize(new { moduleVersion = version }, JsonOptions)), ct);

            return new ModulePreviewResponse(
                draft.RequestId,
                token,
                preview.DiffSummaryJson,
                preview.EstimatedAffectedRows,
                module.Descriptor.Name,
                operation.Name,
                version);
        }
        catch (WriteControlException ex)
        {
            await RecordRejectionAsync(
                actor,
                moduleName,
                operationName,
                TryOrderNo(payload),
                requestId,
                payload is null ? null : PreviewConfirmationTokenStore.HashPayload(payload),
                ex,
                ct);
            throw;
        }
    }

    public async Task<ModuleExecuteResponse> ExecuteAsync(
        string? actorEmail,
        string? draftId,
        string? confirmationToken,
        CancellationToken ct)
    {
        var actor = actorEmail?.Trim() ?? string.Empty;
        string? payload = null;
        string? target = null;
        string? requestId = null;
        string? moduleName = null;
        string? operationName = null;
        try
        {
            RequireActor(actor);
            if (string.IsNullOrWhiteSpace(confirmationToken))
            {
                throw new WriteControlException(
                    StatusCodes.Status400BadRequest,
                    "confirmation_token_required",
                    "confirmationToken is required.");
            }

            var consumed = _session.TryConsumeToken(confirmationToken);
            if (consumed.Binding is { } knownBinding)
            {
                requestId ??= knownBinding.RequestId;
                moduleName ??= knownBinding.ModuleName;
                operationName ??= knownBinding.OperationName;
            }

            if (consumed.Status == TokenConsumeStatus.AlreadyConsumed)
            {
                throw new WriteControlException(
                    StatusCodes.Status409Conflict,
                    "confirmation_token_already_consumed",
                    "This confirmation token was already used. Preview again to issue a new token.");
            }

            if (consumed.Status != TokenConsumeStatus.Valid || consumed.Binding is null)
            {
                throw new WriteControlException(
                    StatusCodes.Status409Conflict,
                    "confirmation_token_invalid_or_expired",
                    "Confirmation token is unknown or expired.");
            }

            var binding = consumed.Binding;
            DraftState draft;
            using (var lease = LockDraft(draftId))
            {
                draft = GetDraft(draftId);
                payload = BuildReadyPayload(draft);
            }

            target = TryOrderNo(payload);
            requestId = draft.RequestId;
            moduleName = draft.ModuleName;
            operationName = draft.OperationName;
            var module = _modules.GetRequired(draft.ModuleName);
            var operation = FindOperation(module, draft.OperationName);
            EnsurePermission(actor, operation);

            if (!string.Equals(binding.ActorEmail, actor, StringComparison.OrdinalIgnoreCase))
            {
                throw new WriteControlException(
                    StatusCodes.Status403Forbidden,
                    "actor_mismatch",
                    $"Confirmation token was issued to '{binding.ActorEmail}' but execute was called as '{actor}'.");
            }

            if (!string.Equals(binding.ModuleName, draft.ModuleName, StringComparison.Ordinal)
                || !string.Equals(binding.OperationName, draft.OperationName, StringComparison.Ordinal)
                || !string.Equals(binding.RequestId, draft.RequestId, StringComparison.Ordinal))
            {
                throw new WriteControlException(
                    StatusCodes.Status409Conflict,
                    "confirmation_token_mismatch",
                    "Confirmation token does not match this draft.");
            }

            if (!string.Equals(binding.ModuleVersion, module.Descriptor.Version, StringComparison.Ordinal))
            {
                throw new WriteControlException(
                    StatusCodes.Status409Conflict,
                    "module_version_changed",
                    $"Module '{draft.ModuleName}' version changed since preview " +
                    $"(previewed={binding.ModuleVersion}, current={module.Descriptor.Version}). Re-preview required.");
            }

            var hash = PreviewConfirmationTokenStore.HashPayload(payload);
            if (!string.Equals(binding.PayloadJsonHash, hash, StringComparison.Ordinal))
            {
                throw new WriteControlException(
                    StatusCodes.Status403Forbidden,
                    "input_hash_mismatch",
                    "The draft changed after preview. The confirmation token is bound to the previewed input. Re-preview the updated draft.");
            }

            var context = _contexts.Create(actor);
            var request = new ModuleRequest(operation.Name, payload, draft.RequestId, actor);
            var result = await InvokeModuleAsync(() => module.ExecuteAsync(request, context, ct));
            var affected = result.Success ? 1 : 0;

            await AppendAsync(new AuditEntry(
                actor,
                StageExecute,
                module.Descriptor.Name,
                operation.Name,
                TryOrderNo(payload),
                draft.RequestId,
                hash,
                "Committed",
                null,
                affected,
                JsonSerializer.Serialize(new { message = result.Message }, JsonOptions)), ct);

            _session.RemoveDraft(draft.DraftId);

            return new ModuleExecuteResponse(
                draft.RequestId,
                result.Success,
                result.Message,
                result.ResultJson,
                affected);
        }
        catch (WriteControlException ex)
        {
            await RecordRejectionAsync(
                actor,
                moduleName,
                operationName,
                target ?? TryOrderNo(payload),
                requestId,
                payload is null ? null : PreviewConfirmationTokenStore.HashPayload(payload),
                ex,
                ct);
            throw;
        }
    }

    private static async Task<T> InvokeModuleAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (ModulePlanMismatchException ex)
        {
            throw new WriteControlException(StatusCodes.Status409Conflict, "plan_mismatch", ex.Message);
        }
        catch (ArgumentException ex)
        {
            throw new WriteControlException(StatusCodes.Status400BadRequest, "module_validation_failed", ex.Message);
        }
        catch (JsonException ex)
        {
            throw new WriteControlException(StatusCodes.Status400BadRequest, "module_validation_failed", ex.Message);
        }
    }

    private void RequireActor(string actor)
    {
        if (actor.Length == 0)
        {
            throw new WriteControlException(
                StatusCodes.Status400BadRequest,
                "actor_email_required",
                "actorEmail is required.");
        }

        if (!_permissions.IsRegistered(actor))
        {
            throw new WriteControlException(
                StatusCodes.Status403Forbidden,
                "unknown_actor",
                $"'{actor}' is not a demo principal.");
        }
    }

    private void EnsurePermission(string actor, OperationDescriptor operation)
    {
        if (_permissions.HasPermission(actor, operation.Permissions))
            return;

        throw new WriteControlException(
            StatusCodes.Status403Forbidden,
            "forbidden",
            $"'{actor}' is not allowed to call {operation.Name}.");
    }

    private static OperationDescriptor FindOperation(IWriteModule module, string? operationName)
    {
        if (string.IsNullOrWhiteSpace(operationName))
        {
            throw new WriteControlException(
                StatusCodes.Status400BadRequest,
                "operation_name_required",
                "operationName is required.");
        }

        var operation = module.Descriptor.Operations.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, operationName.Trim(), StringComparison.Ordinal));
        if (operation is null)
        {
            throw new WriteControlException(
                StatusCodes.Status404NotFound,
                "operation_not_found",
                $"Operation '{operationName}' was not found on module '{module.Descriptor.Name}'.");
        }

        return operation;
    }

    private static string NormalizeRequestId(string? requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId))
            return Guid.NewGuid().ToString("N");

        var trimmed = requestId.Trim();
        if (trimmed.Length > 64)
        {
            throw new WriteControlException(
                StatusCodes.Status400BadRequest,
                "request_id_invalid",
                "requestId must be 64 characters or fewer.");
        }

        return trimmed;
    }

    private IDisposable LockDraft(string? draftId)
    {
        if (string.IsNullOrWhiteSpace(draftId))
        {
            throw new WriteControlException(
                StatusCodes.Status400BadRequest,
                "draft_id_required",
                "draftId is required.");
        }

        var lease = _session.TryAcquireDraftLock(draftId.Trim());
        if (lease is null)
        {
            throw new WriteControlException(
                StatusCodes.Status409Conflict,
                "draft_busy",
                "This draft is being updated. Retry the call.");
        }

        return lease;
    }

    private DraftState GetOwnedDraft(string? draftId, string actor)
    {
        var draft = GetDraft(draftId);
        if (!string.Equals(draft.ActorEmail, actor, StringComparison.OrdinalIgnoreCase))
        {
            throw new WriteControlException(
                StatusCodes.Status403Forbidden,
                "forbidden",
                "This draft belongs to a different user.");
        }

        return draft;
    }

    private DraftState GetDraft(string? draftId)
    {
        if (string.IsNullOrWhiteSpace(draftId))
        {
            throw new WriteControlException(
                StatusCodes.Status400BadRequest,
                "draft_id_required",
                "draftId is required.");
        }

        var draft = _session.FindDraft(draftId.Trim());
        if (draft is null)
        {
            throw new WriteControlException(
                StatusCodes.Status404NotFound,
                "draft_not_found",
                "Draft was not found. It may have expired or already been executed.");
        }

        if (draft.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            _session.RemoveDraft(draft.DraftId);
            throw new WriteControlException(
                StatusCodes.Status410Gone,
                "draft_expired",
                "Draft expired. Start again.");
        }

        return draft;
    }

    private static string BuildReadyPayload(DraftState draft)
    {
        var missing = MissingFields(draft);
        if (missing.Count > 0)
        {
            throw new WriteControlException(
                StatusCodes.Status400BadRequest,
                "draft_not_ready",
                $"Draft is missing required fields: {string.Join(", ", missing)}");
        }

        return BuildPayload(draft);
    }

    private static List<string> MissingFields(DraftState draft) =>
        draft.RequiredFields.Where(field => !draft.Fields.ContainsKey(field)).ToList();

    private static string BuildPayload(DraftState draft)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var fieldName in draft.FieldOrder)
            {
                if (!draft.Fields.TryGetValue(fieldName, out var raw))
                    continue;

                writer.WritePropertyName(fieldName);
                using var value = JsonDocument.Parse(raw);
                value.RootElement.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static ModuleDraftStateResponse ToState(DraftState draft)
    {
        var missing = MissingFields(draft);
        return new ModuleDraftStateResponse(
            draft.DraftId,
            draft.RequestId,
            draft.ModuleName,
            draft.OperationName,
            BuildPayload(draft),
            missing,
            missing.Count == 0,
            draft.Revision);
    }

    private static ParsedSchema ParseSchema(string inputSchemaJson)
    {
        using var document = JsonDocument.Parse(inputSchemaJson);
        var root = document.RootElement;
        var fieldOrder = new List<string>();
        if (root.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in properties.EnumerateObject())
                fieldOrder.Add(property.Name);
        }

        var required = new HashSet<string>(StringComparer.Ordinal);
        if (root.TryGetProperty("required", out var requiredElement) && requiredElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in requiredElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } name)
                    required.Add(name);
            }
        }

        return new ParsedSchema(fieldOrder, required);
    }

    private static string? TryOrderNo(string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
            return null;

        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            if (document.RootElement.TryGetProperty("orderNo", out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private async Task AppendAsync(AuditEntry entry, CancellationToken ct)
    {
        try
        {
            await _audit.AppendAsync(entry, ct);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            _logger.LogError(ex, "Failed to append audit {Stage} {Outcome}", entry.Stage, entry.Outcome);
            throw new WriteControlException(
                StatusCodes.Status503ServiceUnavailable,
                "audit_unavailable",
                "The audit log could not be written. The demo database may be unavailable.");
        }
    }

    private async Task RecordRejectionAsync(
        string actor,
        string? moduleName,
        string? operationName,
        string? targetKey,
        string? requestId,
        string? payloadHash,
        WriteControlException exception,
        CancellationToken ct)
    {
        try
        {
            await _audit.AppendAsync(new AuditEntry(
                string.IsNullOrWhiteSpace(actor) ? "(missing)" : actor,
                StageRejected,
                moduleName,
                operationName,
                targetKey,
                requestId,
                payloadHash,
                "Rejected",
                exception.ErrorCode,
                null,
                JsonSerializer.Serialize(new { message = exception.Message }, JsonOptions)), ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to audit rejection {ErrorCode}", exception.ErrorCode);
        }
    }

    private sealed record ParsedSchema(List<string> FieldOrder, HashSet<string> RequiredFields);
}
