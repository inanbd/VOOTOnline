-- Records the schema of the table each generated file came from. Tables of one name in
-- different schemas give files with the same path and table name; the schema tells them apart
-- when a file is generated again. Older rows stay NULL. Idempotent: safe to run on every start.

IF COL_LENGTH(N'[dbo].[GeneratedFiles]', N'TableOwner') IS NULL
BEGIN
    ALTER TABLE [dbo].[GeneratedFiles] ADD [TableOwner] nvarchar(128) NULL;
END;
