/* ============================================================================
   07_BlueTrack_Test_ExceptionApprovalsOff.sql

   Test-only (Design_Testing-Strategy.md) -- NOT part of the real
   environment's numbered-script sequence. Never run this against BlueTrack
   (or any real environment).

   RUN THIS AFTER 06_BlueTrack_Test_PlatformMappingSeed.sql.

   WHAT THIS DOES (D-426): 93_BlueTrack_ExceptionApprovals.sql sets Approvals
   required to 1, so a new Risk Exception is Pending until someone else
   approves it. The test database starts at 0 instead (Active at once, as
   before D-426), which the API and Playwright tests that create an exception
   and link it at once rely on. RiskExceptionApprovalsTests and the
   approval specs set 1 to 3 themselves and put 0 back.

   Guarded -- safe to re-run.
   ============================================================================ */

USE $DatabaseName$;
GO

IF COL_LENGTH('web.app_config', 'ExceptionApprovalsRequired') IS NOT NULL
    EXEC (N'UPDATE web.app_config SET ExceptionApprovalsRequired = 0;');
GO

PRINT '07_BlueTrack_Test_ExceptionApprovalsOff.sql complete.';
GO
