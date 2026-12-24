#pragma warning disable IDE1006 // Parameter names are snake_case on purpose: they are the MCP tool argument names (hub standard).

using System.ComponentModel;
using System.Text.Json;
using McpSqlServer.Investigation;
using McpSqlServer.Security;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpSqlServer.Mcp;

/// <summary>
/// The MCP surface. Rules (docs/RULES.md): every tool is ReadOnly = true; no tool touches SqlClient directly;
/// database access goes only through <see cref="InvestigationService"/> / <see cref="SqlServerService"/> -> <see cref="ReadOnlyQueryExecutor"/>.
/// </summary>
[McpServerToolType]
public sealed class SqlTools
{
    private const string EnvDescription = "Environment: dev, stg, prod (defaults to default_env).";

    private readonly MssqlEnvironmentRegistry _registry;
    private readonly SqlServerService _catalog;

    [ActivatorUtilitiesConstructor]
    public SqlTools(MssqlEnvironmentRegistry registry, SqlServerService catalog)
    {
        _registry = registry;
        _catalog = catalog;
    }

    public SqlTools(
        ConnectionOptions options,
        ReadOnlyQueryExecutor executor,
        InvestigationService investigation,
        SqlServerService catalog)
        : this(MssqlEnvironmentRegistry.FromSingle(options), catalog)
    {
        _ = executor;
        _ = investigation;
    }

    // ---- server / catalog ----------------------------------------------------------------------

