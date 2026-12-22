-- ============================================
-- Test: Cross-database procedure calls
-- Run this on a local SQL Server instance
-- ============================================

-- Create two test databases
IF DB_ID('TestDbA') IS NULL CREATE DATABASE TestDbA;
IF DB_ID('TestDbB') IS NULL CREATE DATABASE TestDbB;
GO

-- ── Database B: the "shared" database with utility procs ──
USE TestDbB;
GO

CREATE OR ALTER PROCEDURE dbo.LogAuditEntry
    @Action NVARCHAR(100),
    @Details NVARCHAR(500)
AS
BEGIN
    -- In real life this would insert into an audit table
    PRINT 'Audit: ' + @Action + ' - ' + @Details;
END
GO

CREATE OR ALTER PROCEDURE dbo.SendNotification
    @Recipient NVARCHAR(100),
    @Message NVARCHAR(500)
AS
BEGIN
    PRINT 'Notification to ' + @Recipient + ': ' + @Message;
END
GO

CREATE OR ALTER PROCEDURE dbo.ValidatePermission
    @UserId INT,
    @Permission NVARCHAR(100)
AS
BEGIN
    PRINT 'Checking permission ' + @Permission + ' for user ' + CAST(@UserId AS NVARCHAR);
END
GO

-- ── Database A: the "main" database that calls into B ──
USE TestDbA;
GO

CREATE TABLE dbo.Orders (
    OrderId INT PRIMARY KEY IDENTITY,
    CustomerId INT NOT NULL,
    OrderDate DATETIME DEFAULT GETDATE(),
    Total DECIMAL(18,2)
);
GO

CREATE TABLE dbo.Customers (
    CustomerId INT PRIMARY KEY IDENTITY,
    Name NVARCHAR(100),
    Email NVARCHAR(200)
);
GO

CREATE OR ALTER PROCEDURE dbo.CreateOrder
    @CustomerId INT,
    @Total DECIMAL(18,2)
AS
BEGIN
    -- Cross-db call: validate permission
    EXEC TestDbB.dbo.ValidatePermission @CustomerId, 'CreateOrder';

    INSERT INTO dbo.Orders (CustomerId, Total) VALUES (@CustomerId, @Total);

    -- Cross-db call: log audit
    EXEC TestDbB.dbo.LogAuditEntry 'OrderCreated', 'New order created';

    -- Cross-db call: send notification
    EXEC TestDbB.dbo.SendNotification 'admin@test.com', 'New order placed';
END
GO

CREATE OR ALTER PROCEDURE dbo.ProcessOrder
    @OrderId INT
AS
BEGIN
    -- Local call
    EXEC dbo.CreateOrder 1, 99.99;

    -- Cross-db call
    EXEC TestDbB.dbo.LogAuditEntry 'OrderProcessed', 'Order processed';
END
GO

CREATE OR ALTER PROCEDURE dbo.GetCustomerOrders
    @CustomerId INT
AS
BEGIN
    SELECT o.*, c.Name, c.Email
    FROM dbo.Orders o
    JOIN dbo.Customers c ON o.CustomerId = c.CustomerId
    WHERE o.CustomerId = @CustomerId;

    -- Cross-db call
    EXEC TestDbB.dbo.LogAuditEntry 'OrdersViewed', 'Customer orders retrieved';
END
GO

PRINT 'Done! Connect DbAnalyser to TestDbA and check execution chains.';
PRINT 'Expected chains:';
PRINT '  ProcessOrder -> CreateOrder -> TestDbB.dbo.ValidatePermission (ext)';
PRINT '                              -> TestDbB.dbo.LogAuditEntry (ext)';
PRINT '                              -> TestDbB.dbo.SendNotification (ext)';
PRINT '               -> TestDbB.dbo.LogAuditEntry (ext)';
GO
