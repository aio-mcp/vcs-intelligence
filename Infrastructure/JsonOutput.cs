using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AIO.Sdk.Capabilities;

namespace AioMcp.Plugins.VcsIntelligence.Infrastructure;

/// <summary>Creates consistent camelCase JSON output and structured capability results.</summary>
internal static class JsonOutput
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static JsonNode? From<T>(T value) => JsonSerializer.SerializeToNode(value, Options);

    public static CapabilityResult Ok<T>(T value, IReadOnlyList<string>? warnings = null) =>
        CapabilityResult.Ok(From(value), warnings ?? []);

    public static CapabilityResult Failed<T>(string error, string errorCode, T details) => new()
    {
        Success = false,
        Output = From(details),
        Error = error,
        ErrorCode = errorCode
    };

    public static CapabilityResult Failed(string error, string errorCode) =>
        CapabilityResult.Fail(error, errorCode);
}
