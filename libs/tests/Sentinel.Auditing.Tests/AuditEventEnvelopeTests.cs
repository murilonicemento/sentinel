using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Sentinel.Auditing.Tests;

/// <summary>The v1 envelope as audit-compliance reads it, and the actor taken from the validated identity.</summary>
public sealed class AuditEventEnvelopeTests
{
    [Fact]
    public void AnEvent_IsSerializedWithTheV1FieldsAndAUtcTimestamp()
    {
        using var activity = new Activity("test").Start();
        var envelope = AuditEventEnvelope.Create("plan-created:1", "PlanCreated", "tenants-billing",
            new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.FromHours(-3)), null, "plan.create",
            new AuditActor(AuditActor.UserType, "admin-1"), new AuditResource("Plan", "1"),
            afterState: new { Name = "Municipal" });

        using var json = JsonDocument.Parse(AuditEventSerializer.Serialize(envelope));
        var root = json.RootElement;

        Assert.Equal(1, root.GetProperty("EventVersion").GetInt32());
        Assert.Equal("2026-01-15T12:00:00.0000000Z", root.GetProperty("OccurredAt").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("TenantId").ValueKind);
        Assert.Equal(activity.TraceId.ToString(), root.GetProperty("CorrelationId").GetString());
        Assert.Equal("User", root.GetProperty("Actor").GetProperty("Type").GetString());
        Assert.Equal("Municipal", root.GetProperty("AfterState").GetProperty("Name").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("BeforeState").ValueKind);
    }

    [Theory]
    [InlineData("3fa85f64-5717-4562-b3fc-2c963f66afa6", "3fa85f64-5717-4562-b3fc-2c963f66afa6")]
    [InlineData("3FA85F64-5717-4562-B3FC-2C963F66AFA6", "3fa85f64-5717-4562-b3fc-2c963f66afa6")]
    [InlineData("tenant-a", null)]
    [InlineData("00000000-0000-0000-0000-000000000000", null)]
    [InlineData(null, null)]
    public void OnlyANonEmptyUuid_IsSentAsTheTenant(string? tenant, string? expected) =>
        Assert.Equal(expected, AuditEventEnvelope.TenantOrNull(tenant));

    [Fact]
    public void ADatabaseValueWithoutKind_IsTakenAsUtc() =>
        Assert.Equal(TimeSpan.Zero,
            AuditEventEnvelope.Utc(new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Unspecified)).Offset);

    [Theory]
    [InlineData(false, "User")]
    [InlineData(true, "Service")]
    public void AnAuthenticatedRequest_IsAuditedAsItsSubject(bool servicePrincipal, string expectedType)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "caller-1")], "Bearer"));
        var actor = Actor(user, servicePrincipal).Get();

        Assert.Equal(new AuditActor(expectedType, "caller-1"), actor);
    }

    [Fact]
    public void WithoutAnAuthenticatedRequest_TheActorIsTheService()
    {
        Assert.Equal(AuditActor.System("demo"), Actor(new ClaimsPrincipal(new ClaimsIdentity()), false).Get());
        Assert.Equal(AuditActor.System("demo"),
            new HttpCurrentActor(new HttpContextAccessor(), "demo", _ => false).Get());
    }

    private static HttpCurrentActor Actor(ClaimsPrincipal user, bool servicePrincipal) =>
        new(new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = user } }, "demo",
            _ => servicePrincipal);
}
