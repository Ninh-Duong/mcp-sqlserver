using System.Text.Json;
using McpSqlServer.Configuration;
using McpSqlServer.Mcp;
using ModelContextProtocol.Protocol;

namespace McpSqlServer.Tests;

/// <summary>The offline snapshot tools must read only the snapshot of the named env: batonworks turns access on or off per env.</summary>
public sealed class SnapshotEnvironmentTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mcp_snapshot_env_" + Guid.NewGuid().ToString("N"));

    public async Task InitializeAsync()
    {
        foreach (var alias in new[] { "DEV", "UAT", "PROD" })
        {
            var table = new TableSchemaItem("dbo", "Orders",
                [new ColumnSchemaItem("Status", "varchar(20)", false, false, false, SampleValues: ["sample-" + alias])]);
            await AiContextRenderer.RenderAndExportAsync(new ServerScanResult(alias, "sql.local", "SQL", DateTime.Now, 1,
                [new DatabaseScanReport("Crm", true, 1, 0, 0, [table], [], [])]), _dir);
        }
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
        return Task.CompletedTask;
    }

    private SqlTools Tools(string prodAlias = "PROD")
    {
        ConnectionOptions Options(string alias) => new() { ServerAlias = alias, Server = "private-host", ContextDirectory = _dir };
        var environments = new Dictionary<string, ConnectionOptions>
        {
            ["dev"] = Options("DEV"), ["stg"] = Options("UAT"), ["prod"] = Options(prodAlias),
        };
        return new SqlTools(new MssqlEnvironmentRegistry(new ConfigLoader.EnvironmentLoadResult("dev", environments, [])), new SqlServerService());
    }

    private static Task<CallToolResult> CallAsync(SqlTools tools, string tool, string? env, string? alias) => tool == "search_context"
        ? tools.SearchContext("Status", server_alias: alias, target: "column", include_details: true, env: env)
        : tools.GetObjectContext("Crm", "Orders", server_alias: alias, env: env);

    private static string TextOf(CallToolResult result) => ((TextContentBlock)result.Content[0]).Text;

    private static void AssertReadsOnly(CallToolResult result, string alias)
    {
        Assert.False(result.IsError, TextOf(result));
        Assert.Contains("sample-" + alias, TextOf(result));
        foreach (var other in new[] { "DEV", "UAT", "PROD" }.Where(a => a != alias))
            Assert.DoesNotContain("sample-" + other, TextOf(result));
    }

    [Theory]
    [InlineData("search_context", "dev", "PROD")]
    [InlineData("search_context", "stg", "STG")]
    [InlineData("search_context", " DEV ", "prod")]
    [InlineData("get_object_context", "dev", "PROD")]
    [InlineData("get_object_context", "stg", "STG")]
    [InlineData("get_object_context", " DEV ", "prod")]
    public async Task ServerAliasOfAnotherEnvironment_IsRefused(string tool, string env, string alias)
    {
        var result = await CallAsync(Tools(), tool, env, alias);

        Assert.True(result.IsError);
        var error = result.StructuredContent!.Value.GetProperty("error");
        Assert.Equal("invalid_input", error.GetProperty("kind").GetString());
        var message = error.GetProperty("message").GetString()!;
        Assert.Contains("'env'", message);
        Assert.Contains("'server_alias'", message);
        foreach (var value in new[] { "UAT", "PROD", "private-host", "sample-" })
            Assert.DoesNotContain(value, TextOf(result), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("search_context", "stg", null)]
    [InlineData("search_context", "stg", " ")]
    [InlineData("search_context", "STG", " uat ")]
    [InlineData("get_object_context", "stg", null)]
    [InlineData("get_object_context", "stg", " ")]
    [InlineData("get_object_context", "STG", " uat ")]
    public async Task NamedEnvironment_ReadsOnlyItsOwnSnapshot(string tool, string env, string? alias) =>
        AssertReadsOnly(await CallAsync(Tools(), tool, env, alias), "UAT");

    [Theory]
    [InlineData("search_context", "", null)]
    [InlineData("search_context", " ", "PROD")]
    [InlineData("get_object_context", "", null)]
    [InlineData("get_object_context", " ", "PROD")]
    public async Task NamedEnvironmentWithoutAnAlias_IsRefused_NotSearchedEverywhere(string tool, string configured, string? alias)
    {
        var result = await CallAsync(Tools(prodAlias: configured), tool, "prod", alias);

        Assert.True(result.IsError);
        Assert.Equal("not_configured", result.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
        Assert.DoesNotContain("sample-", TextOf(result));
    }

    [Fact]
    public async Task EnvironmentWithoutAnAliasInTheConfiguration_FallsBackToItsOwnName()
    {
        var loaded = ConfigLoader.LoadAll(string.Empty, name => name switch
        {
            "MSSQL_STG_SERVER" => "private-host",
            "MSSQL_STG_SERVER_ALIAS" => " ",
            "MSSQL_CONTEXT_DIRECTORY" => _dir,
            _ => null,
        }, string.Empty);
        var tools = new SqlTools(new MssqlEnvironmentRegistry(loaded), new SqlServerService());

        Assert.Equal("STG", loaded.Environments["stg"].ServerAlias);
        var result = await CallAsync(tools, "search_context", "stg", null); // the snapshot holds no STG server
        Assert.False(result.IsError, TextOf(result));
        using var body = JsonDocument.Parse(TextOf(result));
        Assert.Equal(0, body.RootElement.GetProperty("total_matches").GetInt32());
    }

    [Fact]
    public async Task OmittedEnvironment_KeepsItsBehavior()
    {
        AssertReadsOnly(await CallAsync(Tools(), "get_object_context", null, null), "DEV");
        AssertReadsOnly(await CallAsync(Tools(), "get_object_context", null, "PROD"), "PROD");
        AssertReadsOnly(await CallAsync(Tools(), "search_context", null, "PROD"), "PROD");
        var everywhere = TextOf(await CallAsync(Tools(), "search_context", null, null));
        Assert.All(new[] { "DEV", "UAT", "PROD" }, alias => Assert.Contains("sample-" + alias, everywhere));
    }
}
