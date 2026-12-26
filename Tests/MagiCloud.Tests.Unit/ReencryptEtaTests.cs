using FluentAssertions;
using MagiCloud.Services;

namespace MagiCloud.Tests.Unit;

public class ReencryptEtaTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void EstimateRemaining_returns_null_below_1_mib()
    {
        ReencryptEta.EstimateRemaining(1024 * 1024 - 1, 10L * 1024 * 1024, Start, Start.AddSeconds(10))
            .Should().BeNull();
    }

    [Fact]
    public void EstimateRemaining_returns_null_when_complete()
    {
        ReencryptEta.EstimateRemaining(10L * 1024 * 1024, 10L * 1024 * 1024, Start, Start.AddSeconds(10))
            .Should().BeNull();
    }

    [Fact]
    public void EstimateRemaining_returns_null_with_no_elapsed_time()
    {
        ReencryptEta.EstimateRemaining(2L * 1024 * 1024, 10L * 1024 * 1024, Start, Start)
            .Should().BeNull();
    }

    [Fact]
    public void EstimateRemaining_is_linear_from_throughput()
    {
        // 4 MiB in 10s = 409600 B/s; 12 MiB remaining => 30s.
        ReencryptEta.EstimateRemaining(4L * 1024 * 1024, 16L * 1024 * 1024, Start, Start.AddSeconds(10))
            .Should().Be(TimeSpan.FromSeconds(30));
    }
}
