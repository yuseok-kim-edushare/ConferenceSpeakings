/*
    DemoERP_Read — PII-clean replica. The read MCP is the only app allowed to query it.
    RCSI matches the production read replica: readers do not block the CDC writer.
*/
USE master;
GO

IF DB_ID(N'DemoERP_Read') IS NOT NULL
BEGIN
    ALTER DATABASE DemoERP_Read SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE DemoERP_Read;
END
GO

CREATE DATABASE DemoERP_Read;
GO

ALTER DATABASE DemoERP_Read SET READ_COMMITTED_SNAPSHOT ON;
GO
