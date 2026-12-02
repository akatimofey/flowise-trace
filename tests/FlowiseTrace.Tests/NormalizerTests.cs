using System.Text;
using System.Text.Json.Nodes;
using FlowiseTrace.Core;

namespace FlowiseTrace.Tests;

public sealed class NormalizerTests
{
    private static readonly Guid Agentflow = Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");

    [Fact]
    public void SerializedArray_IsExpandedAndMatchesCombinedFixture()
    {
        var raw = Synthetic.Parse(Synthetic.ReadFixture("execution_synthetic_raw.json"));
        var combined = JsonNode.Parse(Synthetic.ReadFixture("execution_synthetic_nodes_combined.json"));

        var result = ExecutionNormalizer.Normalize(raw);

        Assert.Equal(ExecutionDataStatus.Parsed, result.DataStatus);
        Assert.Null(result.Warning);
        Assert.IsType<JsonArray>(result.Document["executionData"]);
        Assert.True(JsonNode.DeepEquals(combined, result.Document["executionData"]));
        Assert.Equal(4, result.EntryCount);
        Assert.Equal("ERROR", result.State);
    }

    [Fact]
    public void AllTopLevelPropertiesAreKeptInOriginalOrder()
    {
        var raw = Synthetic.Parse(Synthetic.ReadFixture("execution_synthetic_raw.json"));
        var originalKeys = raw.Select(p => p.Key).ToArray();
        var originalOthers = raw.Where(p => p.Key != "executionData").Select(p => p.Value?.DeepClone()).ToArray();

        var result = ExecutionNormalizer.Normalize(raw);

        Assert.Equal(
            ["id", "executionData", "state", "agentflowId", "sessionId", "action", "isPublic", "createdDate", "updatedDate", "stoppedDate", "workspaceId"],
            result.Document.Select(p => p.Key).ToArray());
        Assert.Equal(originalKeys, result.Document.Select(p => p.Key).ToArray());
        var others = result.Document.Where(p => p.Key != "executionData").Select(p => p.Value).ToArray();
        Assert.Equal(originalOthers.Length, others.Length);
        for (var i = 0; i < others.Length; i++)
        {
            Assert.True(JsonNode.DeepEquals(originalOthers[i], others[i]));
        }
    }

    [Fact]
    public void WrittenFile_RoundTripsToTheSameSemanticContent()
    {
        var rawText = Synthetic.ReadFixture("execution_synthetic_raw.json");
        var expectedData = JsonNode.Parse(Synthetic.Parse(rawText)["executionData"]!.GetValue<string>());

        var bytes = ExecutionNormalizer.Normalize(Synthetic.Parse(rawText)).ToUtf8Json();
        var written = JsonNode.Parse(Encoding.UTF8.GetString(bytes))!.AsObject();

        Assert.True(JsonNode.DeepEquals(expectedData, written["executionData"]));
        var original = Synthetic.Parse(rawText);
        foreach (var (key, value) in original.Where(p => p.Key != "executionData"))
        {
            Assert.True(JsonNode.DeepEquals(value, written[key]), key);
        }
    }

    [Fact]
    public void DuplicateNodeIdsLoopsAndOrderArePreserved()
    {
        var raw = Synthetic.Parse(Synthetic.ReadFixture("execution_synthetic_raw.json"));
        var result = ExecutionNormalizer.Normalize(raw);
        var ids = result.Document["executionData"]!.AsArray().Select(n => n!["nodeId"]!.GetValue<string>()).ToArray();
        Assert.Equal(["startAgentflow_0", "agentAgentflow_0", "agentAgentflow_0", "customFunctionAgentflow_0"], ids);
    }

    [Fact]
    public void ErrorsStatesToolCallsAndNestedUnknownFieldsArePreserved()
    {
        var raw = Synthetic.Parse(Synthetic.ReadFixture("execution_synthetic_raw.json"));
        var data = ExecutionNormalizer.Normalize(raw).Document["executionData"]!.AsArray();

        Assert.Equal("ERROR", data[3]!["status"]!.GetValue<string>());
        Assert.Equal("Synthetic error: timeout after 30000 ms", data[3]!["error"]!.GetValue<string>());
        Assert.Equal("order_lookup", data[1]!["data"]!["output"]!["calledTools"]![0]!["tool"]!.GetValue<string>());
        // Tool output that is itself a JSON string stays a string: nested strings are never interpreted.
        Assert.Equal("{\"status\":\"shipped\"}", data[1]!["data"]!["output"]!["calledTools"]![0]!["toolOutput"]!.GetValue<string>());
        Assert.Equal("tool result used", data[2]!["data"]!["output"]!["observation"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("[1,2.5,null,true]"), data[1]!["data"]!["output"]!["availableTools"]![0]!["schema"]!["x-extra"]!["deep"]));
    }

