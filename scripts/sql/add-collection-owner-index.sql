-- Same change as migration AddCollectionOwnerIndex, for databases that EF
-- Core does not migrate (Azure SQL). Safe to run more than once.
--
-- Shortens the owner columns so they can be indexed, then adds the index.
-- Stops without changing anything if a stored value is too long to fit.
SET XACT_ABORT ON;

IF EXISTS (SELECT 1 FROM [dbo].[Collections]
           WHERE DATALENGTH([OwnerId]) > 510 OR DATALENGTH([OwnerIssuer]) > 510)
    THROW 50000, 'Collections has an OwnerId or OwnerIssuer over 255 characters. Nothing was changed.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE [object_id] = OBJECT_ID(N'dbo.Collections')
                 AND [name] = N'IX_Collections_OwnerId_OwnerIssuer')
BEGIN
    BEGIN TRANSACTION;

    ALTER TABLE [dbo].[Collections]
        ALTER COLUMN [OwnerIssuer] nvarchar(255) COLLATE Latin1_General_100_BIN2 NULL;

    ALTER TABLE [dbo].[Collections]
        ALTER COLUMN [OwnerId] nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL;

    CREATE INDEX [IX_Collections_OwnerId_OwnerIssuer]
        ON [dbo].[Collections] ([OwnerId], [OwnerIssuer]);

    COMMIT TRANSACTION;
END;
