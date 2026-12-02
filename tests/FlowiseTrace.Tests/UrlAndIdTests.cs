using FlowiseTrace.Core;

namespace FlowiseTrace.Tests;

public sealed class UrlAndIdTests
{
    private const string AgentflowId = "ba464497-28a5-4250-b32c-e9eaf2e77d4d";

    [Theory]
    [InlineData("https://flowise.example.com", "https://flowise.example.com/")]
    [InlineData("  https://flowise.example.com/  ", "https://flowise.example.com/")]
    [InlineData("https://Flowise.Example.com:8443", "https://flowise.example.com:8443/")]
    [InlineData("https://example.com/flowise", "https://example.com/flowise/")]
    [InlineData("https://example.com/tools/flowise/", "https://example.com/tools/flowise/")]
    [InlineData("https://example.com/flowise/api/v1", "https://example.com/flowise/")]
    [InlineData("http://localhost:3000", "http://localhost:3000/")]
    [InlineData("http://127.0.0.1:3000/", "http://127.0.0.1:3000/")]
    [InlineData("http://[::1]:3000", "http://[::1]:3000/")]
    public void BaseUrl_IsNormalized(string input, string expected)
    {
        Assert.True(FlowiseUrls.TryNormalizeBaseUrl(input, out var uri, out var error), error);
        Assert.Equal(expected, uri!.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("flowise.example.com")]
    [InlineData("ftp://flowise.example.com")]
    [InlineData("http://flowise.example.com")]
    [InlineData("https://user:pass@flowise.example.com")]
    [InlineData("https://flowise.example.com/?x=1")]
    [InlineData("https://flowise.example.com/#frag")]
    [InlineData("file:///C:/flowise")]
    public void BaseUrl_RejectsInvalidValues(string input)
    {
        Assert.False(FlowiseUrls.TryNormalizeBaseUrl(input, out var uri, out var error));
        Assert.Null(uri);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Endpoints_KeepPathPrefix()
    {
        FlowiseUrls.TryNormalizeBaseUrl("https://example.com/flowise", out var baseUri, out _);
        var id = Guid.Parse(AgentflowId);
        Assert.Equal($"https://example.com/flowise/api/v1/executions/{AgentflowId}", FlowiseUrls.Execution(baseUri!, id).ToString());
        Assert.Equal($"https://example.com/flowise/api/v1/executions?agentflowId={AgentflowId}&page=3&limit=50",
            FlowiseUrls.ExecutionList(baseUri!, id, 3, 50).ToString());
    }

    [Theory]
    [InlineData(AgentflowId)]
    [InlineData("  " + AgentflowId + "\r\n")]
    [InlineData("BA464497-28A5-4250-B32C-E9EAF2E77D4D")]
    public void Uuid_IsAccepted(string input)
    {
        Assert.True(FlowiseIds.TryParseUuid(input, out var id));
        Assert.Equal(Guid.Parse(AgentflowId), id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ba464497-28a5-4250-b32c-e9eaf2e77d4")]
    [InlineData("ba46449728a54250b32ce9eaf2e77d4d")]
    [InlineData("{ba464497-28a5-4250-b32c-e9eaf2e77d4d}")]
    [InlineData("../../etc/passwd")]
    [InlineData("ba464497-28a5-4250-b32c-e9eaf2e77d4d/../x")]
    public void Uuid_RejectsInvalid(string input) => Assert.False(FlowiseIds.TryParseUuid(input, out _));

    [Theory]
    [InlineData(AgentflowId)]
    [InlineData("https://flowise.example.com/v2/agentcanvas/" + AgentflowId)]
    [InlineData("https://flowise.example.com/v2/agentcanvas/" + AgentflowId + "/")]
    [InlineData("https://flowise.example.com/v2/agentcanvas/" + AgentflowId + "?tab=executions&x=1")]
    [InlineData("https://flowise.example.com/v2/agentcanvas/" + AgentflowId + "#node")]
    [InlineData("https://FLOWISE.example.com:443/v2/agentcanvas/" + AgentflowId)]
    public void Agentflow_UuidAndCanvasUrlsAreAccepted(string input)
    {
        FlowiseUrls.TryNormalizeBaseUrl("https://flowise.example.com", out var baseUri, out _);
        var result = FlowiseIds.ParseAgentflow(input, baseUri);
        Assert.True(result.IsValid, result.Message);
        Assert.Equal(Guid.Parse(AgentflowId), result.Id);
    }

    [Fact]
    public void Agentflow_CanvasUrlWithPathPrefix()
    {
        FlowiseUrls.TryNormalizeBaseUrl("https://example.com/flowise", out var baseUri, out _);
        Assert.True(FlowiseIds.ParseAgentflow($"https://example.com/flowise/v2/agentcanvas/{AgentflowId}", baseUri).IsValid);
        Assert.Equal(AgentflowInputError.NotCanvasUrl,
            FlowiseIds.ParseAgentflow($"https://example.com/v2/agentcanvas/{AgentflowId}", baseUri).Error);
    }

    [Theory]
    [InlineData("https://evil.example.net/v2/agentcanvas/" + AgentflowId)]
    [InlineData("http://flowise.example.com/v2/agentcanvas/" + AgentflowId)]
    [InlineData("https://flowise.example.com:8443/v2/agentcanvas/" + AgentflowId)]
    [InlineData("https://flowise.example.com.evil.net/v2/agentcanvas/" + AgentflowId)]
    public void Agentflow_CrossOriginUrlIsRejected(string input)
    {
        FlowiseUrls.TryNormalizeBaseUrl("https://flowise.example.com", out var baseUri, out _);
        var result = FlowiseIds.ParseAgentflow(input, baseUri);
        Assert.Equal(AgentflowInputError.OriginMismatch, result.Error);
        Assert.Contains("different server", result.Message);
    }

    [Theory]
    [InlineData("https://flowise.example.com/canvas/" + AgentflowId)]
    [InlineData("https://flowise.example.com/agentcanvas/" + AgentflowId)]
    [InlineData("https://flowise.example.com/v2/agentcanvas/")]
    [InlineData("https://flowise.example.com/v2/agentcanvas/" + AgentflowId + "/extra")]
    [InlineData("https://flowise.example.com/v2/agentcanvas/not-a-uuid")]
    public void Agentflow_NonCanvasUrlIsRejected(string input)
    {
        FlowiseUrls.TryNormalizeBaseUrl("https://flowise.example.com", out var baseUri, out _);
        Assert.Equal(AgentflowInputError.NotCanvasUrl, FlowiseIds.ParseAgentflow(input, baseUri).Error);
    }

    [Fact]
    public void Agentflow_UrlWithoutConfiguredBaseUrlIsRejected()
    {
        var result = FlowiseIds.ParseAgentflow($"https://flowise.example.com/v2/agentcanvas/{AgentflowId}", null);
        Assert.Equal(AgentflowInputError.BaseUrlMissing, result.Error);
        Assert.True(FlowiseIds.ParseAgentflow(AgentflowId, null).IsValid);
    }

    [Theory]
    [InlineData("", AgentflowInputError.Empty)]
    [InlineData("hello", AgentflowInputError.Invalid)]
    [InlineData("javascript:alert(1)", AgentflowInputError.Invalid)]
    public void Agentflow_InvalidInput(string input, AgentflowInputError expected) =>
        Assert.Equal(expected, FlowiseIds.ParseAgentflow(input, Synthetic.BaseUri).Error);
}
