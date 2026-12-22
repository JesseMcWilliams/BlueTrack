/* ============================================================================
   105_BlueTrack_ListColumns.sql

   RUN THIS AFTER 01-104 (the Migrator runs scripts by number, D-433).
   Guarded -- safe to re-run.

   D-441: the column chooser (the feature gaps plan, step 15b). A user's
   columns for a list are kept as a preference (Columns.<list>: the column
   keys in order, as JSON), which needs more room than the 200 characters a
   preference had. Widening an NVARCHAR column keeps every value.
   ============================================================================ */
USE $DatabaseName$;
GO

IF EXISTS (SELECT 1 FROM sys.columns
           WHERE object_id = OBJECT_ID('web.user_preference') AND name = 'PreferenceValue' AND max_length < 4000)
    ALTER TABLE web.user_preference ALTER COLUMN PreferenceValue NVARCHAR(2000) NOT NULL;
GO
