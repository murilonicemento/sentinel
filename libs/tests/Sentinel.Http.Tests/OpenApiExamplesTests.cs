using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Sentinel.OpenApi.Testing;
using Xunit;

namespace Sentinel.Http.Tests;

/// <summary>Every body of the document gets an example: hand-written, Problem Details or generated from the schema.</summary>
public sealed class OpenApiExamplesTests
{
    [Fact]
    public async Task AnAnnotatedRequestBody_UsesTheHandWrittenExample()
    {
        var operation = (await Document())["paths"]!["/api/v1/demo/items"]!["post"]!;

        var example = operation["requestBody"]!["content"]!["application/json"]!["example"]!;
        Assert.Equal("Rain gauge", (string?)example["name"]);
        Assert.Equal(3, (int?)example["quantity"]);
    }

    [Fact]
    public async Task ASuccessResponse_IsTheEnvelopeWithTheDocumentedStatus()
    {
        var operation = (await Document())["paths"]!["/api/v1/demo/items"]!["post"]!;

        var example = operation["responses"]!["201"]!["content"]!["application/json"]!["example"]!;
        Assert.Equal(201, (int?)example["statusCode"]);
        Assert.True((bool?)example["success"]);
        Assert.Equal("3fa85f64-5717-4562-b3fc-2c963f66afa6", (string?)example["data"]!["id"]);
        Assert.Equal("2026-01-15T12:00:00Z", (string?)example["data"]!["createdAt"]);
        Assert.Equal(1, (int?)example["data"]!["quantity"]);
    }

    [Fact]
    public async Task AProblemResponse_HasThePlatformShapeAndTheEndpointCode()
    {
        var responses = (await Document())["paths"]!["/api/v1/demo/items"]!["post"]!["responses"]!;

        var notFound = responses["404"]!["content"]!["application/problem+json"]!["example"]!;
        Assert.Equal("ITEM_NOT_FOUND", (string?)notFound["code"]);
        Assert.Equal("urn:sentinel:demo:error:item-not-found", (string?)notFound["type"]);
        Assert.Equal(404, (int?)notFound["status"]);
        Assert.NotNull(notFound["traceId"]);

        var invalid = responses["400"]!["content"]!["application/problem+json"]!["example"]!;
        Assert.Equal("VALIDATION_ERROR", (string?)invalid["code"]);
        Assert.NotNull(invalid["errors"]);
    }

    [Fact]
    public async Task TheDocument_PassesTheContractRules()
    {
        await using var app = await Start();
        var json = await OpenApiDocuments.GenerateAsync(app.Services);

        Assert.Contains("/api/v1/demo/items", json);
        Assert.Empty(OpenApiContract.Validate(json));
        Assert.DoesNotContain("x-sentinel-problem-codes", json);
    }

    private static async Task<JsonNode> Document()
    {
        await using var app = await Start();
        return JsonNode.Parse(await OpenApiDocuments.GenerateAsync(app.Services))!;
    }

    private static async Task<WebApplication> Start()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddOpenApi(options =>
            options.AddSentinelExamples("demo", status => status == 400 ? "VALIDATION_ERROR" : "OTHER"));
        var app = builder.Build();
        app.MapPost("/api/v1/demo/items", (CreateItemRequest request) => Results.Ok())
            .WithMetadata(new OpenApiRequestExampleAttribute<CreateItemExample>(),
                new OpenApiProblemCodeAttribute(404, "ITEM_NOT_FOUND"))
            .Produces<Envelope<ItemDto>>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);
        await app.StartAsync();
        return app;
    }

    public sealed record CreateItemRequest(string Name, int Quantity);

    public sealed record ItemDto(Guid Id, string Name, int Quantity, DateTimeOffset CreatedAt);

    public sealed record Envelope<T>(int StatusCode, bool Success, T Data);

    public sealed class CreateItemExample : IOpenApiExampleProvider
    {
        public object GetExample() => new CreateItemRequest("Rain gauge", 3);
    }
}
