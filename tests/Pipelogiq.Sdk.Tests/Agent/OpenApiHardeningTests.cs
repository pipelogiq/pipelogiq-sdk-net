using System.Net;
using System.Text.Json;
using PipelogiqSDK.Agent.OpenApi;
using PipelogiqSDK.Agent.Models;
using Xunit;

namespace PipelogiqSDK.Tests.Agent;

public sealed class OpenApiHardeningTests
{
    [Fact]
    public async Task OpenApi_InheritsPathParameters_OperationOverridesSchema()
    {
        var tools = await Load("""
        {"openapi":"3.0.3","paths":{"/items/{id}":{
          "parameters":[{"name":"id","in":"path","required":true,"schema":{"type":"integer"}},
            {"name":"limit","in":"query","schema":{"type":"integer"}}],
          "get":{"operationId":"getItem","parameters":[{"name":"limit","in":"query","schema":{"type":"string"}}],"responses":{}}
        }}}
        """);
        var tool = Assert.Single(tools);
        Assert.Equal("integer", tool.Params!["id"].Type);
        Assert.True(tool.Params["id"].Required);
        Assert.Equal("path", tool.Params["id"].In);
        Assert.Equal("string", tool.Params["limit"].Type);
    }

    [Fact]
    public async Task Swagger2_FlattensObjectBodyAndPreservesPrimitiveParameters()
    {
        var tool = Assert.Single(await Load("""
        {"swagger":"2.0","paths":{"/items/{id}":{"put":{"operationId":"putItem","parameters":[
          {"name":"id","in":"path","required":true,"type":"integer"},
          {"name":"body","in":"body","schema":{"type":"object","required":["name"],"properties":{"name":{"type":"string"},"active":{"type":"boolean"}}}}
        ],"responses":{}}}}}
        """));
        Assert.Equal("integer", tool.Params!["id"].Type);
        Assert.False(tool.Params.ContainsKey("body"));
        Assert.True(tool.Params["name"].Required);
        Assert.Equal("boolean", tool.Params["active"].Type);
        Assert.False(tool.Params["active"].Required);
    }

    [Fact]
    public async Task AllOf_PreservesRequiredUnionSiblingsAndNestedArraySchemas()
    {
        var tool = Assert.Single(await Load("""
        {"openapi":"3.0.3","paths":{"/items":{"post":{"operationId":"putItem","requestBody":{"content":{"application/json":{"schema":{
          "type":"object","allOf":[{"type":"object","required":["id"],"properties":{"id":{"type":"integer"}}}],
          "properties":{"id":{"type":"integer","description":"overridden"},"rows":{"type":"array","items":{"type":"object","required":["name"],"properties":{"name":{"type":"string"}}}}}
        }}}},"responses":{}}}}}
        """));
        Assert.True(tool.Params!["id"].Required);
        Assert.Equal("overridden", tool.Params["id"].Description);
        Assert.Equal("object", tool.Params["rows"].ItemsType);
        Assert.True(tool.Params["rows"].ItemsProperties!["name"].Required);
    }

    [Theory]
    [InlineData("{\"type\":\"array\",\"items\":{\"type\":\"string\"}}")]
    [InlineData("{\"oneOf\":[{\"type\":\"object\"},{\"type\":\"string\"}]}")]
    [InlineData("{\"$ref\":\"#/missing\"}")]
    [InlineData("{\"$ref\":\"https://untrusted.invalid/schema\"}")]
    public async Task UnsupportedOrMissingSchemasFailClearly_InsteadOfDroppingBody(string schema)
    {
        var error = await Record.ExceptionAsync(() => Load("{\"openapi\":\"3.0.3\",\"paths\":{\"/x\":{\"post\":{\"requestBody\":{\"content\":{\"application/json\":{\"schema\":" + schema + "}}}}}}}"));
        Assert.True(error is NotSupportedException or InvalidOperationException, error?.ToString());
    }

    [Fact]
    public async Task AliasReferenceCyclesFailWithoutRecursingIndefinitely()
    {
        await Assert.ThrowsAsync<NotSupportedException>(() => Load("""
        {"openapi":"3.0.3","components":{"schemas":{"a":{"$ref":"#/components/schemas/b"},"b":{"$ref":"#/components/schemas/a"}}},
        "paths":{"/x":{"post":{"requestBody":{"content":{"application/json":{"schema":{"$ref":"#/components/schemas/a"}}}}}}}}
        """));
    }

    private static async Task<List<AgentToolDefinition>> Load(string json)
    {
        using var http = new HttpClient(new Fixture(json));
        return await OpenApiToolLoader.LoadAsync("http://fixture.invalid/openapi.json", httpClient: http);
    }
    private sealed class Fixture(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
    }
}