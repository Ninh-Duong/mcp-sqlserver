using System.Text.Json;

namespace McpSqlServer.Tests;

public class ServerRegistryReaderTests
{
    [Fact]
    public async Task LoadMigrations_ReadsOnlyTheRequestedServer()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var dev = new ServerRegistryItem("DEV", "host", "16", 1, 0, 0, 0, DateTime.UtcNow,
                Migrations: new Dictionary<string, DatabaseMigrationStatus> { ["CRM_Task"] = new("CRM_Task", "m1", 1, null) });
            await File.WriteAllTextAsync(Path.Combine(dir, "servers_registry.json"), JsonSerializer.Serialize(new[] { dev }));

            var devMigrations = await ServerRegistryReader.LoadMigrationsAsync(dir, "dev");
            Assert.Equal("m1", devMigrations!["CRM_Task"].LatestMigrationId);
            Assert.Null(await ServerRegistryReader.LoadMigrationsAsync(dir, "UAT"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
