USE DbAnalyserTestDb;
GO

-- Create additional schemas
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = 'hr')
    EXEC('CREATE SCHEMA hr');
GO

IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = 'sales')
    EXEC('CREATE SCHEMA sales');
GO

-- HR schema tables
CREATE TABLE hr.Employees (
    Id INT PRIMARY KEY IDENTITY,
    FirstName NVARCHAR(100) NOT NULL,
    LastName NVARCHAR(100) NOT NULL,
    Email NVARCHAR(200),
    DepartmentId INT,
    HireDate DATE DEFAULT GETDATE(),
    Salary DECIMAL(18,2)
);
GO

CREATE TABLE hr.Departments (
    Id INT PRIMARY KEY IDENTITY,
    Name NVARCHAR(100) NOT NULL,
    ManagerId INT,
    Budget DECIMAL(18,2)
);
GO

CREATE TABLE hr.TimeEntries (
    Id INT PRIMARY KEY IDENTITY,
    EmployeeId INT NOT NULL REFERENCES hr.Employees(Id),
    WorkDate DATE NOT NULL,
    Hours DECIMAL(5,2) NOT NULL
);
GO

-- Sales schema tables
CREATE TABLE sales.Quotes (
    Id INT PRIMARY KEY IDENTITY,
    CustomerId INT NOT NULL,
    QuoteDate DATE DEFAULT GETDATE(),
    TotalAmount DECIMAL(18,2),
    Status NVARCHAR(20) DEFAULT 'Draft'
);
GO

CREATE TABLE sales.QuoteItems (
    Id INT PRIMARY KEY IDENTITY,
    QuoteId INT NOT NULL REFERENCES sales.Quotes(Id),
    ProductId INT NOT NULL,
    Quantity INT NOT NULL,
    UnitPrice DECIMAL(18,2) NOT NULL
);
GO

CREATE TABLE sales.Commissions (
    Id INT PRIMARY KEY IDENTITY,
    EmployeeId INT NOT NULL,
    OrderId INT NOT NULL,
    CommissionRate DECIMAL(5,4),
    Amount DECIMAL(18,2)
);
GO

-- Sales schema procs
CREATE OR ALTER PROCEDURE sales.usp_GetQuoteSummary
    @CustomerId INT
AS
BEGIN
    SELECT q.Id, q.QuoteDate, q.TotalAmount, q.Status,
           COUNT(qi.Id) AS ItemCount
    FROM sales.Quotes q
    JOIN sales.QuoteItems qi ON q.Id = qi.QuoteId
    WHERE q.CustomerId = @CustomerId
    GROUP BY q.Id, q.QuoteDate, q.TotalAmount, q.Status;
END
GO

-- HR schema view
CREATE OR ALTER VIEW hr.vw_EmployeeDepartments AS
SELECT e.FirstName, e.LastName, e.Email, d.Name AS Department, e.Salary
FROM hr.Employees e
LEFT JOIN hr.Departments d ON e.DepartmentId = d.Id;
GO

PRINT 'Schemas created: hr, sales';
PRINT 'Tables: hr.Employees, hr.Departments, hr.TimeEntries, sales.Quotes, sales.QuoteItems, sales.Commissions';
PRINT 'Procs: sales.usp_GetQuoteSummary';
PRINT 'Views: hr.vw_EmployeeDepartments';
GO
