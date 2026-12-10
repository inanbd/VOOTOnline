-- Records which tables a SQL change added, altered or dropped, so the deployment scripts can
-- offer the stored procedures of those tables. Idempotent: safe to run on every start.

IF COL_LENGTH(N'[dbo].[ChangeRequests]', N'AffectedTables') IS NULL
BEGIN
    ALTER TABLE [dbo].[ChangeRequests] ADD [AffectedTables] nvarchar(max) NULL;
END;
