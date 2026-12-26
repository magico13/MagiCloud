using FluentAssertions;
using MagiCloud.Services;

namespace MagiCloud.Tests.Unit;

public class ReencryptEtaTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void EstimateFinishUtc_returns_null_below_1_mib()
    {
        ReencryptEta.EstimateFinishUtc(1024 * 1024 - 1, 10L * 1024 * 1024, Start, Start.AddSeconds(10))
            .Should().BeNull();
    }

    [Fact]
    public void EstimateFinishUtc_returns_null_when_complete()
    {
        ReencryptEta.EstimateFinishUtc(10L * 1024 * 1024, 10L * 1024 * 1024, Start, Start.AddSeconds(10))
            .Should().BeNull();
    }

    [Fact]
    public void EstimateFinishUtc_returns_null_with_no_elapsed_time()
    {
        ReencryptEta.EstimateFinishUtc(2L * 1024 * 1024, 10L * 1024 * 1024, Start, Start)
            .Should().BeNull();
    }

    [Fact]
    public void EstimateFinishUtc_is_linear_from_overall_throughput()
    {
        // 4 MiB in 10s = 409600 B/s; 12 MiB remaining => finishes 30s after the snapshot.
        ReencryptEta.EstimateFinishUtc(4L * 1024 * 1024, 16L * 1024 * 1024, Start, Start.AddSeconds(10))
            .Should().Be(Start.AddSeconds(40));
    }

    [Fact]
    public void EstimateFinishUtc_is_stable_while_no_new_snapshot_arrives()
    {
        // The projection is anchored at the snapshot time, so later ticks
        // that only subtract elapsed time do not inflate the estimate.
        var snapshot = Start.AddSeconds(10);
        var finish = ReencryptEta.EstimateFinishUtc(4L * 1024 * 1024, 16L * 1024 * 1024, Start, snapshot);
        finish.Should().Be(snapshot.AddSeconds(30));
    }
}
