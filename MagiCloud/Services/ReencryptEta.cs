using System;

namespace MagiCloud.Services;

/// <summary>Derives a time-remaining estimate from a re-encryption progress snapshot.</summary>
public static class ReencryptEta
{
    // Below 1 MiB the throughput sample is too noisy to mean anything.
    private const long MinBytesForEstimate = 1024 * 1024;

    /// <summary>
    /// Projects a finish time from the overall throughput observed since
    /// the pass started, evaluated as of the last progress snapshot.
    /// Callers should recompute this only when a new snapshot arrives and
    /// count down from the result between snapshots; re-deriving it from
    /// the current time would inflate the estimate while a large file is
    /// still in flight, since the byte count is frozen until it completes.
    /// </summary>
    public static DateTimeOffset? EstimateFinishUtc(
        long bytesProcessed, long bytesTotal, DateTimeOffset startedUtc, DateTimeOffset snapshotUtc)
    {
        if (bytesProcessed < MinBytesForEstimate || bytesTotal <= bytesProcessed)
        {
            return null;
        }
        var elapsed = snapshotUtc - startedUtc;
        if (elapsed <= TimeSpan.Zero)
        {
            return null;
        }
        var throughput = bytesProcessed / elapsed.TotalSeconds;
        return snapshotUtc + TimeSpan.FromSeconds((bytesTotal - bytesProcessed) / throughput);
    }
}
