-- Tracks a third environment, local. Each user's local database is their own, so a mark is
-- kept per change and per user rather than on the change. Moves still go to the shared
-- ChangeDeployments log, with the user who made them. Idempotent: safe to run on every start.

IF OBJECT_ID(N'[dbo].[ChangeLocalDeployments]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[ChangeLocalDeployments]
    (
        [ChangeRequestId] uniqueidentifier  NOT NULL,
        [UserId]          nvarchar(450)     NOT NULL,
        [UserName]        nvarchar(256)     NULL,
        [DeployedUtc]     datetimeoffset(7) NOT NULL,
        CONSTRAINT [PK_ChangeLocalDeployments] PRIMARY KEY ([ChangeRequestId], [UserId]),
        CONSTRAINT [FK_ChangeLocalDeployments_Changes] FOREIGN KEY ([ChangeRequestId])
            REFERENCES [dbo].[ChangeRequests] ([Id]) ON DELETE CASCADE
    );

    CREATE INDEX [IX_ChangeLocalDeployments_User] ON [dbo].[ChangeLocalDeployments] ([UserId], [ChangeRequestId]);
END;
