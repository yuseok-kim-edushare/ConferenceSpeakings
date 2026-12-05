using System.Text.Json;

namespace Demo.Contracts;

/// <summary>
/// Preview and Execute share one plan.
/// <see cref="BuildPlan"/> is the only place that reads the payload.
/// Both paths then call the same pure function, so a module cannot parse the payload twice.
/// </summary>
public abstract class WriteOperationBase<TPlan> : IWriteOperation
    where TPlan : notnull
{
    private static readonly JsonSerializerOptions DiffJson = new(JsonSerializerDefaults.Web);

    public abstract OperationDescriptor Descriptor { get; }

    public Task<ModulePreview> PreviewAsync(
        ModuleRequest request,
        IModuleExecutionContext context,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var actor = ResolveActor(request, context);
        return PreviewCoreAsync(request, context, actor, ct);
    }

    public Task<ModuleResult> ExecuteAsync(
        ModuleRequest request,
        IModuleExecutionContext context,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var actor = ResolveActor(request, context);
        return ExecuteCoreAsync(request, context, actor, ct);
    }

    protected abstract TPlan BuildPlan(string payloadJson, string actor, string requestId);

    protected abstract Task<PlanDiff> RenderDiffAsync(
        TPlan plan,
        IModuleExecutionContext context,
        CancellationToken ct);

    protected abstract Task<ModuleResult> ApplyAsync(
        TPlan plan,
        IModuleExecutionContext context,
        CancellationToken ct);

    private async Task<ModulePreview> PreviewCoreAsync(
        ModuleRequest request,
        IModuleExecutionContext context,
        string actor,
        CancellationToken ct)
    {
        var plan = BuildPlan(request.PayloadJson, actor, request.RequestId);
        var diff = await RenderDiffAsync(plan, context, ct);

        var json = JsonSerializer.Serialize(new
        {
            operation = request.OperationName,
            actor,
            requestId = request.RequestId,
            targetTable = diff.TargetTable,
            changes = diff.Changes,
            estimatedAffectedRows = diff.EstimatedAffectedRows,
            note = diff.Note
        }, DiffJson);

        return new ModulePreview(string.Empty, json, diff.EstimatedAffectedRows);
    }

    private Task<ModuleResult> ExecuteCoreAsync(
        ModuleRequest request,
        IModuleExecutionContext context,
        string actor,
        CancellationToken ct)
    {
        var plan = BuildPlan(request.PayloadJson, actor, request.RequestId);
        return ApplyAsync(plan, context, ct);
    }

    /// <summary>Stops the commit when the number of rows touched is not the number preview promised.</summary>
    protected static void GuardAffectedRows(int expected, int actual)
    {
        if (expected != actual)
        {
            throw new ModulePlanMismatchException(
                $"Preview promised {expected} row(s) but execute affected {actual}. The change was rolled back.");
        }
    }

    protected static string ResolveActor(ModuleRequest request, IModuleExecutionContext context)
    {
        if (string.IsNullOrWhiteSpace(request.ActorEmail))
            throw new InvalidOperationException("ModuleRequest.ActorEmail is required.");

        var requestActor = request.ActorEmail.Trim();
        var contextActor = context.Actor.Trim();
        if (!string.Equals(requestActor, contextActor, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Actor identity mismatch between ModuleRequest ({requestActor}) and execution context ({contextActor}).");
        }

        return requestActor;
    }
}
