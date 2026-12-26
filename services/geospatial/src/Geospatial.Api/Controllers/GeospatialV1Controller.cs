using Geospatial.Api.Contracts;
using Geospatial.Api.Security;
using Geospatial.Application.DTOs;
using Geospatial.Application.Interfaces.UseCases;
using Geospatial.Application.Mappers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sentinel.Http;
using Sentinel.Security.AspNetCore;
using Geospatial.Api.OpenApi;

namespace Geospatial.Api.Controllers;

[ApiController]
[Route(BasePath)]
public class GeospatialV1Controller : ControllerBase
{
    public const string BasePath = "api/v1/geospatial";

    private readonly IContainsPointUseCase _containsPointUseCase;
    private readonly IWithinRadiusUseCase _withinRadiusUseCase;
    private readonly IIntersectsUseCase _intersectsUseCase;
    private readonly IDistanceUseCase _distanceUseCase;
    private readonly IBatchEvaluateUseCase _batchEvaluateUseCase;
    private readonly ISearchGeospatialEventsUseCase _searchUseCase;

    public GeospatialV1Controller(
        IContainsPointUseCase containsPointUseCase,
        IWithinRadiusUseCase withinRadiusUseCase,
        IIntersectsUseCase intersectsUseCase,
        IDistanceUseCase distanceUseCase,
        IBatchEvaluateUseCase batchEvaluateUseCase,
        ISearchGeospatialEventsUseCase searchUseCase)
    {
        _containsPointUseCase = containsPointUseCase;
        _withinRadiusUseCase = withinRadiusUseCase;
        _intersectsUseCase = intersectsUseCase;
        _distanceUseCase = distanceUseCase;
        _batchEvaluateUseCase = batchEvaluateUseCase;
        _searchUseCase = searchUseCase;
    }

