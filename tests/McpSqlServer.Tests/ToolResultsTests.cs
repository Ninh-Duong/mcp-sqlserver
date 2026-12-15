using McpSqlServer.Mcp;

namespace McpSqlServer.Tests;

/// <summary>The batonworks result envelope that every tool result carries (ToolResults).</summary>
public sealed class ToolResultsTests
{
    [Theory]
    [InlineData("SQL Server connection is not configured for env 'dev'.", "not_configured")]
    [InlineData("Login failed for user 'reader'.", "no_access")]
    [InlineData("Parameter 'database' is required.", "invalid_input")]
    [InlineData("Table 'dbo.Nope' was not found.", "not_found")]
    [InlineData("Execution Timeout Expired.", "timeout")]
    [InlineData("A network-related error occurred.", "upstream")]
    public void ErrorKind_FollowsTheMessage(string message, string kind) => Assert.Equal(kind, ToolResults.ErrorKind(message));

    [Fact]
    public void Error_KeepsItsTextAndCarriesTheEnvelope()
    {
        var result = ToolResults.Error("Parameter 'table' is required.");

        Assert.True(result.IsError);
        Assert.Equal("""{"success":false,"error_message":"Parameter 'table' is required."}""", ((ModelContextProtocol.Protocol.TextContentBlock)result.Content[0]).Text);
        var envelope = System.Text.Json.JsonSerializer.SerializeToElement(result.StructuredContent);
        Assert.Equal("error", envelope.GetProperty("status").GetString());
        Assert.Equal("invalid_input", envelope.GetProperty("error").GetProperty("kind").GetString());
    }
}
