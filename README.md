# DbAnalyser

**Analyse and visualize SQL Server, PostgreSQL and Oracle databases.** DbAnalyser shows how tables, views, procedures and functions depend on each other, what may break when you change one, and where indexes, keys and schema quality can be improved.

**[Download for Windows](https://github.com/ssoellinger/DbAnalyser/releases/latest)** as installer or portable zip.

![What breaks? shows in 3D which views, procedures and functions a change of a table can reach](docs/images/what-breaks.gif)

![SQL editor with object browser and query results](docs/images/sql-editor.png)

Available as a **desktop app** with interactive visualizations, as a **CLI** for reports, and as an **MCP server** for AI assistants.

## Features

### 6 Built-in Analyzers

| Analyzer | What it does |
|----------|-------------|
| **Schema** | Extracts tables, views, stored procedures, functions, triggers, synonyms, sequences, user-defined types, and SQL Agent jobs with full column/index/FK details |
| **Data Profiling** | Row counts, null/distinct counts, and min/max values per column. Reads whole tables, so tables with more than 5 million rows are left out |
| **Relationships** | Detects explicit foreign keys and **implicit relationships** via naming conventions with confidence scoring (e.g. `OrderId` -> `Orders.Id`) |
| **Quality** | Finds missing primary keys, unindexed FKs, naming violations, `NVARCHAR(MAX)` usage, orphaned tables, and generates FK suggestion SQL |
| **Usage** | Rates objects as Active/Low/Unused/Unknown from the reads and executions the database has counted, and from dependencies |
| **Indexing** | Inventory of all indexes with usage stats, unused index detection, missing index recommendations, and duplicate index detection |

### Desktop App

- Interactive **Entity-Relationship Diagram** (drag, zoom, color-coded by schema, cross-database FK support)
- **Force-directed dependency graph** with database clustering, hulls, and cross-database edges
- **Dependency Explorer** — search for any object, see its dependency neighborhood as a force graph with depth control (1–5 hops) and importance/impact stats
- **3D Explorer** — walk from object to object in 3D: what it uses is above, what depends on it is below. Select an object to see what it is linked to, or ask what may break when it changes. Fly around freely and move objects to where you want them
- **Dashboard** with stat cards and largest-table chart
- Tabbed schema browser with inline SQL definitions
- Data profiling with sortable column statistics
- Quality issues sorted by severity with actionable recommendations
- Index inventory with seek/scan/lookup/update counters
- **Server mode** - connect without specifying a database to analyze all user databases at once
- **Save & open sessions** - export analysis to `.dba` files and reopen later without a database connection
- Real-time progress via SignalR
- Encrypted credential storage via OS keychain
- Connection history
- **Cross-database support** — procedure calls, dependencies, DML references, and FK edges shown across databases

### Query Engine

- **SQL editor** with schema-aware IntelliSense, syntax highlighting, and SQL formatting
- **Multiple query tabs** with independent state
- Execute full query (Ctrl+Enter) or single statement at cursor (Ctrl+D)
- **Database switching** dropdown for cross-database queries
- **Configurable max rows** (100–10,000 or All). Your SQL is sent exactly as written, reading just stops at the limit
- **Configurable timeout** (10s–300s or None)
- **Execution plan** tree view with color-coded operators and scan warnings
- **STATISTICS IO** (opt-in) with structured table showing logical/physical reads per table
- **Column statistics** tab — min, max, avg, distinct count, null % per column
- **Export results** as CSV, JSON, or SQL INSERT (download or clipboard)
- **Virtual scrolling** with paginated results (50/100/200/1000 rows per page)
- **Search & filter** results with match count and text highlighting
- **Transaction support** — BEGIN, COMMIT, ROLLBACK. The app always shows whether the database still has the transaction open
- **Query history** scoped per connection with database name
- **Save & load** named queries per connection
- **Pin results** for side-by-side comparison (up to 3)
- Duplicate column resolution for JOINs (shows `Table.Column`)
- **Semantic error marking** — unknown table/view names underlined, keyword typo detection
- **Error line jump** — auto-jumps editor to error location with clickable button
- Session expired detection with reconnect banner

### Code Intelligence

- **Code Search** — full-text search across all SQL definitions with regex, case-sensitive, and history
- **Column Usage** search — pick a table + column, find all objects that reference it (alias-aware, no false positives)
- **Object Explorer** with type/database filters, usage indicators, and sort by name/modified
- **Execution chain** — procedure call hierarchy with cross-database support
- **DML Summary** — table operations at a glance (SELECT/INSERT/UPDATE/DELETE)
- **Mini ERD** — FK graph popup from any table
- **Ctrl+Click navigation** — click identifiers to jump to definitions
- **Flow-order Outline** — SELECT, INSERT, UPDATE, DELETE, EXEC, IF/WHILE, RETURN, THROW

### CLI

- Console output with formatted tables (Spectre.Console)
- HTML report generation
- JSON export for automation/CI pipelines

### MCP Server for AI Assistants

- Lets Claude and other assistants ask about the structure, dependencies, quality, indexes and usage of a database
- **Read-only**: there is no tool that runs SQL, so an assistant cannot change anything
- **No table data**: names, source code, statistics and counts, but never the values stored in tables

## Database Support

- **SQL Server** 2019+ (Windows Auth & SQL Auth)
- **PostgreSQL** 12+
- **Oracle** 12c+

## Tech Stack

| Layer | Technologies |
|-------|-------------|
| Core | .NET 10, Microsoft.Data.SqlClient, Npgsql, Oracle.ManagedDataAccess |
| API | ASP.NET Core Web API, SignalR, Serilog |
| Desktop | Electron 45, React 19, TypeScript 7, Vite 8, Tailwind CSS 4 |
| State | Zustand 5 |
| Visualizations | React Flow 13 (ERD), Dagre 3, 3d-force-graph with three.js, TanStack React Table 9, TanStack Virtual 3 |
| Editor | CodeMirror 6 (SQL syntax, autocomplete, lint), sql-formatter |
| CLI | System.CommandLine, Spectre.Console |

## Project Structure

```
DbAnalyser.sln
├── DbAnalyser.Core/          # Analyzers, providers, models (shared library)
├── DbAnalyser.Api/           # REST API + SignalR hub
├── DbAnalyser.Mcp/           # MCP server for AI assistants
├── DbAnalyser.Desktop/       # Electron + React app
├── DbAnalyser/               # CLI tool
├── DbAnalyser.Tests/         # Unit tests
└── DbAnalyser.IntegrationTests/  # Integration tests (Docker)
```

## Getting Started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Node.js 22+](https://nodejs.org/) (for the desktop app)

### Desktop App (Development)

```bash
# Build the .NET backend
dotnet build DbAnalyser.Api

# Install frontend dependencies
cd DbAnalyser.Desktop
npm install

# Start the app (launches Electron + auto-starts the API on port 5174)
npm run dev
```

> The Electron app automatically starts the API process - no need to run it separately.

### CLI

```bash
# Run with a connection string
dotnet run --project DbAnalyser -- \
  --connection-string "Server=localhost;Database=MyDb;Trusted_Connection=true" \
  --format Console

# Generate an HTML report
dotnet run --project DbAnalyser -- \
  -cs "Server=localhost;Database=MyDb;Trusted_Connection=true" \
  -f Html \
  -o report.html

# Generate JSON output
dotnet run --project DbAnalyser -- \
  -cs "Server=localhost;Database=MyDb;Trusted_Connection=true" \
  -f Json \
  -o report.json

# Select specific analyzers
dotnet run --project DbAnalyser -- \
  -cs "..." \
  -a schema profiling relationships quality
```

**CLI Options:**

| Option | Alias | Description | Default |
|--------|-------|-------------|---------|
| `--connection-string` | `-cs` | Database connection string | from appsettings.json |
| `--format` | `-f` | `Console`, `Html`, or `Json` | `Console` |
| `--output` | `-o` | Output file path | stdout |
| `--analyzers` | `-a` | Analyzers to run | `schema profiling relationships quality` |

### API (Standalone)

```bash
dotnet run --project DbAnalyser.Api -- --port=5000
```

Requests need the header `Authorization: Bearer <token>`. Choose the token with the environment variable `DBANALYSER_API_TOKEN`; without it, the API creates one and prints it.

### MCP Server

```bash
dotnet publish DbAnalyser.Mcp -c Release -o mcp
```

This creates `mcp/DbAnalyser.Mcp.exe` (without `.exe` on macOS and Linux). An assistant starts it itself. For Claude Code:

```bash
claude mcp add dbanalyser \
  -e DBANALYSER_MCP_PROVIDER=postgresql \
  -e "DBANALYSER_MCP_CONNECTION_STRING=Host=localhost;Database=shop;Username=reader;Password=..." \
  -- /full/path/to/mcp/DbAnalyser.Mcp.exe
```

Other assistants, such as Claude Desktop, use a configuration file:

```json
{
  "mcpServers": {
    "dbanalyser": {
      "command": "C:\\full\\path\\to\\mcp\\DbAnalyser.Mcp.exe",
      "env": {
        "DBANALYSER_MCP_PROVIDER": "sqlserver",
        "DBANALYSER_MCP_CONNECTION_STRING": "Server=localhost;Database=Shop;Trusted_Connection=true;TrustServerCertificate=true"
      }
    }
  }
}
```

The provider is `sqlserver`, `postgresql` or `oracle`. A connection string that names a database is limited to it. Without one, all databases of the server can be analysed; for Oracle, these are all schemas the user can see.

| Tool | What it answers |
|------|-----------------|
| `list_databases` | Which databases are there? |
| `get_overview` | How big is it, what is most connected, where are problems? |
| `search_objects` | Where is something named or used in source code? |
| `describe_table` | Columns, indexes, foreign keys, likely relationships, triggers |
| `get_source_code` | Source code of a view, procedure, function, trigger or type |
| `get_dependencies` | What breaks if I change this? |
| `find_quality_issues` | Missing keys, foreign keys without index, naming and more |
| `analyze_indexes` | Missing, unused and duplicate indexes |
| `find_unused_objects` | What is probably not used any more? |
| `profile_table` | Number of rows, empty and different values per column |
| `refresh` | Reads the database again after a change |

Before you connect it:

- **Use a database user that may only read.** The assistant stores the connection string, with its password, in its configuration file.
- **Some answers need more rights.** Without them, the server says what is missing:
  - SQL Server: `GRANT VIEW DEFINITION` for source code and dependencies, `GRANT VIEW SERVER STATE` for index and usage statistics
  - Oracle: `GRANT SELECT ANY DICTIONARY` for index and usage statistics
- **Names and source code go to the provider of the assistant.** If a procedure contains a password or personal data, that goes along.

## Building for Distribution

```bash
cd DbAnalyser.Desktop

# Full distribution build:
# 1. Publishes the .NET API as a self-contained single-file exe
# 2. Runs Electron Forge to produce installer + portable zip
npm run dist
```

Output in `DbAnalyser.Desktop/out/make/`:
- `DbAnalyser-{version} Setup.exe` - Windows installer (Squirrel)
- `DbAnalyser-win32-x64-{version}.zip` - Portable zip

## Save & Open Sessions

Analysis results can be saved to `.dba` files (JSON) and reopened later without a database connection. The file stores only analysis results - no credentials or connection strings.

- **Save**: Click the Save button in the header after running analyzers
- **Open**: Click "Open Saved Analysis" on the connection page

## Server Mode

Connect to a SQL Server instance without specifying a database to analyze all user databases at once. The dashboard shows database badges, and profiling/usage pages include a database picker for filtering.

## License

[MIT](LICENSE)