    [HttpPost("operations/contains-point")]
    [Authorize(Policy = GeospatialPolicies.Read)]
    [OpenApiRequestExample<ContainsPointExample>]
    [ProducesResponseType<ResponseBaseDTO<ContainsPointResultDTO>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public async Task<IActionResult> ContainsPoint([FromBody] ContainsPointRequestDTO request,
        CancellationToken cancellationToken)
    {
        var contains = await _containsPointUseCase.ExecuteAsync(GeoPolygonMapper.ToDomain(request.Area),
            GeoPointMapper.ToDomain(request.Point), cancellationToken);
        return Ok(Envelope(new ContainsPointResultDTO(contains)));
    }

    [HttpPost("operations/within-radius")]
    [Authorize(Policy = GeospatialPolicies.Read)]
    [OpenApiRequestExample<WithinRadiusExample>]
    [ProducesResponseType<ResponseBaseDTO<WithinRadiusResultDTO>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public async Task<IActionResult> WithinRadius([FromBody] WithinRadiusRequestDTO request,
        CancellationToken cancellationToken)
    {
        var result = await _withinRadiusUseCase.ExecuteAsync(GeoPointMapper.ToDomain(request.Center),
            GeoPointMapper.ToDomain(request.Point), GeoRadiusMapper.ToDomain(request.Radius), cancellationToken);
        return Ok(Envelope(new WithinRadiusResultDTO(result.WithinRadius, result.Distance)));
    }

    [HttpPost("operations/intersects")]
    [Authorize(Policy = GeospatialPolicies.Read)]
    [OpenApiRequestExample<IntersectsExample>]
    [ProducesResponseType<ResponseBaseDTO<IntersectsResultDTO>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public async Task<IActionResult> Intersects([FromBody] IntersectsRequestDTO request,
        CancellationToken cancellationToken)
    {
        var intersects = await _intersectsUseCase.ExecuteAsync(GeoPolygonMapper.ToDomain(request.PolygonA),
            GeoPolygonMapper.ToDomain(request.PolygonB), cancellationToken);
        return Ok(Envelope(new IntersectsResultDTO(intersects)));
    }

    /// <summary>Approximate distance in meters between two points (planar, see GEO-11).</summary>
    [HttpPost("operations/distance")]
    [Authorize(Policy = GeospatialPolicies.Read)]
    [ProducesResponseType<ResponseBaseDTO<DistanceResultDTO>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public async Task<IActionResult> Distance([FromBody] DistanceRequestDTO request,
        CancellationToken cancellationToken)
    {
        var distance = await _distanceUseCase.ExecuteAsync(GeoPointMapper.ToDomain(request.From),
            GeoPointMapper.ToDomain(request.To), cancellationToken);
        return Ok(Envelope(new DistanceResultDTO(distance)));
    }

    [HttpPost("operations/evaluate-batch")]
    [Authorize(Policy = GeospatialPolicies.Read)]
    [ProducesResponseType<ResponseBaseDTO<BatchResponseDTO>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public async Task<IActionResult> EvaluateBatch([FromBody] BatchRequestDTO request,
        CancellationToken cancellationToken)
    {
        return Ok(Envelope(await _batchEvaluateUseCase.ExecuteAsync(request, cancellationToken)));
    }

    /// <summary>Recorded events within a radius around a point, newest first.</summary>
    [HttpPost("events/search-by-radius")]
    [Authorize(Policy = GeospatialPolicies.SearchEvents)]
    [ProducesResponseType<ResponseBaseDTO<PagedResultDTO<GeospatialEventDTO>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    public async Task<IActionResult> SearchByRadius([FromBody] SearchByRadiusRequestDTO request,
        [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken cancellationToken)
    {
        Pagination.TryResolve(page, pageSize, out var resolvedPage, out var resolvedPageSize, out var errors);
        ValidatePoint(request.Center, "center", errors);
        if (request.RadiusMeters <= 0) errors["radiusMeters"] = ["The radiusMeters must be greater than zero."];
        if (errors.Count > 0) return Invalid(errors);
        if (!TryResolveTenantScope(request.TenantId, out var tenantIds)) return TenantForbidden();

        var result = await _searchUseCase.SearchByRadiusAsync(request.Center.Latitude, request.Center.Longitude,
            request.RadiusMeters, tenantIds, resolvedPage, resolvedPageSize, cancellationToken);
        return Ok(Envelope(result));
    }

    /// <summary>Recorded events inside a polygon (at least 3 points), newest first.</summary>
    [HttpPost("events/search-by-polygon")]
    [Authorize(Policy = GeospatialPolicies.SearchEvents)]
    [ProducesResponseType<ResponseBaseDTO<PagedResultDTO<GeospatialEventDTO>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    public async Task<IActionResult> SearchByPolygon([FromBody] SearchByPolygonRequestDTO request,
        [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken cancellationToken)
    {
        Pagination.TryResolve(page, pageSize, out var resolvedPage, out var resolvedPageSize, out var errors);
        if (request.Polygon.Count < 3) errors["polygon"] = ["The polygon must have at least 3 points."];
        for (var i = 0; i < request.Polygon.Count; i++) ValidatePoint(request.Polygon[i], $"polygon[{i}]", errors);
        if (errors.Count > 0) return Invalid(errors);
        if (!TryResolveTenantScope(request.TenantId, out var tenantIds)) return TenantForbidden();

        var result = await _searchUseCase.SearchByPolygonAsync(
            request.Polygon.Select(p => (p.Latitude, p.Longitude)).ToList(), tenantIds, resolvedPage, resolvedPageSize,
            cancellationToken);
        return Ok(Envelope(result));
    }

    private static void ValidatePoint(PointDTO point, string field, Dictionary<string, string[]> errors)
    {
        if (point.Latitude is < -90 or > 90 || point.Longitude is < -180 or > 180)
            errors[field] = ["Latitude must be between -90 and 90 and longitude between -180 and 180."];
    }

    /// <summary>
    /// The tenants whose events the caller may search. A service token (platform level, ADR-0020) or a user with
    /// <c>Platform.Read</c> (ADR-0022) searches every event, records without a tenant included, or only
    /// <paramref name="requested"/>; another user token searches the requested tenant when its <c>tenant_id</c> claims
    /// include it, or else every tenant in its claims. A user token with no tenant is denied.
    /// </summary>
    private bool TryResolveTenantScope(Guid? requested, out IReadOnlyCollection<Guid>? tenantIds)
    {
        var platformRead = User.HasPlatformRead();
        if (User.IsServicePrincipal() || platformRead)
        {
            if (platformRead) PlatformReadAccess.Record(HttpContext, requested?.ToString());
            tenantIds = requested is { } tenant ? [tenant] : null;
            return true;
        }

        var authorized = User.TenantIds()
            .Select(value => Guid.TryParse(value, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .ToHashSet();
        tenantIds = requested is { } wanted ? (authorized.Contains(wanted) ? [wanted] : null) : authorized;
        return tenantIds is { Count: > 0 };
    }

    // Same answer whether the tenant exists or not, so a search does not reveal other tenants.
    private IActionResult TenantForbidden() =>
        new ProblemResult(ApiProblems.Create(HttpContext, StatusCodes.Status403Forbidden, ApiProblems.TenantAccessDenied,
            "The token is not authorized for the requested tenant."));

    private IActionResult Invalid(Dictionary<string, string[]> errors) =>
        new ProblemResult(ApiProblems.Create(HttpContext, StatusCodes.Status400BadRequest, ApiProblems.ValidationError,
            "One or more fields are invalid.", errors));

    private static ResponseBaseDTO<T> Envelope<T>(T data) =>
        new() { StatusCode = StatusCodes.Status200OK, Success = true, Data = data };
}
