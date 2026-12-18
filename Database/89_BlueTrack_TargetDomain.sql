/* ============================================================================
   89_BlueTrack_TargetDomain.sql

   RUN THIS AFTER 01-88. Guarded -- safe to re-run.

   D-408: a Domain on each Target (a customer's request, 2026-12-16).
   - web.dim_target.DomainName: a domain set by hand (the Target page or bulk
     edit), NULL when not set. Without it, a Target's domain is read from its
     FQDN identifier (everything after the first dot), so Targets from
     addresses, imports and AD discovery (dNSHostName) have one with nothing
     stored. The API works out which applies (TargetRepository).
   ============================================================================ */
USE $DatabaseName$;
GO

IF COL_LENGTH('web.dim_target', 'DomainName') IS NULL
    ALTER TABLE web.dim_target ADD DomainName NVARCHAR(255) NULL;
GO
