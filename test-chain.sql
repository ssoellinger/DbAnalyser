USE DbAnalyserTestDb;
GO

CREATE OR ALTER PROCEDURE dbo.usp_Chain_Level1
AS
BEGIN
    SELECT * FROM dbo.Orders;
    SELECT * FROM dbo.Customers;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Chain_Level2
AS
BEGIN
    EXEC dbo.usp_Chain_Level1;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Chain_Level3
AS
BEGIN
    EXEC dbo.usp_Chain_Level2;
    SELECT * FROM dbo.Products;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Chain_Level4
AS
BEGIN
    EXEC dbo.usp_Chain_Level3;
    EXEC dbo.usp_Chain_Level1;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Chain_Level5_EntryPoint
AS
BEGIN
    SET NOCOUNT ON;
    EXEC dbo.usp_Chain_Level4;
    EXEC dbo.usp_Chain_Level2;
END
GO

PRINT 'Done! Open usp_Chain_Level1 and check Call Chain:';
PRINT '  Callers: Level2 -> Level3 -> Level4 -> Level5';
PRINT '  Callees: Orders, Customers';
GO
