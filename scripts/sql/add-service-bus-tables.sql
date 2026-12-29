-- Same change as migration AddServiceBusTables, for databases that EF Core
-- does not migrate (Azure SQL). Safe to run more than once.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.ProcessedMessages') IS NULL
    CREATE TABLE [dbo].[ProcessedMessages] (
        [MessageId] nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
        [Consumer] nvarchar(50) NOT NULL,
        [ProcessedAt] datetimeoffset NOT NULL,
        CONSTRAINT [PK_ProcessedMessages] PRIMARY KEY ([MessageId], [Consumer])
    );

IF OBJECT_ID(N'dbo.RegistrationAudits') IS NULL
BEGIN
    CREATE TABLE [dbo].[RegistrationAudits] (
        [Id] int IDENTITY(1, 1) NOT NULL,
        [UserId] int NOT NULL,
        [RegisteredAt] datetimeoffset NOT NULL,
        [RecordedAt] datetimeoffset NOT NULL,
        CONSTRAINT [PK_RegistrationAudits] PRIMARY KEY ([Id])
    );

    CREATE INDEX [IX_RegistrationAudits_UserId]
        ON [dbo].[RegistrationAudits] ([UserId]);
END;

COMMIT TRANSACTION;
