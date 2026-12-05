/*
    PII-clean tables.

    dbo.Customer deliberately omits ContactPhone, ContactEmail, and TaxRegistrationNo (Drop).
    ContactName arrives as a fixed anonymous placeholder (Static: [REDACTED]).
    LegacyPartnerKey is a non-PII internal join key transformed via HMAC-SHA256 (Hash).
*/
USE DemoERP_Read;
GO

CREATE TABLE dbo.Customer
(
    CustomerCode      NVARCHAR(20)   NOT NULL CONSTRAINT PK_Customer PRIMARY KEY,
    CustomerName      NVARCHAR(120)  NOT NULL,
    Segment           NVARCHAR(40)   NOT NULL,
    CountryCode       NCHAR(2)       NOT NULL,
    LegacyPartnerKey  CHAR(64)       NOT NULL,
    ContactName       NVARCHAR(80)   NOT NULL,
    IsActive          BIT            NOT NULL CONSTRAINT DF_Customer_IsActive DEFAULT (1),
    CreatedAtUtc      DATETIMEOFFSET NOT NULL CONSTRAINT DF_Customer_CreatedAtUtc DEFAULT (SYSDATETIMEOFFSET())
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

CREATE TABLE dbo.CdcCheckpoint
(
    TableName        NVARCHAR(128)  NOT NULL CONSTRAINT PK_CdcCheckpoint PRIMARY KEY,
    CaptureInstance  NVARCHAR(128)  NOT NULL,
    LastLsn          VARBINARY(10)  NOT NULL,
    RowsApplied      BIGINT         NOT NULL,
    LastSyncedAtUtc  DATETIMEOFFSET NOT NULL
);
GO
