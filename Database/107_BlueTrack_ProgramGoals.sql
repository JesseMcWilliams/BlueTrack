/* ============================================================================
   107_BlueTrack_ProgramGoals.sql

   RUN THIS AFTER 01-106 (the Migrator runs scripts by number, D-433).
   Guarded -- safe to re-run.

   D-443: program goals and forecast (the feature gaps plan, step 17).
     web.program_goal       a target share of the accounts in scope by a
                            date: % Compliant (the KPI rule), the share at
                            or past a Blueprint stage, or the share with a
                            status; overall, for one Application or for one
                            business unit (not both).
     Permission ManageGoals create, change and delete goals; granted to
                            Admin and Analyst. Anyone with ViewDashboard
                            sees them.
   ============================================================================ */

USE $DatabaseName$;
GO

IF OBJECT_ID('web.program_goal', 'U') IS NULL
    CREATE TABLE web.program_goal (
        GoalKey         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_program_goal PRIMARY KEY,
        GoalName        NVARCHAR(200)  NOT NULL CONSTRAINT UQ_program_goal_name UNIQUE,
        Measure         NVARCHAR(20)   NOT NULL
            CONSTRAINT CK_program_goal_Measure CHECK (Measure IN (N'Compliant', N'Stage', N'Status')),
        StageKey        INT            NULL CONSTRAINT FK_program_goal_stage REFERENCES dbo.dim_blueprint_stage (StageKey),
        StatusKey       INT            NULL CONSTRAINT FK_program_goal_status REFERENCES dbo.dim_progress_status (StatusKey),
        ApplicationKey  INT            NULL CONSTRAINT FK_program_goal_application REFERENCES web.dim_application (ApplicationKey) ON DELETE CASCADE,
        BusinessUnit    NVARCHAR(200)  NULL,
        TargetPercent   DECIMAL(4,1)   NOT NULL
            CONSTRAINT CK_program_goal_TargetPercent CHECK (TargetPercent > 0 AND TargetPercent <= 100),
        TargetDate      DATE           NOT NULL,
        CreatedBy       INT            NULL CONSTRAINT FK_program_goal_created_by REFERENCES web.app_user (UserKey),
        CreatedDate     DATETIME2      NOT NULL CONSTRAINT DF_program_goal_CreatedDate DEFAULT SYSUTCDATETIME(),
        ModifiedBy      INT            NULL CONSTRAINT FK_program_goal_modified_by REFERENCES web.app_user (UserKey),
        ModifiedDate    DATETIME2      NOT NULL CONSTRAINT DF_program_goal_ModifiedDate DEFAULT SYSUTCDATETIME(),
        CONSTRAINT CK_program_goal_MeasureKey CHECK (
            (Measure = N'Compliant' AND StageKey IS NULL AND StatusKey IS NULL)
            OR (Measure = N'Stage' AND StageKey IS NOT NULL AND StatusKey IS NULL)
            OR (Measure = N'Status' AND StatusKey IS NOT NULL AND StageKey IS NULL)),
        CONSTRAINT CK_program_goal_Scope CHECK (ApplicationKey IS NULL OR BusinessUnit IS NULL)
    );
GO

INSERT INTO web.app_permission (PermissionName, Description)
SELECT v.PermissionName, v.Description
FROM (VALUES
    ('ManageGoals', 'Create, change and delete program goals (D-443)')
) v(PermissionName, Description)
WHERE NOT EXISTS (SELECT 1 FROM web.app_permission p WHERE p.PermissionName = v.PermissionName);
GO

INSERT INTO web.role_permission (RoleKey, PermissionKey)
SELECT r.AppRoleKey, p.PermissionKey
FROM web.app_role r
JOIN web.app_permission p ON p.PermissionName = 'ManageGoals'
WHERE r.RoleName IN ('Admin', 'Analyst')
  AND NOT EXISTS (SELECT 1 FROM web.role_permission rp WHERE rp.RoleKey = r.AppRoleKey AND rp.PermissionKey = p.PermissionKey);
GO
