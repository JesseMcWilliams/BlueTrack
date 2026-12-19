/* ============================================================================
   90_BlueTrack_Tags.sql

   RUN THIS AFTER 01-89. Guarded -- safe to re-run.

   D-409: tags on Targets and Access Groups (a customer's request, 2026-12-16:
   "DC", "ESX", ...). Free text, shared by both lists, suggested from the tags
   already used.
   - web.tag: one row per tag name (unique, case ignored by the collation).
     A tag nothing uses any more is removed when tags are saved.
   - web.target_tag, web.access_group_tag: which tags each one has. Deleting
     a Target or an Access Group deletes its rows (ON DELETE CASCADE), so no
     delete path has to know about tags.
   ============================================================================ */
USE $DatabaseName$;
GO

IF OBJECT_ID('web.tag', 'U') IS NULL
    CREATE TABLE web.tag (
        TagKey      INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_tag PRIMARY KEY,
        TagName     NVARCHAR(50)      NOT NULL,
        CreatedDate DATETIME2         NOT NULL CONSTRAINT DF_tag_CreatedDate DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_tag_TagName UNIQUE (TagName)
    );
GO

IF OBJECT_ID('web.target_tag', 'U') IS NULL
    CREATE TABLE web.target_tag (
        TargetKey INT NOT NULL CONSTRAINT FK_target_tag_Target REFERENCES web.dim_target(TargetKey) ON DELETE CASCADE,
        TagKey    INT NOT NULL CONSTRAINT FK_target_tag_Tag REFERENCES web.tag(TagKey),
        CONSTRAINT PK_target_tag PRIMARY KEY (TargetKey, TagKey)
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('web.target_tag') AND name = 'IX_target_tag_Tag')
    CREATE NONCLUSTERED INDEX IX_target_tag_Tag ON web.target_tag (TagKey);
GO

IF OBJECT_ID('web.access_group_tag', 'U') IS NULL
    CREATE TABLE web.access_group_tag (
        AccessGroupKey INT NOT NULL CONSTRAINT FK_access_group_tag_AccessGroup REFERENCES web.dim_access_group(AccessGroupKey) ON DELETE CASCADE,
        TagKey         INT NOT NULL CONSTRAINT FK_access_group_tag_Tag REFERENCES web.tag(TagKey),
        CONSTRAINT PK_access_group_tag PRIMARY KEY (AccessGroupKey, TagKey)
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('web.access_group_tag') AND name = 'IX_access_group_tag_Tag')
    CREATE NONCLUSTERED INDEX IX_access_group_tag_Tag ON web.access_group_tag (TagKey);
GO
