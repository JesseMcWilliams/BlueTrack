/* ============================================================================
   04_BlueTrack_ScheduleImportLoadJob.sql

   D-195: this folder (Database/Manual) holds the scripts App/Migrator never
   runs -- it reads only the top level of Database/. Each is run by hand
   (sqlcmd or SSMS) or by Deploy/Install-BlueTrack.ps1.

   Creates the SQL Server Agent job "BlueTrack (<database>) - Import and
   Load": one step, EXEC usp_RunNightlyImportLoad; (D-224, script 21): the
   Import (usp_Import_Configured), then the Load (usp_RunFullLoad) if the
   Import succeeded, then the daily snapshot for Reports > Trends
   (usp_RunDailySnapshot) whether or not they succeeded. A failure is still
   re-raised, so the job reports it. Each part has its own dbo.etl_run_log
   row. Nightly at 2:00 AM.

   D-375: re-runnable. An existing job is updated in place, not dropped and
   recreated, so its history, its schedule (an admin may have moved the
   time) and whether it is enabled are kept; its step and description are
   rewritten. A job with no schedule gets the 2:00 AM one. A disabled job,
   or one with no enabled schedule, is left so, with a WARNING. Re-running
   it (the installer's -Step Db.NightlyJob) is how an existing install gets
   the D-224 job: a job from before D-224 had two steps, Import and Load,
   and its second step is removed. (That job keeps working after script 21,
   the Load still taking the snapshot, but takes none when the Import fails.)

   D-211 (Data Sources phase 3): the job no longer holds any source setting.
   usp_Import_Configured (Database/12_BlueTrack_CyberArkSourceConfig.sql)
   reads them from web.cyberark_source_config, which Admin > Data Sources
   edits. Before creating the job, this script writes that row from the
   values below **only when no row exists**; when one does, the page's
   settings are kept and a WARNING is printed if they differ from these.

   Values: Deploy/Install-BlueTrack.ps1 (Db.NightlyJob step) runs a temp
   copy with the three __TOKENS__ below replaced from its answers. To run it
   by hand, replace them yourself in a copy:
     __IMPORT_PC__ / __IMPORT_SH__   1 or 0 (at least one must be 1)
     __EXPORT_FOLDER__               the Privilege Cloud export folder, read by
                                     the SQL Server *service account*
   D-278: Self-Hosted is Self-Hosted Direct; its PVWA address and credential
   are set on Admin > Data Sources, and the nightly import fails, saying so,
   until they are.
   then: sqlcmd -S <server> -C -v DatabaseName="BlueTrack" -i <copy>.sql
   (In SSMS, enable SQLCMD Mode, or start with :setvar DatabaseName "BlueTrack".)

   Lessons kept from earlier versions:
   - D-89: the job and schedule names embed $(DatabaseName), because msdb's
     job list is instance-wide; a fixed name would let a BlueTrackTest run
     replace the real BlueTrack's job on a shared instance.
   - Not a Migrator script: after USE msdb, DbUp tries to write its journal
     into msdb and reports failure even though the job was created.
   ============================================================================ */

USE [$(DatabaseName)];
GO

-- D-211: the settings row, written only when none exists.
DECLARE @ImportPrivilegeCloud BIT = __IMPORT_PC__;
DECLARE @ImportSelfHosted BIT = __IMPORT_SH__;
DECLARE @ExportFolderPath NVARCHAR(400) = NULLIF(N'__EXPORT_FOLDER__', N'');

IF NOT EXISTS (SELECT 1 FROM web.cyberark_source_config WHERE CyberArkSourceConfigKey = 1)
BEGIN
    INSERT INTO web.cyberark_source_config (CyberArkSourceConfigKey, ImportPrivilegeCloud, ExportFolderPath, ImportSelfHosted)
    VALUES (1, @ImportPrivilegeCloud, @ExportFolderPath, @ImportSelfHosted);
    PRINT 'CyberArk source settings saved (web.cyberark_source_config). From now on, change them on Admin > Data Sources.';
END
ELSE IF EXISTS (SELECT 1 FROM web.cyberark_source_config
                WHERE CyberArkSourceConfigKey = 1
                  AND (ImportPrivilegeCloud <> @ImportPrivilegeCloud OR ImportSelfHosted <> @ImportSelfHosted
                       OR (@ImportPrivilegeCloud = 1 AND ISNULL(ExportFolderPath, N'') <> ISNULL(@ExportFolderPath, N''))))
BEGIN
    PRINT 'WARNING: the CyberArk source settings saved on Admin > Data Sources differ from the installer''s answers. The saved settings are kept; change them on the page if they''re wrong.';
END
GO

USE msdb;
GO

-- D-375: an existing job is updated in place, not dropped and recreated, so its history survives an upgrade, and so
-- do its schedule (an admin may have moved the time with sp_update_schedule) and whether it is enabled. The step and
-- description belong to this script and are always rewritten. The 2:00 AM schedule is added only to a job with none.
DECLARE @JobName SYSNAME = N'BlueTrack ($(DatabaseName)) - Import and Load';
DECLARE @Description NVARCHAR(512) = N'Nightly usp_RunNightlyImportLoad: Import (usp_Import_Configured: the CyberArk sources set on Admin > Data Sources), then Load (usp_RunFullLoad), then the daily snapshot (usp_RunDailySnapshot) even when the Import or Load failed (D-224).';
DECLARE @StepName SYSNAME = N'Import, Load and Snapshot';
DECLARE @Command NVARCHAR(MAX) = N'EXEC usp_RunNightlyImportLoad;';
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

-- Schedule: nightly at 2:00 AM, only when the job has no schedule. Attached by id, so an old schedule left with
-- the same name can't make the attach ambiguous.
IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysjobschedules WHERE job_id = @JobId)
BEGIN
    EXEC msdb.dbo.sp_add_schedule
        @schedule_name = N'BlueTrack ($(DatabaseName)) Nightly 2AM',
        @freq_type = 4,           -- daily
        @freq_interval = 1,       -- every 1 day
        @active_start_time = 020000,
        @schedule_id = @ScheduleId OUTPUT;
    EXEC msdb.dbo.sp_attach_schedule @job_id = @JobId, @schedule_id = @ScheduleId;
END

IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysjobservers WHERE job_id = @JobId)
BEGIN
    EXEC msdb.dbo.sp_add_jobserver @job_id = @JobId, @server_name = N'(local)';
END

IF @Created = 1
    PRINT N'SQL Agent job "' + @JobName + N'" created: EXEC usp_RunNightlyImportLoad; nightly at 2:00 AM.';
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
