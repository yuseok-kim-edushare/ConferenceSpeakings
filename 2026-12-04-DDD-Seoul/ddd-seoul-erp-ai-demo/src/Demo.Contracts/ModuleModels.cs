namespace Demo.Contracts;

public sealed record ModuleDescriptor(
    string Name,
    string Version,
    IReadOnlyList<OperationDescriptor> Operations,
    IReadOnlyList<PermissionType> Permissions);

public sealed record OperationDescriptor(
    string Name,
    string Version,
    string Description,
    IReadOnlyList<PermissionType> Permissions,
    string InputSchemaJson = "{}");

/// <summary>
/// Host-built request. <paramref name="ActorEmail"/> is the principal the host already accepted.
/// Operations must not read a caller identity from <paramref name="PayloadJson"/>.
/// </summary>
public sealed record ModuleRequest(
    string OperationName,
    string PayloadJson,
    string RequestId,
    string ActorEmail);

public sealed record ModuleResult(bool Success, string Message, string? ResultJson = null);

/// <param name="Token">
/// Unused. The host issues the confirmation token after preview. Modules return an empty string.
/// </param>
public sealed record ModulePreview(string Token, string DiffSummaryJson, int EstimatedAffectedRows);

public interface IModuleExecutionContext
{
    string Actor { get; }
    int CommandTimeoutSeconds { get; }
    Task<System.Data.Common.DbConnection> OpenConnectionAsync(CancellationToken ct);
}

public interface IWriteOperation
{
    OperationDescriptor Descriptor { get; }

    Task<ModulePreview> PreviewAsync(
        ModuleRequest request,
        IModuleExecutionContext context,
        CancellationToken ct = default);

    Task<ModuleResult> ExecuteAsync(
        ModuleRequest request,
        IModuleExecutionContext context,
        CancellationToken ct = default);
}

public interface IWriteModule
{
    ModuleDescriptor Descriptor { get; }

    Task<ModulePreview> PreviewAsync(
        ModuleRequest request,
        IModuleExecutionContext context,
        CancellationToken ct = default);

    Task<ModuleResult> ExecuteAsync(
        ModuleRequest request,
        IModuleExecutionContext context,
        CancellationToken ct = default);
}
