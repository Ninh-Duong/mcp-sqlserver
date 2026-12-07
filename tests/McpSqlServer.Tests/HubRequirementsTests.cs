using System.Text.Json;
using McpSqlServer.Configuration;

namespace McpSqlServer.Tests;

/// <summary>
/// hub-requirements.json: batonworks warns when these values are empty in the Hub file. Each key must be a
/// field the loader reads from the Hub section, so the warning never names a setting the server ignores.
/// </summary>
public class HubRequirementsTests
{
    [Fact]
    public void Declares_only_mssql_keys_that_the_loader_reads_from_the_hub_section()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(ArchitectureRulesTests.RepoRoot, "hub-requirements.json")));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("version").GetInt32());

        var keys = new List<string>();
        foreach (var group in root.GetProperty("groups").EnumerateArray())
        {
            Assert.False(string.IsNullOrWhiteSpace(group.GetProperty("label").GetString()));
            Assert.Equal("mssql_login", group.GetProperty("id").GetString()); // matches the config_status group
            foreach (var alternative in group.GetProperty("anyOf").EnumerateArray())
            {
                foreach (var key in alternative.EnumerateArray())
                {
                    keys.Add(key.GetString()!);
                }
            }
        }
        Assert.NotEmpty(keys);

        var loader = File.ReadAllText(Path.Combine(ArchitectureRulesTests.RepoRoot, "src", "McpSqlServer", "Configuration", "ConfigLoader.cs"));
        foreach (var key in keys)
        {
            var parts = key.Split('.');
            Assert.True(parts.Length is 2 or 3, $"Unexpected key shape: {key}");
            Assert.Contains(parts[0], ConfigLoader.HubSectionNames);
            if (parts.Length == 3)
            {
                Assert.Contains(parts[1], ConfigLoader.KnownEnvironments);
            }
            Assert.Contains($"\"{parts[^1]}\"", loader);
        }
    }
}
