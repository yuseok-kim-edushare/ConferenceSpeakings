/*
    Side-by-side check for the stage reset.
    The read replica stays empty until Demo.CdcWorker runs its initial load.
*/
USE DemoERP;
GO

PRINT N'--- DemoERP source ---';

SELECT name, is_cdc_enabled
FROM sys.databases
WHERE name = N'DemoERP';

SELECT capture_instance, OBJECT_NAME(source_object_id) AS source_table
FROM cdc.change_tables
ORDER BY capture_instance;

SELECT
    CustomerCode,
    CustomerName,
    LegacyPartnerKey,
    ContactName,
    ContactPhone,
    ContactEmail,
    TaxRegistrationNo
FROM dbo.Customer
ORDER BY CustomerCode;

SELECT
    o.OrderNo,
    c.CustomerName,
    i.ItemCode,
    i.ItemName,
    o.Qty,
    CONVERT(char(10), o.RequestedDeliveryDate, 23) AS RequestedDeliveryDate,
    o.Status,
    o.LastChangeReason,
    o.UpdatedBy,
    o.UpdatedRequestId
FROM dbo.SalesOrder AS o
INNER JOIN dbo.Customer AS c ON c.CustomerCode = o.CustomerCode
INNER JOIN dbo.Item AS i ON i.ItemCode = o.ItemCode
ORDER BY o.OrderNo;

SELECT TOP (20)
    AuditId,
    CONVERT(varchar(19), OccurredAtUtc, 126) AS OccurredAtUtc,
    ActorEmail,
    Stage,
    OperationName,
    TargetKey,
    Outcome,
    ErrorCode,
    AffectedRows
FROM dbo.WriteAuditLog
ORDER BY AuditId DESC;
GO

PRINT N'--- DemoERP_Read replica ---';

USE DemoERP_Read;
GO

SELECT
    COLUMN_NAME
FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_SCHEMA = N'dbo'
  AND TABLE_NAME = N'Customer'
ORDER BY ORDINAL_POSITION;

SELECT
    CustomerCode,
    CustomerName,
    LegacyPartnerKey,
    ContactName
FROM dbo.Customer
ORDER BY CustomerCode;

SELECT
    OrderNo,
    CONVERT(char(10), RequestedDeliveryDate, 23) AS RequestedDeliveryDate,
    Status
FROM dbo.SalesOrder
ORDER BY OrderNo;

SELECT
    TableName,
    CaptureInstance,
    CONVERT(varchar(40), LastLsn, 1) AS LastLsn,
    RowsApplied,
    LastSyncedAtUtc
FROM dbo.CdcCheckpoint
ORDER BY TableName;
GO