    [Fact]
    public void ExecutionDataAlreadyArray_IsUnchanged()
    {
        var nodes = Synthetic.Nodes(2);
        var raw = Synthetic.Execution(Guid.NewGuid(), Agentflow, executionData: nodes.DeepClone());
        var result = ExecutionNormalizer.Normalize(raw);
        Assert.Equal(ExecutionDataStatus.AlreadyStructured, result.DataStatus);
        Assert.True(JsonNode.DeepEquals(nodes, result.Document["executionData"]));
        Assert.Equal(2, result.EntryCount);
    }

    [Fact]
    public void ExecutionDataAlreadyObject_IsUnchanged()
    {
        var obj = new JsonObject { ["custom"] = new JsonObject { ["x"] = 1 } };
        var raw = Synthetic.Execution(Guid.NewGuid(), Agentflow, executionData: obj.DeepClone());
        var result = ExecutionNormalizer.Normalize(raw);
        Assert.Equal(ExecutionDataStatus.AlreadyStructured, result.DataStatus);
        Assert.True(JsonNode.DeepEquals(obj, result.Document["executionData"]));
        Assert.Null(result.EntryCount);
    }

    [Fact]
    public void SerializedObject_IsExpanded()
    {
        var raw = Synthetic.Execution(Guid.NewGuid(), Agentflow, executionData: JsonValue.Create("{\"a\":{\"b\":[1,2]}}"));
        var result = ExecutionNormalizer.Normalize(raw);
        Assert.Equal(ExecutionDataStatus.Parsed, result.DataStatus);
        Assert.Equal(2, result.Document["executionData"]!["a"]!["b"]![1]!.GetValue<int>());
    }

    [Theory]
    [InlineData("[{\"nodeId\":\"x\"")]
    [InlineData("not json at all")]
    [InlineData("[{\"a\":1,\"a\":2}]")]
    public void MalformedExecutionData_KeepsOriginalStringAndWarns(string malformed)
    {
        var raw = Synthetic.Execution(Guid.NewGuid(), Agentflow, executionData: JsonValue.Create(malformed));
        var result = ExecutionNormalizer.Normalize(raw);
        Assert.Equal(ExecutionDataStatus.Malformed, result.DataStatus);
        Assert.NotNull(result.Warning);
        Assert.Equal(malformed, result.Document["executionData"]!.GetValue<string>());
        Assert.Contains(malformed.Replace("\"", "\\\""), Encoding.UTF8.GetString(result.ToUtf8Json()));
    }

    [Theory]
    [InlineData("\"just a string\"")]
    [InlineData("42")]
    [InlineData("null")]
    public void ScalarJsonInString_IsNotInterpreted(string scalar)
    {
        var raw = Synthetic.Execution(Guid.NewGuid(), Agentflow, executionData: JsonValue.Create(scalar));
        var result = ExecutionNormalizer.Normalize(raw);
        Assert.Equal(ExecutionDataStatus.NotStructured, result.DataStatus);
        Assert.Equal(scalar, result.Document["executionData"]!.GetValue<string>());
    }

    [Fact]
    public void MissingExecutionData_KeepsMetadataAndWarns()
    {
        var raw = Synthetic.Execution(Guid.NewGuid(), Agentflow);
        raw.Remove("executionData");
        var result = ExecutionNormalizer.Normalize(raw);
        Assert.Equal(ExecutionDataStatus.Missing, result.DataStatus);
        Assert.NotNull(result.Warning);
        Assert.Equal("FINISHED", result.State);
        Assert.Equal(10, result.Document.Count);
    }

    [Fact]
    public void NullExecutionData_IsKeptAsNullAndWarns()
    {
        var raw = Synthetic.Execution(Guid.NewGuid(), Agentflow);
        raw["executionData"] = null;
        var result = ExecutionNormalizer.Normalize(raw);
        Assert.Equal(ExecutionDataStatus.Null, result.DataStatus);
        Assert.NotNull(result.Warning);
        Assert.True(result.Document.ContainsKey("executionData"));
        Assert.Null(result.Document["executionData"]);
    }

