-- Create external DB procs that the chain calls into
USE DbAnalyserExternal;
GO

CREATE OR ALTER PROCEDURE dbo.usp_ExternalAudit
AS
BEGIN
    PRINT 'External audit logged';
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_ExternalNotify
AS
BEGIN
    EXEC dbo.usp_ExternalAudit;
    PRINT 'External notification sent';
END
GO

-- Add cross-db calls to the chain in DbAnalyserTestDb
USE DbAnalyserTestDb;
GO

CREATE OR ALTER PROCEDURE dbo.usp_Chain_Level1
AS
BEGIN
    SELECT * FROM dbo.Orders;
    SELECT * FROM dbo.Customers;
    EXEC DbAnalyserExternal.dbo.usp_ExternalAudit;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Chain_Level5_EntryPoint
AS
BEGIN
    SET NOCOUNT ON;
    EXEC dbo.usp_Chain_Level4;
    EXEC dbo.usp_Chain_Level2;
    EXEC DbAnalyserExternal.dbo.usp_ExternalNotify;
END
GO

PRINT 'Cross-db chain ready!';
PRINT 'Level1 callees: Orders, Customers, DbAnalyserExternal.dbo.usp_ExternalAudit';
PRINT 'Level5 callees: Level4, Level2, DbAnalyserExternal.dbo.usp_ExternalNotify';
GO
