using System;

namespace MagiCloud.Services;

/// <summary>Derives a time-remaining estimate from a re-encryption progress snapshot.</summary>
public static class ReencryptEta
{
    // Below 1 MiB the throughput sample is too noisy to mean anything.
    private const long MinBytesForEstimate = 1024 * 1024;

    public static TimeSpan? EstimateRemaining(
        long bytesProcessed, long bytesTotal, DateTimeOffset startedUtc, DateTimeOffset now)
    {
        if (bytesProcessed < MinBytesForEstimate || bytesTotal <= bytesProcessed)
        {
            return null;
        }
        var elapsed = now - startedUtc;
        if (elapsed <= TimeSpan.Zero)
        {
            return null;
        }
        var throughput = bytesProcessed / elapsed.TotalSeconds;
        return TimeSpan.FromSeconds((bytesTotal - bytesProcessed) / throughput);
    }
}
