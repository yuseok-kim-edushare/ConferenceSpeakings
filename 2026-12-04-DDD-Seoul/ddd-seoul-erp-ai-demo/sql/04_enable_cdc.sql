/*
    Native SQL Server CDC on the source ERP.

    SQL Server Agent must already be running. The capture job polls every second
    so a stage demo does not wait on the default five-second interval.
    enable_table starts the job itself. This script waits until that start is
    visible, restarts the job once, and only then applies the one-second interval.
*/
USE DemoERP;
GO

EXEC sys.sp_cdc_enable_db;
GO

EXEC sys.sp_cdc_enable_table
    @source_schema = N'dbo',
    @source_name = N'Customer',
    @role_name = NULL,
    @supports_net_changes = 1;

EXEC sys.sp_cdc_enable_table
    @source_schema = N'dbo',
    @source_name = N'Item',
    @role_name = NULL,
    @supports_net_changes = 1;

EXEC sys.sp_cdc_enable_table
    @source_schema = N'dbo',
    @source_name = N'SalesOrder',
    @role_name = NULL,
    @supports_net_changes = 1;
GO

DECLARE @attempt int = 0;

WHILE @attempt < 20
  AND NOT EXISTS (
        SELECT 1
        FROM msdb.dbo.sysjobactivity AS activity
        INNER JOIN msdb.dbo.sysjobs AS job ON job.job_id = activity.job_id
        WHERE job.name = N'cdc.DemoERP_capture'
          AND activity.start_execution_date IS NOT NULL
          AND activity.stop_execution_date IS NULL
          AND activity.session_id = (SELECT MAX(session_id) FROM msdb.dbo.syssessions))
BEGIN
    WAITFOR DELAY '00:00:01';
    SET @attempt += 1;
END

IF EXISTS (
    SELECT 1
    FROM msdb.dbo.sysjobactivity AS activity
    INNER JOIN msdb.dbo.sysjobs AS job ON job.job_id = activity.job_id
    WHERE job.name = N'cdc.DemoERP_capture'
      AND activity.start_execution_date IS NOT NULL
      AND activity.stop_execution_date IS NULL
      AND activity.session_id = (SELECT MAX(session_id) FROM msdb.dbo.syssessions))
BEGIN
    EXEC sys.sp_cdc_stop_job @job_type = N'capture';

    SET @attempt = 0;
    WHILE @attempt < 20
      AND EXISTS (
            SELECT 1
            FROM msdb.dbo.sysjobactivity AS activity
            INNER JOIN msdb.dbo.sysjobs AS job ON job.job_id = activity.job_id
            WHERE job.name = N'cdc.DemoERP_capture'
              AND activity.start_execution_date IS NOT NULL
              AND activity.stop_execution_date IS NULL
              AND activity.session_id = (SELECT MAX(session_id) FROM msdb.dbo.syssessions))
    BEGIN
        WAITFOR DELAY '00:00:01';
        SET @attempt += 1;
    END
END

EXEC sys.sp_cdc_change_job
    @job_type = N'capture',
    @pollinginterval = 1;

IF NOT EXISTS (
    SELECT 1
    FROM msdb.dbo.sysjobactivity AS activity
    INNER JOIN msdb.dbo.sysjobs AS job ON job.job_id = activity.job_id
    WHERE job.name = N'cdc.DemoERP_capture'
      AND activity.start_execution_date IS NOT NULL
      AND activity.stop_execution_date IS NULL
      AND activity.session_id = (SELECT MAX(session_id) FROM msdb.dbo.syssessions))
    EXEC sys.sp_cdc_start_job @job_type = N'capture';

SET @attempt = 0;
WHILE @attempt < 20
  AND NOT EXISTS (
        SELECT 1
        FROM msdb.dbo.sysjobactivity AS activity
        INNER JOIN msdb.dbo.sysjobs AS job ON job.job_id = activity.job_id
        WHERE job.name = N'cdc.DemoERP_capture'
          AND activity.start_execution_date IS NOT NULL
          AND activity.stop_execution_date IS NULL
          AND activity.session_id = (SELECT MAX(session_id) FROM msdb.dbo.syssessions))
BEGIN
    WAITFOR DELAY '00:00:01';
    SET @attempt += 1;
END

IF NOT EXISTS (
    SELECT 1
    FROM msdb.dbo.sysjobactivity AS activity
    INNER JOIN msdb.dbo.sysjobs AS job ON job.job_id = activity.job_id
    WHERE job.name = N'cdc.DemoERP_capture'
      AND activity.start_execution_date IS NOT NULL
      AND activity.stop_execution_date IS NULL
      AND activity.session_id = (SELECT MAX(session_id) FROM msdb.dbo.syssessions))
    THROW 50001, 'cdc.DemoERP_capture did not start. SQLSERVERAGENT must be running.', 1;
GO

PRINT N'CDC capture instances:';
SELECT capture_instance
FROM cdc.change_tables
ORDER BY capture_instance;
GO
