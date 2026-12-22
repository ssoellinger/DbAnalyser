using System.Collections.Concurrent;
using System.Data.Common;
using DbAnalyser.Analyzers;
using DbAnalyser.Models.Profiling;
using DbAnalyser.Models.Schema;
using DbAnalyser.Providers;
using ModelContextProtocol;

namespace DbAnalyser.Mcp;

/// <summary>Runs the analyzers when a tool needs them and remembers the results for each database.</summary>
public class DatabaseAnalyses(ConnectionSettings settings, IEnumerable<IAnalyzer> analyzers)
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _databasesLock = new(1, 1);
    private DatabaseList? _databases;

    public string ProviderType => settings.Bundle.ProviderType;
    private IDbProviderFactory Factory => settings.Bundle.Factory;

    /// <summary>The databases this connection may analyze. A connection string that names a database is limited to it.</summary>
    public async Task<DatabaseList> GetDatabasesAsync(CancellationToken ct)
    {
        await _databasesLock.WaitAsync(ct);
        try
        {
            return _databases ??= await WithErrorsAsync(async () =>
            {
                var severalDatabases = Factory.IsServerMode(settings.ConnectionString);
                await using var provider = await Factory.CreateAsync(
                    severalDatabases ? Factory.SetDatabase(settings.ConnectionString, Factory.DefaultSystemDatabase) : settings.ConnectionString, ct);
                if (!severalDatabases)
                    return new DatabaseList(provider.ServerName, [provider.DatabaseName], provider.DatabaseName);

                var names = await settings.Bundle.ServerQueries.EnumerateDatabasesAsync(provider, ct);
                var preferred = names.Count == 1 ? names[0]
                    : names.FirstOrDefault(name => name.Equals(provider.DefaultQueryDatabase, StringComparison.OrdinalIgnoreCase));
                return new DatabaseList(provider.ServerName, names, preferred);
            });
        }
        finally
        {
            _databasesLock.Release();
        }
    }

    /// <summary>The results of the analyzer and of everything it needs.</summary>
    public async Task<AnalysisResult> GetAsync(string? database, string analyzer, CancellationToken ct)
    {
        var name = await ResolveDatabaseAsync(database, ct);
        var entry = _entries.GetOrAdd(name, _ => new Entry());

        await entry.Lock.WaitAsync(ct);
        try
        {
            var result = entry.Result ??= new AnalysisResult { DatabaseName = name };
            var missing = AnalyzerDependencies.ResolveMissing(analyzer, result);
            if (missing.Count == 0) return result;

            // Analyzers may leave a partial result behind, so nothing is kept unless all of them succeed
            entry.Result = null;
            await UseDatabaseAsync(name, async context =>
            {
                foreach (var step in missing)
                    await Analyzer(step).AnalyzeAsync(context, result, ct);
            }, ct);
            ct.ThrowIfCancellationRequested();
            entry.Result = result;
            return result;
        }
        finally
        {
            entry.Lock.Release();
        }
    }

    /// <summary>Reads the whole table, so this is only done for one table at a time.</summary>
    public async Task<TableProfile> ProfileAsync(string? database, TableInfo table, CancellationToken ct)
    {
        var name = await ResolveDatabaseAsync(database, ct);
        var result = new AnalysisResult { Schema = new DatabaseSchema { Tables = [table] } };
        await UseDatabaseAsync(name, context => Analyzer("profiling").AnalyzeAsync(context, result, ct), ct, readsData: true);
        return result.Profiles!.Single();
    }

    /// <summary>Forgets the results, so that the next tool reads the database again.</summary>
    public async Task ForgetAsync(CancellationToken ct)
    {
        await _databasesLock.WaitAsync(ct);
        _databases = null;
        _databasesLock.Release();

        // An analysis that is still running keeps its old entry and cannot bring old results back
        _entries.Clear();
    }

    private async Task<string> ResolveDatabaseAsync(string? database, CancellationToken ct)
    {
        var databases = await GetDatabasesAsync(ct);
        if (string.IsNullOrWhiteSpace(database))
            return databases.Default ?? throw new McpException(
                $"Several databases are available. Pass one of them as database: {string.Join(", ", databases.Names)}");

        return databases.Names.FirstOrDefault(name => name == database)
            ?? databases.Names.FirstOrDefault(name => name.Equals(database, StringComparison.OrdinalIgnoreCase))
            ?? throw new McpException($"Database '{database}' is not available. Available: {string.Join(", ", databases.Names)}");
    }

    private Task UseDatabaseAsync(string name, Func<AnalysisContext, Task> action, CancellationToken ct, bool readsData = false) => WithErrorsAsync(async () =>
    {
        var connectionString = Factory.IsServerMode(settings.ConnectionString)
            ? Factory.NormalizeConnectionString(Factory.SetDatabase(settings.ConnectionString, name))
            : settings.ConnectionString;
        await using var provider = await Factory.CreateAsync(connectionString, ct);
        await action(new AnalysisContext
        {
            Provider = provider,
            CatalogQueries = settings.Bundle.CatalogQueries,
            PerformanceQueries = settings.Bundle.PerformanceQueries,
            ServerQueries = settings.Bundle.ServerQueries,
            ProviderType = ProviderType
        });
        return true;
    }, readsData);

    /// <summary>
    /// Tells the client why the database refused, which it would otherwise not see. While data is read, the message
    /// may quote a value, such as "Conversion failed when converting the value 'Smith'", so it stays here.
    /// </summary>
    private static async Task<T> WithErrorsAsync<T>(Func<Task<T>> action, bool readsData = false)
    {
        try
        {
            return await action();
        }
        catch (DbException ex)
        {
            throw readsData
                ? new McpException("The database could not read this table. The reason is left out, because it may contain data. "
                    + "Possible reasons are a missing permission, a timeout or a computed column that fails.")
                : new McpException($"The database reported an error: {ex.Message}", ex);
        }
    }

    private IAnalyzer Analyzer(string name) => analyzers.Single(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private class Entry
    {
        public SemaphoreSlim Lock { get; } = new(1, 1);
        public AnalysisResult? Result { get; set; }
    }
}

/// <param name="Default">Used when a tool names no database, or null if one has to be chosen.</param>
public record DatabaseList(string Server, List<string> Names, string? Default);
