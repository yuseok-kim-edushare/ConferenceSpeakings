namespace Demo.Contracts;

public sealed record ErrorResponse(string Error, string Message);

public sealed record ModuleListItem(
    string ModuleName,
    string Version,
    string Description,
    IReadOnlyList<PermissionType> Permissions);

public sealed record ModuleListResponse(IReadOnlyList<ModuleListItem> Modules);

public sealed record ModuleSchemaResponse(
    string ModuleName,
    string OperationName,
    string OperationVersion,
    string Description,
    IReadOnlyList<PermissionType> Permissions,
    string InputSchemaJson);

public sealed record ModuleDraftStateResponse(
    string DraftId,
    string RequestId,
    string ModuleName,
    string OperationName,
    string PayloadJson,
    IReadOnlyList<string> MissingRequiredFields,
    bool IsReady,
    long DraftRevision);

public sealed record ModulePreviewResponse(
    string RequestId,
    string ConfirmationToken,
    string DiffSummaryJson,
    int EstimatedAffectedRows,
    string ModuleName,
    string OperationName,
    string ModuleVersion);

public sealed record ModuleExecuteResponse(
    string RequestId,
    bool Success,
    string Message,
    string? ResultJson,
    int AffectedRows);

public sealed record SalesOrderGetRequest(string ActorEmail, string OrderNo);

public sealed record AuditQueryRequest(string ActorEmail, int Take = 20);

public sealed record ModuleListRequest(string ActorEmail);

public sealed record ModuleSchemaRequest(string ActorEmail, string ModuleName, string OperationName);

public sealed record ModuleDraftStartRequest(
    string ActorEmail,
    string ModuleName,
    string OperationName,
    string? RequestId);

public sealed record ModuleDraftSetFieldRequest(
    string ActorEmail,
    string DraftId,
    string FieldName,
    string ValueText);

public sealed record ModuleDraftPreviewRequest(string ActorEmail, string DraftId);

public sealed record ModuleDraftExecuteRequest(
    string ActorEmail,
    string DraftId,
    string ConfirmationToken);
