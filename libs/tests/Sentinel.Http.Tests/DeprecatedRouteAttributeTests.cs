using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace Sentinel.Http.Tests;

/// <summary>Headers of a frozen route (ADR-0007): announcement, sunset 90 days later and the v1 successor.</summary>
public sealed class DeprecatedRouteAttributeTests
{
    [Fact]
    public void AResponse_CarriesTheDeprecationSunsetAndSuccessorHeaders()
    {
        var httpContext = new DefaultHttpContext();
        var context = new ResultExecutingContext(
            new ActionContext(httpContext, new RouteData(), new ActionDescriptor()), [], new OkResult(), new object());

        new DeprecatedRouteAttribute("/api/v1/example").OnResultExecuting(context);

        var headers = httpContext.Response.Headers;
        Assert.Equal($"@{DeprecatedRouteAttribute.AnnouncedAt.ToUnixTimeSeconds()}", headers["Deprecation"]);
        Assert.Equal(DeprecatedRouteAttribute.SunsetAt.ToString("R", CultureInfo.InvariantCulture), headers["Sunset"]);
        Assert.Equal("</api/v1/example>; rel=\"successor-version\"", headers["Link"]);
        Assert.Equal(new DateTimeOffset(2027, 1, 23, 0, 0, 0, TimeSpan.Zero), DeprecatedRouteAttribute.SunsetAt);
    }
}
