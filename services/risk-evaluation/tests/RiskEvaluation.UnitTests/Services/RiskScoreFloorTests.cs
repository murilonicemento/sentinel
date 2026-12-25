using RiskEvaluation.Domain.Enums;
using RiskEvaluation.Domain.Services;
using Xunit;

namespace RiskEvaluation.UnitTests.Services;

/// <summary>The catalog matrix level as a floor of the score (RE-20).</summary>
public class RiskScoreFloorTests
{
    [Theory]
    [InlineData(RiskLevel.Medium)]
    [InlineData(RiskLevel.High)]
    [InlineData(RiskLevel.Critical)]
    public void EachFloorClassifiesBackToItsLevel(RiskLevel level) =>
        Assert.Equal(level, RiskCalculationService.ClassifyRiskLevel(RiskCalculationService.ScoreFloor(level)));

    [Theory]
    [InlineData(0.18, RiskLevel.Critical, 0.9, RiskLevel.Critical)]
    [InlineData(0.18, RiskLevel.High, 0.75, RiskLevel.High)]
    [InlineData(0.18, RiskLevel.Medium, 0.5, RiskLevel.Medium)]
    [InlineData(0.65, RiskLevel.Critical, 0.9, RiskLevel.Critical)]
    public void AHigherMatrixLevelRaisesTheScoreToItsFloor(double score, RiskLevel matrixLevel, double expectedScore,
        RiskLevel expectedLevel)
    {
        var (raised, level) = RiskCalculationService.ApplyMatrixFloor(score, matrixLevel);

        Assert.Equal(expectedScore, raised, 3);
        Assert.Equal(expectedLevel, level);
    }

    [Theory]
    [InlineData(0.85, RiskLevel.High)]
    [InlineData(0.7, RiskLevel.High)]
    [InlineData(0.2, RiskLevel.Low)]
    [InlineData(0.62, null)]
    public void ANoHigherMatrixLevelKeepsTheScoreAndItsLevel(double score, RiskLevel? matrixLevel)
    {
        var (kept, level) = RiskCalculationService.ApplyMatrixFloor(score, matrixLevel);

        Assert.Equal(score, kept);
        Assert.Equal(RiskCalculationService.ClassifyRiskLevel(score), level);
    }
}
