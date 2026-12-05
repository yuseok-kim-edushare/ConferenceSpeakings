namespace Demo.Erp;

public sealed record SalesOrderRecord(
    string OrderNo,
    string CustomerCode,
    string CustomerName,
    string ItemCode,
    string ItemName,
    int Qty,
    DateOnly RequestedDeliveryDate,
    string Status,
    string? LastChangeReason,
    string? UpdatedBy,
    string? UpdatedRequestId,
    DateTimeOffset? UpdatedAtUtc);
