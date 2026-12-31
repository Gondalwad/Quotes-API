-- Same change as migration AddQuoteIsDeleted, for databases that EF Core
-- does not migrate (Azure SQL). Safe to run more than once.
--
-- Existing quotes, and inserts that do not mention the column, get 0.
SET XACT_ABORT ON;

IF COL_LENGTH(N'dbo.Quotes', N'IsDeleted') IS NULL
    ALTER TABLE [dbo].[Quotes]
        ADD [IsDeleted] bit NOT NULL DEFAULT CAST(0 AS bit);
