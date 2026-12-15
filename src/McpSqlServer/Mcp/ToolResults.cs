using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ModelContextProtocol.Protocol;

namespace McpSqlServer.Mcp;

/// <summary>
/// Hub output standard: one text block of compact snake_case JSON, null fields omitted; failures set the MCP error flag.
/// Every result also carries the batonworks result envelope (batonworks.result/v1) in structuredContent.
/// </summary>
public static class ToolResults
{
    public const string ResultSchema = "batonworks.result/v1";

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    // The envelope's error.kind for a failure message, by the first pattern it matches; "upstream" when none does.
    private static readonly (Regex Pattern, string Kind)[] ErrorKinds =
    [
        (new Regex("not configured", RegexOptions.IgnoreCase), "not_configured"),
        (new Regex("login failed|permission|denied|not allowed to access", RegexOptions.IgnoreCase), "no_access"),
        (new Regex("timeout|timed out", RegexOptions.IgnoreCase), "timeout"),
        (new Regex("not found|does not exist|unknown", RegexOptions.IgnoreCase), "not_found"),
        (new Regex("is required|must|invalid|rejected|only|not allowed", RegexOptions.IgnoreCase), "invalid_input"),
    ];

    public static string ErrorKind(string message) =>
        ErrorKinds.FirstOrDefault(entry => entry.Pattern.IsMatch(message)).Kind ?? "upstream";

    public static JsonElement Envelope(bool success, string? message = null, string? kind = null) => JsonSerializer.SerializeToElement<object>(
        success
            ? new { schema = ResultSchema, status = "ok" }
            : new { schema = ResultSchema, status = "error", error = new { kind = kind ?? ErrorKind(message ?? ""), message = Truncate(message ?? "", 2000) } });

    public static CallToolResult From<T>(T value, bool success) where T : notnull
    {
        var text = JsonSerializer.Serialize(value, value.GetType(), Json);
        return new()
        {
            IsError = !success,
            Content = [new TextContentBlock { Text = text }],
            StructuredContent = Envelope(success, success ? null : ErrorMessageOf(text)),
        };
    }

    public static CallToolResult Error(string message) => From(new { success = false, error_message = message }, false);

    public static CallToolResult Text(string text, bool isError = false) => new()
    {
        IsError = isError,
        Content = [new TextContentBlock { Text = text }],
        StructuredContent = Envelope(!isError, isError ? text : null),
    };

    /// <summary>A result whose structuredContent is <paramref name="data"/>, with the same JSON as its one text block.</summary>
    public static CallToolResult Structured(JsonElement data, bool isError = false) => new()
    {
        IsError = isError,
        Content = [new TextContentBlock { Text = data.GetRawText() }],
        StructuredContent = data,
    };

    private static string ErrorMessageOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("error_message", out var message) && message.ValueKind == JsonValueKind.String
            ? message.GetString()!
            : json;
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
}
