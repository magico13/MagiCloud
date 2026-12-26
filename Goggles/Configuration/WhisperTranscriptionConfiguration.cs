using System;

namespace Goggles;

public class WhisperTranscriptionConfiguration
{
    public string Url { get; set; } = "http://localhost:9000";

    /// <summary>
    /// Maximum media duration to transcribe. Longer files are skipped
    /// rather than saturating the host. TimeSpan.Zero disables the guard.
    /// </summary>
    public TimeSpan MaxDuration { get; set; } = TimeSpan.FromMinutes(30);
}