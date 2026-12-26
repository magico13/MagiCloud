using System;
using System.IO;
using System.Threading.Tasks;

namespace Goggles.TextExtraction;

/// <summary>Probes a media file's duration. Returns null when it cannot be determined.</summary>
public interface IAudioDurationProber
{
    Task<TimeSpan?> ProbeDurationAsync(Stream stream, string filename);
}
