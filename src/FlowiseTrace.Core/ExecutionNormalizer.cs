using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowiseTrace.Core;

public enum ExecutionDataStatus
{
    /// <summary>executionData was a JSON string holding an array or object and is now a nested structure.</summary>
    Parsed,
    /// <summary>executionData already was a JSON array or object; left unchanged.</summary>
    AlreadyStructured,
    /// <summary>executionData was a string that is not valid JSON; the original string is kept.</summary>
    Malformed,
    /// <summary>executionData was a string holding a JSON scalar; the original string is kept.</summary>
    NotStructured,
    Missing,
    Null,
    /// <summary>executionData is a number or boolean; kept as is.</summary>
    UnsupportedType,
}

/// <summary>One execution detail response with executionData expanded. <see cref="Document"/> is what is written to disk.</summary>
public sealed class NormalizedExecution
{
    internal NormalizedExecution(JsonObject document, ExecutionDataStatus dataStatus, string? warning)
    {
        Document = document;
        DataStatus = dataStatus;
        Warning = warning;
        Id = ExecutionJson.GetString(document, "id");
        State = ExecutionJson.GetString(document, "state");
        AgentflowId = ExecutionJson.GetString(document, "agentflowId");
        AgentflowName = document["agentflow"] is JsonObject agentflow ? ExecutionJson.GetString(agentflow, "name") : null;
        CreatedDate = ExecutionJson.GetDate(document, "createdDate");
        EntryCount = document["executionData"] is JsonArray entries ? entries.Count : null;
    }

    public JsonObject Document { get; }

    public ExecutionDataStatus DataStatus { get; }

    /// <summary>User-facing warning about executionData, or null when it was parsed or already structured.</summary>
    public string? Warning { get; }

    public string? Id { get; }

    public string? State { get; }

    public string? AgentflowId { get; }

    /// <summary>
    /// <c>agentflow.name</c> when the response includes the agentflow relation (listing items do; the detail endpoint of
    /// current Flowise versions does not). Never derived from the execution content.
    /// </summary>
    public string? AgentflowName { get; }

    public DateTimeOffset? CreatedDate { get; }

    /// <summary>Number of execution entries when executionData is an array; null when it cannot be determined.</summary>
    public int? EntryCount { get; }

    public byte[] ToUtf8Json() => ExecutionJson.Serialize(Document);
}

/// <summary>
/// The single normalization used by Single and Batch export: every top-level property of the API response is kept
/// in its original order; only a string executionData holding a JSON array or object is replaced by that structure.
/// Nothing else is interpreted, removed, reordered or added.
/// </summary>
public static class ExecutionNormalizer
{
    public const string ExecutionDataProperty = "executionData";

    public static NormalizedExecution Normalize(JsonObject response)
    {
        ArgumentNullException.ThrowIfNull(response);

        if (!response.TryGetPropertyValue(ExecutionDataProperty, out var data))
        {
            return new NormalizedExecution(response, ExecutionDataStatus.Missing, "The execution has no executionData.");
        }

        if (data is null)
        {
            return new NormalizedExecution(response, ExecutionDataStatus.Null, "executionData is null in the Flowise response.");
        }

        if (data is JsonArray or JsonObject)
        {
            return new NormalizedExecution(response, ExecutionDataStatus.AlreadyStructured, null);
        }

        var kind = data.GetValueKind();
        if (kind != JsonValueKind.String)
        {
            return new NormalizedExecution(response, ExecutionDataStatus.UnsupportedType,
                "executionData is not a JSON string, array or object; kept as received.");
        }

        var text = data.GetValue<string>();
        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(text, nodeOptions: null, documentOptions: ExecutionJson.DocumentOptions);
        }
        catch (JsonException)
        {
            return new NormalizedExecution(response, ExecutionDataStatus.Malformed,
                "executionData is not valid JSON; the original string was saved unchanged.");
        }

        if (parsed is JsonArray or JsonObject)
        {
            // Replacing an existing key keeps its position, so the property order of the response is preserved.
            response[ExecutionDataProperty] = parsed;
            return new NormalizedExecution(response, ExecutionDataStatus.Parsed, null);
        }

        return new NormalizedExecution(response, ExecutionDataStatus.NotStructured,
            "executionData does not contain a JSON array or object; the original string was saved unchanged.");
    }
}

internal static class ExecutionJson
{
    /// <summary>Strict JSON: duplicate property names are treated as malformed instead of failing later.</summary>
    public static readonly JsonDocumentOptions DocumentOptions = new()
    {
        MaxDepth = 1000,
        AllowDuplicateProperties = false,
    };

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        MaxDepth = 1000,
        // Readable UTF-8 output (Cyrillic, CJK, quotes in prompts) instead of \uXXXX escapes. Files are never embedded in HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static byte[] Serialize(JsonNode node)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            node.WriteTo(writer);
        }

        stream.Write(System.Text.Encoding.UTF8.GetBytes(Environment.NewLine));
        return stream.ToArray();
    }

    public static string? GetString(JsonObject obj, string property) =>
        obj.TryGetPropertyValue(property, out var node) && node is JsonValue value && value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>()
            : null;

    public static DateTimeOffset? GetDate(JsonObject obj, string property)
    {
        var text = GetString(obj, property);
        return text is not null
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : null;
    }
}
