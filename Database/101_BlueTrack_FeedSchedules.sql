/* ============================================================================
   101_BlueTrack_FeedSchedules.sql

   RUN THIS AFTER 01-100 (the Migrator runs scripts by number, D-433).
   Guarded -- safe to re-run.

   D-435: a schedule per data feed (the feature gaps plan, step 12).
     web.data_feed.ScheduleTimes   the feed's own run times, "HH:mm" in
                                   server local time, comma-separated
                                   ("04:00,13:00"); NULL = the global
                                   web.app_config.DataFeedRunTime.
     web.data_feed.ScheduleDays    the days it runs, three-letter English
                                   names ("Mon,Wed,Fri"); NULL = every day.
   Existing feeds get NULL in both, so they keep running at DataFeedRunTime
   every day, as before.
   ============================================================================ */
USE $DatabaseName$;
GO

IF COL_LENGTH('web.data_feed', 'ScheduleTimes') IS NULL
    ALTER TABLE web.data_feed ADD ScheduleTimes NVARCHAR(200) NULL;
GO

IF COL_LENGTH('web.data_feed', 'ScheduleDays') IS NULL
    ALTER TABLE web.data_feed ADD ScheduleDays NVARCHAR(50) NULL;
GO