    [Fact]
    public void UnknownTopLevelAndNestedPropertiesArePreserved()
    {
        var raw = Synthetic.Execution(Guid.NewGuid(), Agentflow,
            executionData: JsonValue.Create("[{\"nodeId\":\"n\",\"futureField\":{\"deep\":{\"deeper\":\"v\"}}}]"));
        raw["futureTopLevel"] = new JsonObject { ["k"] = new JsonArray(1, "two") };
        var result = ExecutionNormalizer.Normalize(raw);
        Assert.Equal("v", result.Document["executionData"]![0]!["futureField"]!["deep"]!["deeper"]!.GetValue<string>());
        Assert.Equal("two", result.Document["futureTopLevel"]!["k"]![1]!.GetValue<string>());
        Assert.Equal("futureTopLevel", result.Document.Last().Key);
    }

    [Fact]
    public void UnicodeIsWrittenReadablyAndRoundTrips()
    {
        var text = "Привет, 世界 — \"quotes\" & <tags> 🚚";
        var raw = Synthetic.Execution(Guid.NewGuid(), Agentflow,
            executionData: JsonValue.Create(new JsonArray(new JsonObject { ["content"] = text }).ToJsonString()));
        var bytes = ExecutionNormalizer.Normalize(raw).ToUtf8Json();
        var output = Encoding.UTF8.GetString(bytes);

        Assert.Contains("Привет, 世界", output);
        Assert.False(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble), "UTF-8 without BOM");
        Assert.Equal(text, JsonNode.Parse(output)!["executionData"]![0]!["content"]!.GetValue<string>());
        Assert.Contains(Environment.NewLine + "  \"id\"", output); // indented
    }

    [Fact]
    public void LargeExecution_IsFullyPreserved()
    {
        var nodes = new JsonArray();
        for (var i = 0; i < 2000; i++)
        {
            nodes.Add(new JsonObject { ["nodeId"] = $"node_{i % 7}", ["index"] = i, ["payload"] = new string('x', 1000) });
        }

        var raw = Synthetic.Execution(Guid.NewGuid(), Agentflow, executionData: JsonValue.Create(nodes.ToJsonString()));
        var result = ExecutionNormalizer.Normalize(raw);
        var written = JsonNode.Parse(Encoding.UTF8.GetString(result.ToUtf8Json()))!;
        Assert.Equal(2000, result.EntryCount);
        Assert.True(JsonNode.DeepEquals(nodes, written["executionData"]));
        Assert.Equal(1999, written["executionData"]![1999]!["index"]!.GetValue<int>());
    }

    [Fact]
    public void DeeplyNestedExecutionData_IsExpanded()
    {
        var depth = 200;
        var json = new string('[', depth) + "1" + new string(']', depth);
        var raw = Synthetic.Execution(Guid.NewGuid(), Agentflow, executionData: JsonValue.Create(json));
        var result = ExecutionNormalizer.Normalize(raw);
        Assert.Equal(ExecutionDataStatus.Parsed, result.DataStatus);
        Assert.Contains("1", Encoding.UTF8.GetString(result.ToUtf8Json()));
    }

    [Fact]
    public void NumbersAreWrittenExactlyAsReceived()
    {
        var raw = Synthetic.Parse("{\"id\":\"x\",\"executionData\":\"[{\\\"big\\\":12345678901234567890,\\\"f\\\":0.1000}]\",\"n\":1.50}");
        var output = Encoding.UTF8.GetString(ExecutionNormalizer.Normalize(raw).ToUtf8Json());
        Assert.Contains("12345678901234567890", output);
        Assert.Contains("0.1000", output);
        Assert.Contains("1.50", output);
    }

    [Fact]
    public void SameInput_ProducesIdenticalBytes()
    {
        var text = Synthetic.ReadFixture("execution_synthetic_raw.json");
        var a = ExecutionNormalizer.Normalize(Synthetic.Parse(text)).ToUtf8Json();
        var b = ExecutionNormalizer.Normalize(Synthetic.Parse(text)).ToUtf8Json();
        Assert.Equal(a, b);
    }
}
