using System.ComponentModel;
using System.Text.Json;
using McpSqlServer.Investigation;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpSqlServer.Mcp;

/// <summary>
/// The Batonworks Child Protocol 1.1 (batonworks docs/child-protocol.md): the three tools only the Hub calls. They return
/// no database data and never run SQL; <c>baton_health</c> with check=connection runs the same login test as check_connection.
/// When a tool of <see cref="SqlTools"/> is added, renamed or changes kind, access group or environment argument, update
/// <see cref="Manifest"/> in the same change (batonworks checks it with scripts/check_child.py).
/// </summary>
[McpServerToolType]
public sealed class BatonTools
{
    /// <summary>What each tool of <see cref="SqlTools"/> means to the Hub: kind, access group, capability, entities, scope, evidence.</summary>
    public const string Manifest = """
        {
          "schema": "batonworks.describe/v1",
          "protocol": "1.1",
          "domain": "data",
          "unsupported": [
            "execute"
          ],
          "tools": {
            "check_connection": {
              "kind": "check",
              "access": "schema",
              "capability": "data.check_connection",
              "entities": {
                "env": "env"
              }
            },
            "list_databases": {
              "kind": "list",
              "access": "schema",
              "capability": "data.list_databases",
              "entities": {
                "env": "env"
              }
            },
            "list_tables": {
              "kind": "list",
              "access": "schema",
              "capability": "data.list_tables",
              "evidence": [
                "row"
              ],
              "entities": {
                "env": "env",
                "database": "database"
              }
            },
            "describe_table": {
              "kind": "read",
              "access": "schema",
              "capability": "data.describe_table",
              "evidence": [
                "row"
              ],
              "entities": {
                "env": "env",
                "database": "database"
              }
            },
            "find_columns": {
              "kind": "read",
              "access": "schema",
              "capability": "data.find_columns",
              "evidence": [
                "row"
              ],
              "entities": {
                "env": "env",
                "database": "database"
              }
            },
            "lookup_rows": {
              "kind": "read",
              "access": "data",
              "capability": "data.lookup_rows",
              "evidence": [
                "row"
              ],
              "entities": {
                "env": "env",
                "database": "database"
              }
            },
            "get_related_rows": {
              "kind": "read",
              "access": "data",
              "capability": "data.get_related_rows",
              "evidence": [
                "row"
              ],
              "entities": {
                "env": "env",
                "database": "database"
              }
            },
            "run_select": {
              "kind": "read",
              "access": "data",
              "capability": "data.run_select",
              "evidence": [
                "row"
              ],
              "entities": {
                "env": "env",
                "database": "database"
              }
            },
            "explain_select": {
              "kind": "read",
              "access": "data",
              "capability": "data.explain_select",
              "evidence": [
                "row"
              ],
              "entities": {
                "env": "env",
                "database": "database"
              }
            },
            "get_object_definition": {
              "kind": "read",
              "access": "schema",
              "capability": "data.get_object_definition",
              "evidence": [
                "row"
              ],
              "entities": {
                "env": "env",
                "database": "database"
              }
            },
            "search_context": {
              "kind": "read",
              "access": "schema",
              "capability": "data.search_context",
              "evidence": [
                "row"
              ],
              "entities": {
                "env": "env",
                "database": "database"
              }
            },
            "get_object_context": {
              "kind": "read",
              "access": "schema",
              "capability": "data.get_object_context",
              "evidence": [
                "row"
              ],
              "entities": {
                "env": "env",
                "database": "database"
              }
            },
            "check_schema_drift": {
              "kind": "read",
              "access": "schema",
              "capability": "data.check_schema_drift",
              "evidence": [
                "row"
              ],
              "entities": {
                "env": "env",
                "database": "database"
              }
            }
          }
        }
        """;

    private readonly MssqlEnvironmentRegistry _registry;
    private readonly SqlServerService _catalog;

    public BatonTools(MssqlEnvironmentRegistry registry, SqlServerService catalog)
    {
        _registry = registry;
        _catalog = catalog;
    }

    [McpServerTool(Name = "baton_describe", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("For batonworks only: the manifest that says what each tool of this server means (batonworks.describe/v1).")]
    public CallToolResult Describe() => ToolResults.Structured(JsonSerializer.Deserialize<JsonElement>(Manifest));

    [McpServerTool(Name = "baton_health", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("For batonworks only: where the SQL login settings come from (env|hub|local|default|unset) and, with check=connection, whether the default environment's login connects. Names only, never values.")]
    public async Task<CallToolResult> Health(
        [Description("config: setting sources only, no connection; connection: also the login test of check_connection.")] string check,
        CancellationToken cancellationToken = default)
    {
        if (check is not ("config" or "connection")) return ToolResults.Error("Parameter 'check' must be config or connection.");
        var source = _registry.LoginSource();
        var upstream = "skipped";
        if (check == "connection" && source != "unset" && _registry.TryResolve(null, out var entry, out _))
        {
            var result = await _catalog.TestConnectionAsync(entry!.Options, cancellationToken, entry.Env);
            upstream = result.Success ? "ok" : ToolResults.ErrorKind(result.ErrorMessage ?? "") == "no_access" ? "no_access" : "unreachable";
        }
        var status = source == "unset" ? "not_configured" : upstream is "ok" or "skipped" ? "ok" : "unreachable";
        return ToolResults.Structured(JsonSerializer.SerializeToElement(new
        {
            schema = "batonworks.health/v1", status, groups = new Dictionary<string, string> { ["mssql_login"] = source }, upstream,
        }));
    }

    [McpServerTool(Name = "baton_fetch", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("For batonworks only: the next page of a cut result. This server returns bounded results instead, so every ref is not_found.")]
    public CallToolResult Fetch(
        [Description("The page.ref of a cut result.")] string @ref,
        [Description("The page.next_cursor of that result.")] string? cursor = null)
    {
        _ = cursor;
        var message = $"No result page '{(@ref.Length > 64 ? @ref[..64] : @ref)}'";
        return ToolResults.Structured(ToolResults.Envelope(false, message, "not_found"), isError: true);
    }
}
