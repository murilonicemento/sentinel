using Xunit;

namespace Sentinel.DeadLetterReplay.Tests;

public sealed class ReplayOptionsTests
{
    private static readonly string[] Required = ["--bootstrap-servers", "localhost:29092", "--dead-letter-topic", "dlq"];

    [Fact]
    public void WithoutExecute_ItIsADryRun()
    {
        var (options, error) = ReplayOptions.Parse(Required);

        Assert.Null(error);
        Assert.False(options!.Execute);
    }

    [Fact]
    public void AllOptions_AreRead()
    {
        var (options, error) = ReplayOptions.Parse([
            .. Required, "--group", "g", "--error-code", "A", "--error-code", "B", "--original-topic", "t",
            "--target-topic", "r", "--failed-from", "2026-12-25T10:00:00Z", "--failed-until", "2026-12-25T11:00:00Z",
            "--partition", "1", "--from-offset", "3", "--until-offset", "9", "--max", "5", "--execute"
        ]);

        Assert.Null(error);
        Assert.Equal("g", options!.Group);
        Assert.Equal(new HashSet<string> { "A", "B" }, options.ErrorCodes);
        Assert.Equal(("t", "r"), (options.OriginalTopic, options.TargetTopic));
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero), options.FailedFrom);
        Assert.Equal((1, 3L, 9L, 5), (options.Partition, options.FromOffset, options.UntilOffset, options.Max));
        Assert.True(options.Execute);
    }

    [Theory]
    [InlineData("--dead-letter-topic", "dlq")]
    [InlineData("--bootstrap-servers", "k")]
    public void ARequiredOption_IsMissing(params string[] args) => Assert.NotNull(ReplayOptions.Parse(args).Error);

    [Theory]
    [InlineData("--unknown", "x")]
    [InlineData("--group")]
    [InlineData("--from-offset", "3")]
    [InlineData("--max", "0")]
    [InlineData("--partition", "-1")]
    [InlineData("--failed-from", "yesterday")]
    public void AnInvalidOption_IsRejected(params string[] extra) =>
        Assert.NotNull(ReplayOptions.Parse([.. Required, .. extra]).Error);
}