    [McpServerTool(Name = "check_connection", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Check connectivity and report the server version, whether the login could write (write_capable), and where each config group came from (config_source: env|hub|local|default|unset). Use it to explain a failed call, not as a warm-up.")]
    public async Task<CallToolResult> CheckConnection(
        [Description(EnvDescription)] string? env = null,
        CancellationToken cancellationToken = default)
    {
        if (!_registry.TryResolve(env, out var entry, out var error)) return ToolResults.Error(error!);
        var result = await _catalog.TestConnectionAsync(entry!.Options, cancellationToken, entry.Env);
        return ToolResults.From(result, result.Success);
    }

    [McpServerTool(Name = "list_databases", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("List the databases this MCP is allowed to query (system databases are excluded unless allowed_databases says otherwise), with state and access.")]
    public async Task<CallToolResult> ListDatabases(
        [Description(EnvDescription)] string? env = null,
        CancellationToken cancellationToken = default)
    {
        if (!_registry.TryResolve(env, out var entry, out var error)) return ToolResults.Error(error!);
        var result = await _catalog.ListDatabasesAsync(entry!.Options, cancellationToken);
        return ToolResults.From(result, result.Success);
    }

    [McpServerTool(Name = "list_tables", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("List tables and views of a database with approximate row counts. Filter by schema and/or a name fragment (e.g. 'order' matches %order%).")]
    public async Task<CallToolResult> ListTables(
        [Description("Database name (see list_databases).")] string database,
        [Description("Optional schema filter, e.g. 'dbo'.")] string? schema = null,
        [Description("Optional name fragment or LIKE pattern.")] string? name_like = null,
        [Description("Max items (1-500, default 100).")] int limit = 100,
        [Description(EnvDescription)] string? env = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(database)) return Required("database");
        if (!_registry.TryResolve(env, out var entry, out var error)) return ToolResults.Error(error!);
        var result = await entry!.Investigation.ListTablesAsync(database.Trim(), schema, name_like, limit, cancellationToken);
        return ToolResults.From(result, result.Success);
    }

    [McpServerTool(Name = "describe_table", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Live structure of a table or view: columns (type, nullable, PK, identity, default), foreign keys in both directions, indexes and triggers. Use it to learn how tables relate before querying.")]
    public async Task<CallToolResult> DescribeTable(
        [Description("Database name.")] string database,
        [Description("'Orders' or 'dbo.Orders'.")] string table,
        [Description(EnvDescription)] string? env = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(database)) return Required("database");
        if (string.IsNullOrWhiteSpace(table)) return Required("table");
        if (!_registry.TryResolve(env, out var entry, out var error)) return ToolResults.Error(error!);
        var result = await entry!.Investigation.DescribeTableAsync(database.Trim(), table, cancellationToken);
        return ToolResults.From(result, result.Success);
    }

    [McpServerTool(Name = "find_columns", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Find which tables hold a column, e.g. 'OrderId' or 'customer'. Searches one database, or every allowed database when 'database' is omitted. Use it to follow an id from a log or ticket to the tables that store it.")]
    public async Task<CallToolResult> FindColumns(
        [Description("Column name fragment or LIKE pattern.")] string name_like,
        [Description("Optional database; omit to search all allowed databases.")] string? database = null,
        [Description("Max matches (1-200, default 50).")] int limit = 50,
        [Description(EnvDescription)] string? env = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name_like)) return Required("name_like");
        if (!_registry.TryResolve(env, out var entry, out var error)) return ToolResults.Error(error!);
        var result = await entry!.Investigation.FindColumnsAsync(name_like, database, limit, cancellationToken);
        return ToolResults.From(result, result.Success);
    }

    // ---- reading data ---------------------------------------------------------------------------

    [McpServerTool(Name = "lookup_rows", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Read rows from one table or view WITHOUT writing SQL. filters is an AND list of {column, op, value}; op is one of = != > >= < <= like contains in is_null is_not_null ('in' takes a value array). Example: filters=[{\"column\":\"OrderId\",\"op\":\"=\",\"value\":123}], order_by=[{\"column\":\"CreatedDate\",\"desc\":true}]. Values are always sent as parameters. The generated SQL is returned in 'sql'.")]
    public async Task<CallToolResult> LookupRows(
        [Description("Database name.")] string database,
        [Description("'Orders' or 'dbo.Orders'.")] string table,
        [Description("Conditions combined with AND.")] LookupFilter[]? filters = null,
        [Description("Sort: [{column, desc}].")] LookupOrder[]? order_by = null,
        [Description("Columns to return; default all.")] string[]? columns = null,
        [Description("Max rows (1-1000, default 20).")] int limit = 20,
        [Description(EnvDescription)] string? env = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(database)) return Required("database");
        if (string.IsNullOrWhiteSpace(table)) return Required("table");
        if (!_registry.TryResolve(env, out var entry, out var error)) return ToolResults.Error(error!);
        var result = await entry!.Investigation.LookupRowsAsync(database.Trim(), table, filters, order_by, columns, limit, cancellationToken);
        return ToolResults.From(result, result.Success);
    }

    [McpServerTool(Name = "get_related_rows", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Given one row (by primary key or key_column), follow foreign keys in both directions and return the parent and child rows around it (depth 1 or 2). Use it to see everything connected to a failing record. Capped at 24 queries.")]
    public async Task<CallToolResult> GetRelatedRows(
        [Description("Database name.")] string database,
        [Description("'Orders' or 'dbo.Orders'.")] string table,
        [Description("Value of the key column (string or number).")] JsonElement key_value,
        [Description("Key column; default is the single-column primary key.")] string? key_column = null,
        [Description("1 (default) or 2.")] int depth = 1,
        [Description("Rows fetched per relation (1-20, default 5).")] int rows_per_relation = 5,
        [Description(EnvDescription)] string? env = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(database)) return Required("database");
        if (string.IsNullOrWhiteSpace(table)) return Required("table");
        if (!_registry.TryResolve(env, out var entry, out var error)) return ToolResults.Error(error!);
        var result = await entry!.Investigation.GetRelatedRowsAsync(database.Trim(), table, key_column, key_value, depth, rows_per_relation, cancellationToken);
        return ToolResults.From(result, result.Success);
    }

    [McpServerTool(Name = "run_select", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Run ONE read-only SELECT (CTEs allowed). Anything else is rejected before it reaches the server: INSERT/UPDATE/DELETE/TRUNCATE/DROP/EXEC, multiple statements, SELECT INTO, OPENROWSET/OPENQUERY, linked servers, lock hints. Runs in a transaction that is always rolled back, with row/size limits; password/token/secret columns are masked. Prefer lookup_rows when a simple filter is enough.")]
    public async Task<CallToolResult> RunSelect(
        [Description("Database name.")] string database,
        [Description("A single SELECT statement.")] string query,
        [Description("Max rows (1-1000, default from config, usually 100).")] int? max_rows = null,
        [Description(EnvDescription)] string? env = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(database)) return Required("database");
        if (string.IsNullOrWhiteSpace(query)) return Required("query");
        if (!_registry.TryResolve(env, out var entry, out var error)) return ToolResults.Error(error!);
        var result = await entry!.Executor.RunSelectAsync(query, database.Trim(), max_rows, cancellationToken: cancellationToken);
        return ToolResults.From(result, result.Success);
    }

    [McpServerTool(Name = "explain_select", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Return the ESTIMATED execution plan of a SELECT without running it: total cost, most expensive operators, table/index scans, plan warnings and missing-index suggestions. Use it when the issue is a slow query.")]
    public async Task<CallToolResult> ExplainSelect(
        [Description("Database name.")] string database,
        [Description("A single SELECT statement.")] string query,
        [Description(EnvDescription)] string? env = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(database)) return Required("database");
        if (string.IsNullOrWhiteSpace(query)) return Required("query");
        if (!_registry.TryResolve(env, out var entry, out var error)) return ToolResults.Error(error!);
        var result = await entry!.Investigation.ExplainSelectAsync(database.Trim(), query, cancellationToken);
        return ToolResults.From(result, result.Success);
    }

    [McpServerTool(Name = "get_object_definition", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Read the live source of a view, stored procedure, function or trigger (up to 60,000 characters). Use it to understand the logic that produced a bad value.")]
    public async Task<CallToolResult> GetObjectDefinition(
        [Description("Database name.")] string database,
        [Description("'sp_GetOrder' or 'dbo.sp_GetOrder'.")] string name,
        [Description(EnvDescription)] string? env = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(database)) return Required("database");
        if (string.IsNullOrWhiteSpace(name)) return Required("name");
        if (!_registry.TryResolve(env, out var entry, out var error)) return ToolResults.Error(error!);
        var result = await entry!.Investigation.GetObjectDefinitionAsync(database.Trim(), name, cancellationToken);
        return ToolResults.From(result, result.Success);
    }

    // ---- offline snapshot (written by the CLI `scan`; never touches the database) ---------------

    [McpServerTool(Name = "search_context", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Instant search of the OFFLINE schema snapshot (tables, columns, procedures, views, functions, triggers, cross-database dependencies) across all scanned databases. Cheap: try it before querying the live server.")]
    public async Task<CallToolResult> SearchContext(
        [Description("Name or keyword to locate.")] string query,
        [Description("Optional server alias, e.g. DEV. With env, it must be the alias configured for that env.")] string? server_alias = null,
        [Description("Optional database filter.")] string? database = null,
        [Description("all (default) | table | column | routine | procedure | view | function | trigger | dependency")] string target = "all",
        [Description("Max matches (1-50, default 10).")] int limit = 10,
        [Description("Include columns/parameters in each match (default false).")] bool include_details = false,
        [Description(EnvDescription)] string? env = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return Required("query");
        if (!_registry.TryResolve(env, out var entry, out var error)) return ToolResults.Error(error!);
        if (!TrySnapshotAlias(env, server_alias, entry!, out var alias, out error)) return ToolResults.Error(error!);
        var result = await AiContextRenderer.SearchContextAsync(
            entry!.Options.ContextDirectory, query, database, target, Math.Clamp(limit, 1, 50), alias, include_details, cancellationToken);
        return ToolResults.From(result, result.Success);
    }

    [McpServerTool(Name = "get_object_context", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Exact compact definition of one table, view, procedure, function or trigger from the OFFLINE snapshot, without loading large files.")]
    public async Task<CallToolResult> GetObjectContext(
        [Description("Database name.")] string database,
        [Description("Object name, e.g. 'Orders' or 'dbo.sp_GetOrder'.")] string name,
        [Description("Optional server alias; defaults to the configured one. With env, it must be the alias configured for that env.")] string? server_alias = null,
        [Description("Optional: table | view | procedure | function | trigger | dependency")] string? type = null,
        [Description(EnvDescription)] string? env = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(database)) return Required("database");
        if (string.IsNullOrWhiteSpace(name)) return Required("name");
        if (!_registry.TryResolve(env, out var entry, out var error)) return ToolResults.Error(error!);
        if (!TrySnapshotAlias(env, server_alias, entry!, out var alias, out error)) return ToolResults.Error(error!);
        var result = await AiContextRenderer.GetObjectContextAsync(
            entry!.Options.ContextDirectory, alias ?? entry.Options.ServerAlias, database.Trim(), name, type, cancellationToken);
        return result.Found ? ToolResults.Text(result.Text) : ToolResults.Error(result.Text);
    }

    [McpServerTool(Name = "check_schema_drift", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Compare the live databases with the offline snapshot (new EF migrations or DDL changes). Tells you whether search_context / get_object_context can still be trusted. Pass 'database' to check one database quickly.")]
    public async Task<CallToolResult> CheckSchemaDrift(
        [Description("Optional database (see list_databases); omit to check every allowed online database.")] string? database = null,
        [Description(EnvDescription)] string? env = null,
        CancellationToken cancellationToken = default)
    {
        if (!_registry.TryResolve(env, out var entry, out var error)) return ToolResults.Error(error!);
        var cached = await ServerRegistryReader.LoadMigrationsAsync(entry!.Options.ContextDirectory, entry.Options.ServerAlias, cancellationToken);
        var result = await _catalog.CheckSchemaDriftAsync(entry.Options, cached, cancellationToken, string.IsNullOrWhiteSpace(database) ? null : database.Trim());
        return ToolResults.From(result, result.Success);
    }

    /// <summary>
    /// The server whose snapshot may be read. A named env reads only its own server: batonworks turns access on or off per env,
    /// so server_alias must not select another one. Without env, server_alias as given, or null when it is empty.
    /// </summary>
    private static bool TrySnapshotAlias(string? env, string? server_alias, MssqlEnvironmentRegistry.Entry entry, out string? alias, out string? error)
    {
        var requested = string.IsNullOrWhiteSpace(server_alias) ? null : server_alias.Trim();
        var configured = entry.Options.ServerAlias;
        error = null;
        alias = string.IsNullOrWhiteSpace(env) ? requested : configured;
        if (string.IsNullOrWhiteSpace(env)) return true;

        if (string.IsNullOrWhiteSpace(configured))
            error = "The server alias of the given 'env' is not configured, so its snapshot cannot be selected.";
        else if (requested is not null && !requested.Equals(configured, StringComparison.OrdinalIgnoreCase))
            error = "Parameters 'env' and 'server_alias' must select the same server. Omit 'server_alias' to read the snapshot of 'env'.";
        return error is null;
    }

    private static CallToolResult Required(string parameter) => ToolResults.Error($"Parameter '{parameter}' is required.");
}
