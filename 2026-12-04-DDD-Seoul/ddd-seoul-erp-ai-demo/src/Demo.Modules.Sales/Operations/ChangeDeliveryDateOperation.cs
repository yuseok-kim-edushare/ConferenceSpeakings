using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Demo.Contracts;

namespace Demo.Modules.Sales.Operations;

public sealed record ChangeDeliveryDatePlan(
    string OrderNo,
    DateOnly RequestedDeliveryDate,
    string? Reason,
    [property: NotInDiff] string Actor,
    [property: NotInDiff] string RequestId);

/// <summary>
/// One sales write: change the requested delivery date of a single order.
/// Preview only reads. Execute is the only path that updates dbo.SalesOrder.
/// </summary>
public sealed class ChangeDeliveryDateOperation : WriteOperationBase<ChangeDeliveryDatePlan>
{
    public const string OperationName = "change-delivery-date";
    private const string TargetTable = "dbo.SalesOrder";

    private static readonly JsonSerializerOptions ResultJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string InputSchemaJson = new ObjectOperationInputSchema(
    [
        new OperationInputField("orderNo", "string", "수주 번호. 예: SO-2026-0042", Required: true),
        new OperationInputField("requestedDeliveryDate", "string", "바꿀 납품 요청일. yyyy-MM-dd", Required: true),
        new OperationInputField("reason", "string", "변경 사유. 선택.", Required: false)
    ]).ToJson();

    public override OperationDescriptor Descriptor { get; } = new(
        OperationName,
        "1.0.0",
        "확정된 수주 한 건의 납품 요청일을 변경합니다. 출하되었거나 취소된 주문은 바꿀 수 없습니다.",
        [PermissionType.Sales],
        InputSchemaJson);

    protected override ChangeDeliveryDatePlan BuildPlan(string payloadJson, string actor, string requestId)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
            throw new ArgumentException("payloadJson is required.");

        using var document = JsonDocument.Parse(payloadJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("payloadJson must be a JSON object.");

        foreach (var property in root.EnumerateObject())
        {
            if (property.Name is not ("orderNo" or "requestedDeliveryDate" or "reason"))
                throw new ArgumentException($"Unexpected field '{property.Name}'.");
        }

        var orderNo = ReadRequiredString(root, "orderNo");
        if (orderNo.Length > 20)
            throw new ArgumentException("orderNo must be 20 characters or fewer.");

        var requestedText = ReadRequiredString(root, "requestedDeliveryDate");
        if (!DateOnly.TryParseExact(requestedText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var requested))
            throw new ArgumentException("requestedDeliveryDate must be yyyy-MM-dd.");

        string? reason = null;
        if (root.TryGetProperty("reason", out var reasonProperty) && reasonProperty.ValueKind != JsonValueKind.Null)
        {
            if (reasonProperty.ValueKind != JsonValueKind.String)
                throw new ArgumentException("reason must be a string.");
            reason = reasonProperty.GetString();
            if (string.IsNullOrWhiteSpace(reason))
                reason = null;
            else if (reason.Length > 200)
                throw new ArgumentException("reason must be 200 characters or fewer.");
        }

        return new ChangeDeliveryDatePlan(orderNo, requested, reason, actor, requestId);
    }

    protected override async Task<PlanDiff> RenderDiffAsync(
        ChangeDeliveryDatePlan plan,
        IModuleExecutionContext context,
        CancellationToken ct)
    {
        var current = await ReadOrderAsync(plan.OrderNo, context, ct);
        if (current is null)
            throw new ArgumentException($"주문 {plan.OrderNo} 이(가) 없습니다.");

        if (current.Status is "Shipped" or "Cancelled")
        {
            throw new ArgumentException(
                $"주문 {plan.OrderNo} 상태는 {current.Status} 이라 납품 요청일을 바꿀 수 없습니다.");
        }

        if (current.RequestedDeliveryDate == plan.RequestedDeliveryDate)
        {
            throw new ArgumentException(
                $"주문 {plan.OrderNo} 의 납품 요청일이 이미 {plan.RequestedDeliveryDate:yyyy-MM-dd} 입니다.");
        }

        var currentDate = current.RequestedDeliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var requestedDate = plan.RequestedDeliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        return new PlanDiff(
            TargetTable,
            [
                PlanChange.Update("order_no", current.OrderNo, current.OrderNo),
                PlanChange.Update("customer", current.CustomerName, current.CustomerName),
                PlanChange.Update("item", $"{current.ItemCode} {current.ItemName}", $"{current.ItemCode} {current.ItemName}"),
                PlanChange.Update("qty", current.Qty, current.Qty),
                PlanChange.Update("requested_delivery_date", currentDate, requestedDate),
                PlanChange.Update("status", current.Status, current.Status)
            ],
            EstimatedAffectedRows: 1,
            Note: "업무 확인: 주문이 존재합니다. 출하·취소 상태가 아닙니다. 요청일이 현재와 다릅니다. ERP는 아직 수정되지 않았습니다.");
    }

