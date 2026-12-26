using System.Net;
using System.Net.Http.Json;
using RiskEvaluation.IntegrationTests.Support;

namespace RiskEvaluation.IntegrationTests;

public class RiskEvaluationApiAuthorizationTests : IClassFixture<RiskEvaluationApiFactory>
{
    private static readonly object EvaluateRequest = new
    {
        latitude = -23,
        longitude = -46,
        timestamp = DateTime.UtcNow,
        metrics = new { windGust = 10 }
    };

    private readonly RiskEvaluationApiFactory _factory;

    public RiskEvaluationApiAuthorizationTests(RiskEvaluationApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Evaluate_WithoutToken_Returns401()
    {
        var response = await _factory.CreateClientWithToken(null)
            .PostAsJsonAsync("/api/v1/risk-evaluation/evaluations", EvaluateRequest);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetById_WithoutToken_Returns401()
    {
        var response = await _factory.CreateClientWithToken(null).GetAsync($"/api/v1/risk-evaluation/evaluations/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Evaluate_WithReadOnlyRole_Returns403()
    {
        var response = await _factory.CreateClientWithToken(TestTokens.User(["RiskEvaluation.Read"]))
            .PostAsJsonAsync("/api/v1/risk-evaluation/evaluations", EvaluateRequest);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task GetById_WithPlatformRead_PassesAuthorization()
    {
        var response = await _factory.CreateClientWithToken(TestTokens.User(["Platform.Read"]))
            .GetAsync($"/api/v1/risk-evaluation/evaluations/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Writes_WithPlatformRead_Return403()
    {
        var client = _factory.CreateClientWithToken(TestTokens.User(["Platform.Read"]));

        var evaluate = await client.PostAsJsonAsync("/api/v1/risk-evaluation/evaluations", EvaluateRequest);
        var model = await client.PutAsJsonAsync("/api/v1/risk-evaluation/model", new { version = "2" });

        Assert.Equal(HttpStatusCode.Forbidden, evaluate.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, model.StatusCode);
    }

    [Fact]
    public async Task UpdateModel_WithWriteRoleButNotAdmin_Returns403()
    {
        var response = await _factory.CreateClientWithToken(TestTokens.User(["RiskEvaluation.Write"]))
            .PutAsJsonAsync("/api/v1/risk-evaluation/model", new { version = "2" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task UpdateModel_AsAdmin_IsAuditedAsAPlatformRecordOfTheCaller()
    {
        var version = $"audit-{Guid.NewGuid():N}";

        var response = await _factory.CreateClientWithToken(TestTokens.User(["RiskEvaluation.Admin"]))
            .PutAsJsonAsync("/api/v1/risk-evaluation/model",
                new { version, parameters = new Dictionary<string, double> { ["weight"] = 0.5 }, formula = "a*b" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var audit = Assert.Single(_factory.Audit.Published, item => item.Resource.Id == version);
        Assert.Equal("RiskModelUpdated", audit.EventType);
        Assert.Equal("risk-model.update", audit.Action);
        Assert.Null(audit.TenantId);
        Assert.Equal("User", audit.Actor.Type);
    }
}
