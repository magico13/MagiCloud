using Microsoft.Extensions.Logging;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Goggles.TextExtraction;

internal class FfprobeDurationProber(ILogger<FfprobeDurationProber> logger) : IAudioDurationProber
{
    public async Task<TimeSpan?> ProbeDurationAsync(Stream stream, string filename)
    {
        var extension = Path.GetExtension(filename ?? string.Empty);
        var tempPath = Path.Combine(Path.GetTempPath(), $"magicloud-probe-{Guid.NewGuid():N}{extension}");
        try
        {
            var originalPosition = stream.CanSeek ? stream.Position : -1;
            if (stream.CanSeek)
            {
                stream.Position = 0;
            }
            await using (var temp = File.Create(tempPath))
            {
                await stream.CopyToAsync(temp);
            }
            if (stream.CanSeek)
            {
                stream.Position = originalPosition;
            }

            using var process = new Process
            {
                StartInfo = new ProcessStartInfo("ffprobe")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            process.StartInfo.ArgumentList.Add("-v");
            process.StartInfo.ArgumentList.Add("error");
            process.StartInfo.ArgumentList.Add("-show_entries");
            process.StartInfo.ArgumentList.Add("format=duration");
            process.StartInfo.ArgumentList.Add("-of");
            process.StartInfo.ArgumentList.Add("default=noprint_wrappers=1:nokey=1");
            process.StartInfo.ArgumentList.Add(tempPath);
            if (!process.Start())
            {
                logger.LogWarning("Could not start ffprobe to determine duration of {Filename}; allowing transcription.", filename);
                return null;
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var outputTask = process.StandardOutput.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                logger.LogWarning("ffprobe timed out determining duration of {Filename}; allowing transcription.", filename);
                return null;
            }
            var output = await outputTask;
            if (double.TryParse(output.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
            {
                return TimeSpan.FromSeconds(seconds);
            }
            logger.LogWarning("Could not parse ffprobe duration '{Output}' for {Filename}; allowing transcription.", output.Trim(), filename);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to probe duration of {Filename}; allowing transcription.", filename);
            return null;
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Failed to delete duration probe temp file {TempPath}.", tempPath);
            }
        }
    }
}