    protected override async Task<ModuleResult> ApplyAsync(
        ChangeDeliveryDatePlan plan,
        IModuleExecutionContext context,
        CancellationToken ct)
    {
        await using var connection = await context.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        try
        {
            var updated = await UpdateAsync(connection, transaction, plan, context.CommandTimeoutSeconds, ct);
            GuardAffectedRows(1, updated.AffectedRows);
            await transaction.CommitAsync(ct);

            var resultJson = JsonSerializer.Serialize(new
            {
                orderNo = plan.OrderNo,
                previousDeliveryDate = updated.PreviousDeliveryDate,
                requestedDeliveryDate = plan.RequestedDeliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                affectedRows = updated.AffectedRows,
                actor = plan.Actor,
                requestId = plan.RequestId
            }, ResultJsonOptions);

            return new ModuleResult(
                true,
                $"납품 요청일을 {updated.PreviousDeliveryDate} 에서 {plan.RequestedDeliveryDate:yyyy-MM-dd} 로 변경했습니다. 1 row affected.",
                resultJson);
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(ct);
            }
            catch (Exception)
            {
                // Keep the original failure. A rollback error must not replace plan_mismatch.
            }

            throw;
        }
    }

    private static async Task<OrderSnapshot?> ReadOrderAsync(
        string orderNo,
        IModuleExecutionContext context,
        CancellationToken ct)
    {
        await using var connection = await context.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = context.CommandTimeoutSeconds;
        command.CommandText =
            """
            SELECT
                o.OrderNo,
                c.CustomerName,
                o.ItemCode,
                i.ItemName,
                o.Qty,
                o.RequestedDeliveryDate,
                o.Status
            FROM dbo.SalesOrder AS o
            INNER JOIN dbo.Customer AS c ON c.CustomerCode = o.CustomerCode
            INNER JOIN dbo.Item AS i ON i.ItemCode = o.ItemCode
            WHERE o.OrderNo = @orderNo;
            """;
        AddParameter(command, "@orderNo", orderNo, DbType.String, 20);

        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;

        return new OrderSnapshot(
            reader.GetString(reader.GetOrdinal("OrderNo")),
            reader.GetString(reader.GetOrdinal("CustomerName")),
            reader.GetString(reader.GetOrdinal("ItemCode")),
            reader.GetString(reader.GetOrdinal("ItemName")),
            reader.GetInt32(reader.GetOrdinal("Qty")),
            DateOnly.FromDateTime(reader.GetDateTime(reader.GetOrdinal("RequestedDeliveryDate"))),
            reader.GetString(reader.GetOrdinal("Status")));
    }

    private static async Task<UpdateOutcome> UpdateAsync(
        DbConnection connection,
        DbTransaction transaction,
        ChangeDeliveryDatePlan plan,
        int commandTimeoutSeconds,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = commandTimeoutSeconds;
        command.CommandText =
            """
            SET NOCOUNT ON;

            UPDATE dbo.SalesOrder
            SET RequestedDeliveryDate = @requestedDeliveryDate,
                LastChangeReason = @reason,
                UpdatedBy = @actor,
                UpdatedRequestId = @requestId,
                UpdatedAtUtc = SYSDATETIMEOFFSET()
            OUTPUT CONVERT(char(10), DELETED.RequestedDeliveryDate, 23) AS PreviousDeliveryDate
            WHERE OrderNo = @orderNo
              AND Status NOT IN (N'Shipped', N'Cancelled');
            """;

        AddParameter(command, "@orderNo", plan.OrderNo, DbType.String, 20);
        AddParameter(
            command,
            "@requestedDeliveryDate",
            plan.RequestedDeliveryDate.ToDateTime(TimeOnly.MinValue),
            DbType.Date,
            null);
        AddParameter(command, "@reason", plan.Reason, DbType.String, 200);
        AddParameter(command, "@actor", plan.Actor, DbType.String, 200);
        AddParameter(command, "@requestId", plan.RequestId, DbType.String, 64);

        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return new UpdateOutcome(0, null);

        var previous = ReadPreviousDeliveryDate(reader);
        var affected = 1;
        if (await reader.ReadAsync(ct))
            throw new InvalidOperationException($"Update of {plan.OrderNo} returned more than one row.");

        return new UpdateOutcome(affected, previous);
    }

    private static void AddParameter(DbCommand command, string name, object? value, DbType dbType, int? size)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = dbType;
        if (size is { } length)
            parameter.Size = length;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static string? ReadPreviousDeliveryDate(DbDataReader reader)
    {
        var ordinal = reader.GetOrdinal("PreviousDeliveryDate");
        if (reader.IsDBNull(ordinal))
            return null;

        var value = reader.GetValue(ordinal);
        var text = value switch
        {
            string raw => raw.Trim(),
            DateTime date => DateOnly.FromDateTime(date).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim()
        };

        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string ReadRequiredString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var property) || property.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"{propertyName} is required.");

        var value = property.GetString();
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{propertyName} is required.");

        return value.Trim();
    }

    private sealed record OrderSnapshot(
        string OrderNo,
        string CustomerName,
        string ItemCode,
        string ItemName,
        int Qty,
        DateOnly RequestedDeliveryDate,
        string Status);

    private sealed record UpdateOutcome(int AffectedRows, string? PreviousDeliveryDate);
}
