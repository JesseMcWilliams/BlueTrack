/* ============================================================================
   110_BlueTrack_DnaMerge.sql

   RUN THIS AFTER 01-109 (the Migrator runs scripts by number, D-433).
   Guarded -- safe to re-run.

   D-446: a DNA import merges by system instead of replacing everything, so
   scans with different (overlapping) scopes add up. For each system and scan
   type the newest scan's rows are kept.
   - web.dna_import.ScannedAt: when the scan ran (the workbook's own date, or
     the one given on upload, or the file's for a data feed), local time as
     DNA writes it. NULL for an import made before this script: any later
     import of the same system replaces it.
   - web.dna_import.ImportMode: Merge or Replace (every import before this
     script replaced).
   - web.dna_import.SkippedAccountCount: the workbook's accounts left out
     because a newer scan of their system was stored already.
   - web.dna_import.HasHardCodedSheet: the workbook had a hard-coded
     credentials sheet, so a scanned machine absent from it has none.
   - web.data_feed.DnaReplaceAll: a DNA feed replaces all DNA data with the
     newest workbook, as before; off = merge every workbook not loaded yet.
   - web.data_feed_file: the files a DNA feed has loaded, so each is loaded
     once (again when it is changed).
   ============================================================================ */

USE $DatabaseName$;
GO

IF COL_LENGTH('web.dna_import', 'ScannedAt') IS NULL
    ALTER TABLE web.dna_import ADD ScannedAt DATETIME2 NULL;
GO

IF COL_LENGTH('web.dna_import', 'ImportMode') IS NULL
    ALTER TABLE web.dna_import ADD ImportMode NVARCHAR(10) NOT NULL
        CONSTRAINT DF_dna_import_ImportMode DEFAULT 'Replace'
        CONSTRAINT CK_dna_import_ImportMode CHECK (ImportMode IN ('Merge', 'Replace'));
GO

IF COL_LENGTH('web.dna_import', 'SkippedAccountCount') IS NULL
    ALTER TABLE web.dna_import ADD SkippedAccountCount INT NOT NULL
        CONSTRAINT DF_dna_import_SkippedAccountCount DEFAULT 0;
GO

IF COL_LENGTH('web.dna_import', 'HasHardCodedSheet') IS NULL
    ALTER TABLE web.dna_import ADD HasHardCodedSheet BIT NOT NULL
        CONSTRAINT DF_dna_import_HasHardCodedSheet DEFAULT 0;
GO

IF COL_LENGTH('web.data_feed', 'DnaReplaceAll') IS NULL
    ALTER TABLE web.data_feed ADD DnaReplaceAll BIT NOT NULL
        CONSTRAINT DF_data_feed_DnaReplaceAll DEFAULT 0;
GO

IF OBJECT_ID('web.data_feed_file', 'U') IS NULL
    CREATE TABLE web.data_feed_file (
        DataFeedFileKey INT IDENTITY(1,1) CONSTRAINT PK_data_feed_file PRIMARY KEY,
        DataFeedKey     INT           NOT NULL
            CONSTRAINT FK_data_feed_file_data_feed REFERENCES web.data_feed(DataFeedKey) ON DELETE CASCADE,
        FilePath        NVARCHAR(800) NOT NULL,
        LastWriteUtc    DATETIME2     NOT NULL,
        FileLength      BIGINT        NOT NULL,
        LoadedAt        DATETIME2     NOT NULL CONSTRAINT DF_data_feed_file_LoadedAt DEFAULT SYSUTCDATETIME()
    );
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_data_feed_file_Feed' AND object_id = OBJECT_ID('web.data_feed_file'))
    CREATE INDEX IX_data_feed_file_Feed ON web.data_feed_file (DataFeedKey);
GO

PRINT '110_BlueTrack_DnaMerge.sql complete.';
GO
