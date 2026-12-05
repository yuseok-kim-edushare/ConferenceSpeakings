/*
    DemoERP — source ERP for the talk.

    Synthetic data only. Safe to drop and recreate.
    Native CDC jobs are removed with the database so the next enable starts clean.
    Run with sqlcmd from scripts/Reset-Demo.ps1.
*/
USE master;
GO

IF DB_ID(N'DemoERP') IS NOT NULL
BEGIN
    ALTER DATABASE DemoERP SET SINGLE_USER WITH ROLLBACK IMMEDIATE;

    BEGIN TRY
        EXEC(N'
            USE DemoERP;
            IF EXISTS (SELECT 1 FROM sys.databases WHERE name = N''DemoERP'' AND is_cdc_enabled = 1)
                EXEC sys.sp_cdc_disable_db;
        ');
    END TRY
    BEGIN CATCH
        PRINT CONCAT(N'CDC disable warning: ', ERROR_MESSAGE());
    END CATCH;

    DROP DATABASE DemoERP;
END
GO

IF EXISTS (SELECT 1 FROM msdb.dbo.sysjobs WHERE name = N'cdc.DemoERP_capture')
BEGIN
    BEGIN TRY
        EXEC msdb.dbo.sp_stop_job @job_name = N'cdc.DemoERP_capture';
    END TRY
    BEGIN CATCH
        PRINT CONCAT(N'Capture job stop warning: ', ERROR_MESSAGE());
    END CATCH;

    WAITFOR DELAY '00:00:01';
    EXEC msdb.dbo.sp_delete_job @job_name = N'cdc.DemoERP_capture', @delete_unused_schedule = 1;
END
GO

IF EXISTS (SELECT 1 FROM msdb.dbo.sysjobs WHERE name = N'cdc.DemoERP_cleanup')
BEGIN
    BEGIN TRY
        EXEC msdb.dbo.sp_stop_job @job_name = N'cdc.DemoERP_cleanup';
    END TRY
    BEGIN CATCH
        PRINT CONCAT(N'Cleanup job stop warning: ', ERROR_MESSAGE());
    END CATCH;

    WAITFOR DELAY '00:00:01';
    EXEC msdb.dbo.sp_delete_job @job_name = N'cdc.DemoERP_cleanup', @delete_unused_schedule = 1;
END
GO

CREATE DATABASE DemoERP;
GO
