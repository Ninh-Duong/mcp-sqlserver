using McpSqlServer.Configuration;
using McpSqlServer.Investigation;
using McpSqlServer.Security;

namespace McpSqlServer.Mcp;

/// <summary>
/// Resolves per-environment <see cref="ConnectionOptions"/>, <see cref="ReadOnlyQueryExecutor"/>,
/// and <see cref="InvestigationService"/> instances. Every SQL path still runs through
/// <see cref="ReadOnlyQueryExecutor"/> (RULES #1).
/// </summary>
public sealed class MssqlEnvironmentRegistry
{
    public sealed record Entry(
        string Env,
        ConnectionOptions Options,
        ReadOnlyQueryExecutor Executor,
        InvestigationService Investigation);

    private readonly ConfigLoader.EnvironmentLoadResult _loaded;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public MssqlEnvironmentRegistry(ConfigLoader.EnvironmentLoadResult loaded)
    {
        _loaded = loaded;
        foreach (var (env, options) in loaded.Environments)
        {
            var executor = new ReadOnlyQueryExecutor(options);
            _entries[env] = new Entry(env, options, executor, new InvestigationService(executor));
        }
    }

    public static MssqlEnvironmentRegistry FromSingle(ConnectionOptions options, string env = "dev")
    {
        var map = new Dictionary<string, ConnectionOptions>(StringComparer.OrdinalIgnoreCase) { [env] = options };
        return new MssqlEnvironmentRegistry(new ConfigLoader.EnvironmentLoadResult(env, map, []));
    }

    public string DefaultEnv => _loaded.DefaultEnv;
    public IReadOnlyDictionary<string, ConnectionOptions> Environments => _loaded.Environments;

    public bool TryResolve(string? env, out Entry? entry, out string? error)
    {
        var key = string.IsNullOrWhiteSpace(env) ? _loaded.DefaultEnv : env.Trim().ToLowerInvariant();
        if (_entries.TryGetValue(key, out entry))
        {
            error = null;
            return true;
        }

        entry = null;
        error = $"Unknown environment '{key}'. Supported environments: {string.Join(", ", _entries.Keys.OrderBy(k => k, StringComparer.Ordinal))}.";
        return false;
    }

    public string LoginSource()
    {
        if (TryResolve(null, out var def, out _) && def is not null)
        {
            var source = ConfigLoader.LoginSource(def.Options.ConfigSources);
            if (!string.Equals(source, "unset", StringComparison.Ordinal)) return source;
        }

        foreach (var entry in _entries.Values)
        {
            var source = ConfigLoader.LoginSource(entry.Options.ConfigSources);
            if (!string.Equals(source, "unset", StringComparison.Ordinal)) return source;
        }

        return "unset";
    }
}
