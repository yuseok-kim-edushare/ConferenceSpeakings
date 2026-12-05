/*
    Demo ERP schema.

    The production platform has more than a thousand tables.
    This demo keeps the four tables the talk actually touches.
*/
USE DemoERP;
GO

CREATE TABLE dbo.Customer
(
    CustomerCode       NVARCHAR(20)   NOT NULL CONSTRAINT PK_Customer PRIMARY KEY,
    CustomerName       NVARCHAR(120)  NOT NULL,
    Segment            NVARCHAR(40)   NOT NULL,
    CountryCode        NCHAR(2)       NOT NULL,
    LegacyPartnerKey   NVARCHAR(40)   NOT NULL,
    ContactName        NVARCHAR(80)   NOT NULL,
    ContactPhone       NVARCHAR(30)   NOT NULL,
    ContactEmail       NVARCHAR(200)  NOT NULL,
    TaxRegistrationNo  NVARCHAR(20)   NOT NULL,
    IsActive           BIT            NOT NULL CONSTRAINT DF_Customer_IsActive DEFAULT (1),
    CreatedAtUtc       DATETIMEOFFSET NOT NULL CONSTRAINT DF_Customer_CreatedAtUtc DEFAULT (SYSDATETIMEOFFSET())
);
GO

CREATE TABLE dbo.Item
(
    ItemCode      NVARCHAR(20)   NOT NULL CONSTRAINT PK_Item PRIMARY KEY,
    ItemName      NVARCHAR(120)  NOT NULL,
    Uom           NVARCHAR(10)   NOT NULL,
    UnitPrice     DECIMAL(18, 2) NOT NULL,
    IsActive      BIT            NOT NULL CONSTRAINT DF_Item_IsActive DEFAULT (1),
    CreatedAtUtc  DATETIMEOFFSET NOT NULL CONSTRAINT DF_Item_CreatedAtUtc DEFAULT (SYSDATETIMEOFFSET()),
    CONSTRAINT CK_Item_UnitPrice CHECK (UnitPrice >= 0)
);
GO

CREATE TABLE dbo.SalesOrder
(
    OrderNo                 NVARCHAR(20)   NOT NULL CONSTRAINT PK_SalesOrder PRIMARY KEY,
    CustomerCode            NVARCHAR(20)   NOT NULL,
    ItemCode                NVARCHAR(20)   NOT NULL,
    Qty                     INT            NOT NULL,
    RequestedDeliveryDate   DATE           NOT NULL,
    Status                  NVARCHAR(20)   NOT NULL,
    LastChangeReason        NVARCHAR(200)  NULL,
    UpdatedBy               NVARCHAR(200)  NULL,
    UpdatedRequestId        NVARCHAR(64)   NULL,
    UpdatedAtUtc            DATETIMEOFFSET NULL,
    CONSTRAINT FK_SalesOrder_Customer FOREIGN KEY (CustomerCode) REFERENCES dbo.Customer (CustomerCode),
    CONSTRAINT FK_SalesOrder_Item FOREIGN KEY (ItemCode) REFERENCES dbo.Item (ItemCode),
    CONSTRAINT CK_SalesOrder_Qty CHECK (Qty > 0),
    CONSTRAINT CK_SalesOrder_Status CHECK (Status IN (N'Draft', N'Confirmed', N'Shipped', N'Cancelled'))
);
GO

CREATE INDEX IX_SalesOrder_CustomerCode ON dbo.SalesOrder (CustomerCode);
CREATE INDEX IX_SalesOrder_Status ON dbo.SalesOrder (Status);
GO

CREATE TABLE dbo.WriteAuditLog
(
    AuditId        BIGINT         IDENTITY(1, 1) NOT NULL CONSTRAINT PK_WriteAuditLog PRIMARY KEY,
    OccurredAtUtc  DATETIMEOFFSET NOT NULL CONSTRAINT DF_WriteAuditLog_OccurredAtUtc DEFAULT (SYSDATETIMEOFFSET()),
    ActorEmail     NVARCHAR(200)  NOT NULL,
    Stage          NVARCHAR(20)   NOT NULL,
    ModuleName     NVARCHAR(80)   NULL,
    OperationName  NVARCHAR(80)   NULL,
    TargetKey      NVARCHAR(40)   NULL,
    RequestId      NVARCHAR(64)   NULL,
    PayloadHash    CHAR(64)       NULL,
    Outcome        NVARCHAR(40)   NOT NULL,
    ErrorCode      NVARCHAR(80)   NULL,
    AffectedRows   INT            NULL,
    DetailsJson    NVARCHAR(MAX)  NULL,
    CONSTRAINT CK_WriteAuditLog_Stage CHECK (Stage IN (N'Draft', N'Preview', N'Execute', N'Rejected'))
);
GO

CREATE INDEX IX_WriteAuditLog_ActorEmail ON dbo.WriteAuditLog (ActorEmail, AuditId DESC);
GO
