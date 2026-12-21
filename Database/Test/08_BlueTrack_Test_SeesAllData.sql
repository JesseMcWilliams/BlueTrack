/* ============================================================================
   08_BlueTrack_Test_SeesAllData.sql

   Test-only (Design_Testing-Strategy.md) -- NOT part of the real
   environment's numbered-script sequence. Never run this against BlueTrack
   (or any real environment).

   RUN THIS AFTER 07_BlueTrack_Test_ExceptionApprovalsOff.sql.

   WHAT THIS DOES (D-429): the test database is built as a new install, so
   96_BlueTrack_SafeScoping.sql leaves Analyst and Viewer scoped to their
   Safes. The API and Playwright tests expect every test user to see all the
   test data, so every role sees all data here. SafeScopingTests turns it off
   for the roles it checks and puts it back.

   Guarded -- safe to re-run.
   ============================================================================ */

USE $DatabaseName$;
GO

IF COL_LENGTH('web.app_role', 'SeesAllData') IS NOT NULL
    EXEC (N'UPDATE web.app_role SET SeesAllData = 1;');
GO

PRINT '08_BlueTrack_Test_SeesAllData.sql complete.';
GO
