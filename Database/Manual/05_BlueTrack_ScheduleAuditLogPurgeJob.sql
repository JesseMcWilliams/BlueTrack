/* ============================================================================
   05_BlueTrack_ScheduleAuditLogPurgeJob.sql

   D-195: this folder (Database/Manual) holds the scripts App/Migrator never
   runs -- it reads only the top level of Database/. Each is run by hand
   (sqlcmd or SSMS) or by Deploy/Install-BlueTrack.ps1.

   Targets msdb, not the BlueTrack database (DbUp writes its journal on the
   same connection, which would then be in msdb -- see
   04_BlueTrack_ScheduleImportLoadJob.sql). Run it with sqlcmd:

       sqlcmd -S <server> -C -v DatabaseName="BlueTrack" -i 05_BlueTrack_ScheduleAuditLogPurgeJob.sql

   Creates a SQL Server Agent job, "BlueTrack ($(DatabaseName)) - Audit Log
   Purge", one step calling dbo.usp_PurgeAuditLog (06_BlueTrack_Baseline_WebLogic.sql,
   which must already exist -- run through App/Migrator normally, it's a
   plain stored procedure in the target database, not msdb). Runs nightly
   at 3:00 AM -- one hour after the existing Import+Load job (2:00 AM,
   04_BlueTrack_ScheduleImportLoadJob.sql), so a long Import+Load run never overlaps the purge.

   The job/schedule names embed the substituted database name, same
   reasoning as 04_BlueTrack_ScheduleImportLoadJob.sql's header: msdb.dbo.sysjobs/sysschedules are
   instance-global, not scoped per target database, so BlueTrack and
   BlueTrackTest (or any other environment sharing this SQL Server
   instance) get distinctly-named jobs rather than colliding.

   D-375: re-runnable. An existing job is updated in place, not dropped
   and recreated, so its history, its schedule and whether it is enabled
   are kept (a disabled job is left so, with a WARNING); its step and
   description are rewritten. Does NOT enable audit log purging
   on its own -- usp_PurgeAuditLog itself no-ops (logging a 'Skipped' row)
   until an admin sets a real value for RetentionDays on the Global
   Application Configuration page. Installing this job is what makes that
   setting actually do something, going forward.
   ============================================================================ */

USE msdb;
GO

-- D-375: an existing job is updated in place, not dropped and recreated, so its history survives an upgrade, and so
-- do its schedule (an admin may have moved the time with sp_update_schedule) and whether it is enabled. The step and
-- description belong to this script and are always rewritten. The 3:00 AM schedule is added only to a job with none.
DECLARE @JobName SYSNAME = N'BlueTrack ($(DatabaseName)) - Audit Log Purge';
DECLARE @Description NVARCHAR(512) = N'Nightly audit_event/audit_field_change purge (usp_PurgeAuditLog) for the BlueTrack database, per web.audit_config.RetentionDays. See Claude_Docs/Design_Audit-Logging.md and User_Docs/Admin_OperationsGuide.md.';
DECLARE @StepName SYSNAME = N'Purge';
DECLARE @Command NVARCHAR(MAX) = N'EXEC dbo.usp_PurgeAuditLog;';
DECLARE @JobId UNIQUEIDENTIFIER = (SELECT job_id FROM msdb.dbo.sysjobs WHERE name = @JobName);
DECLARE @Created BIT = 0;
DECLARE @LastStep INT;
DECLARE @ScheduleId INT;

IF @JobId IS NULL
BEGIN
    EXEC msdb.dbo.sp_add_job
        @job_name = @JobName,
        @enabled = 1,
        @description = @Description,
        @job_id = @JobId OUTPUT;
    SET @Created = 1;
END
ELSE
BEGIN
    EXEC msdb.dbo.sp_update_job @job_id = @JobId, @description = @Description;
END

-- The job has one step. Remove any after the first (a job from before D-224 had a second, Load, step).
SELECT @LastStep = MAX(step_id) FROM msdb.dbo.sysjobsteps WHERE job_id = @JobId;
WHILE @LastStep > 1
BEGIN
    EXEC msdb.dbo.sp_delete_jobstep @job_id = @JobId, @step_id = @LastStep;
    SET @LastStep = @LastStep - 1;
END

IF @LastStep = 1
BEGIN
    EXEC msdb.dbo.sp_update_jobstep
        @job_id = @JobId,
        @step_id = 1,
        @step_name = @StepName,
        @subsystem = N'TSQL',
        @database_name = N'$(DatabaseName)',
        @on_success_action = 1,   -- quit the job, reporting success
        @on_fail_action = 2,      -- quit the job, reporting failure
        @command = @Command;
END
ELSE
BEGIN
    EXEC msdb.dbo.sp_add_jobstep
        @job_id = @JobId,
        @step_id = 1,
        @step_name = @StepName,
        @subsystem = N'TSQL',
        @database_name = N'$(DatabaseName)',
        @on_success_action = 1,   -- quit the job, reporting success
        @on_fail_action = 2,      -- quit the job, reporting failure
        @command = @Command;
END
EXEC msdb.dbo.sp_update_job @job_id = @JobId, @start_step_id = 1;

-- Schedule: nightly at 3:00 AM, only when the job has no schedule. Attached by id, so an old schedule left with
-- the same name can't make the attach ambiguous.
IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysjobschedules WHERE job_id = @JobId)
BEGIN
    EXEC msdb.dbo.sp_add_schedule
        @schedule_name = N'BlueTrack ($(DatabaseName)) Nightly 3AM',
        @freq_type = 4,           -- daily
        @freq_interval = 1,       -- every 1 day
        @active_start_time = 030000,
        @schedule_id = @ScheduleId OUTPUT;
    EXEC msdb.dbo.sp_attach_schedule @job_id = @JobId, @schedule_id = @ScheduleId;
END

IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysjobservers WHERE job_id = @JobId)
BEGIN
    EXEC msdb.dbo.sp_add_jobserver @job_id = @JobId, @server_name = N'(local)';
END

IF @Created = 1
    PRINT N'SQL Agent job "' + @JobName + N'" created: EXEC dbo.usp_PurgeAuditLog; nightly at 3:00 AM.';
ELSE
    PRINT N'SQL Agent job "' + @JobName + N'" updated in place: its step and description rewritten; its history, schedule and enabled state kept.';

-- An admin's choice is kept, but said out loud.
IF EXISTS (SELECT 1 FROM msdb.dbo.sysjobs WHERE job_id = @JobId AND enabled = 0)
    PRINT N'WARNING: SQL Agent job "' + @JobName + N'" is disabled, so it doesn''t run. It was left that way; enable it in SQL Server Agent if that wasn''t intended.';
ELSE IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysjobschedules js
                    JOIN msdb.dbo.sysschedules s ON s.schedule_id = js.schedule_id
                    WHERE js.job_id = @JobId AND s.enabled = 1)
    PRINT N'WARNING: SQL Agent job "' + @JobName + N'" has no enabled schedule, so it doesn''t run on its own. It was left that way; enable its schedule in SQL Server Agent if that wasn''t intended.';
GO
