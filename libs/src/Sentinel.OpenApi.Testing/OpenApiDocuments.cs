using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace Sentinel.OpenApi.Testing;

/// <summary>Generates a service's OpenAPI document in tests, without the <c>/openapi</c> endpoint.</summary>
/// <remarks>
/// The endpoint is mapped only in Development, so tests ask the document provider that
/// <c>Microsoft.AspNetCore.OpenApi</c> registers for build-time generation. In .NET 9 that provider
/// (<c>Microsoft.Extensions.ApiDescriptions.IDocumentProvider</c>) is internal, hence the reflection; a package
/// upgrade that changes it fails here with a clear message instead of producing an empty document.
/// </remarks>
public static class OpenApiDocuments
{
    private const string ProviderTypeName = "Microsoft.Extensions.ApiDescriptions.IDocumentProvider";

    public static async Task<string> GenerateAsync(IServiceProvider services, string documentName = "v1")
    {
        var assembly = typeof(Microsoft.AspNetCore.OpenApi.OpenApiOptions).Assembly;
        var providerType = assembly.GetType(ProviderTypeName)
            ?? throw new InvalidOperationException($"{ProviderTypeName} not found in {assembly.GetName()}.");
        var provider = services.GetService(providerType)
            ?? throw new InvalidOperationException("AddOpenApi was not called: no OpenAPI document provider.");
        var generate = providerType.GetMethod("GenerateAsync", [typeof(string), typeof(TextWriter)])
            ?? throw new InvalidOperationException($"{ProviderTypeName}.GenerateAsync(string, TextWriter) not found.");

        await using var writer = new StringWriter();
        try
        {
            await (Task)generate.Invoke(provider, [documentName, writer])!;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            throw exception.InnerException;
        }

        return writer.ToString();
    }

    public static async Task<string> GenerateAsync(IServiceScopeFactory scopes, string documentName = "v1")
    {
        await using var scope = scopes.CreateAsyncScope();
        return await GenerateAsync(scope.ServiceProvider, documentName);
    }
}
