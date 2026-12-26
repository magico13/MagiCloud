using FluentAssertions;
using Goggles.TextExtraction;
using Goggles.Transcription;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace Goggles.Tests.Unit;

public class AudioExtractorTests
{
    private static AudioExtractor CreateExtractor(
        IAudioDurationProber prober, ITranscriptionService transcription, TimeSpan maxDuration)
    {
        var config = new GogglesConfiguration
        {
            WhisperTranscriptionConfiguration = new WhisperTranscriptionConfiguration
            {
                MaxDuration = maxDuration
            }
        };
        return new AudioExtractor(transcription, prober, Options.Create(config),
            NullLogger<AudioExtractor>.Instance);
    }

    private static MemoryStream StreamOf(string content) => new(System.Text.Encoding.UTF8.GetBytes(content));

    [Fact]
    public async Task ExtractTextAsync_OverMaxDuration_SkipsTranscription()
    {
        var prober = Substitute.For<IAudioDurationProber>();
        prober.ProbeDurationAsync(Arg.Any<Stream>(), Arg.Any<string>())
            .Returns(Task.FromResult<TimeSpan?>(TimeSpan.FromHours(3)));
        var transcription = Substitute.For<ITranscriptionService>();
        var extractor = CreateExtractor(prober, transcription, TimeSpan.FromMinutes(30));

        var result = await extractor.ExtractTextAsync(StreamOf("fake"), "long.mp3", "audio/mpeg");

        result.Text.Should().BeNull();
        await transcription.DidNotReceive().TranscribeStreamAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task ExtractTextAsync_UnderMaxDuration_Transcribes()
    {
        var prober = Substitute.For<IAudioDurationProber>();
        prober.ProbeDurationAsync(Arg.Any<Stream>(), Arg.Any<string>())
            .Returns(Task.FromResult<TimeSpan?>(TimeSpan.FromMinutes(5)));
        var transcription = Substitute.For<ITranscriptionService>();
        transcription.TranscribeStreamAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns("hello world");
        var extractor = CreateExtractor(prober, transcription, TimeSpan.FromMinutes(30));

        var result = await extractor.ExtractTextAsync(StreamOf("fake"), "short.mp3", "audio/mpeg");

        result.Text.Should().Be("hello world");
    }

    [Fact]
    public async Task ExtractTextAsync_UnknownDuration_Transcribes()
    {
        var prober = Substitute.For<IAudioDurationProber>();
        prober.ProbeDurationAsync(Arg.Any<Stream>(), Arg.Any<string>())
            .Returns(Task.FromResult<TimeSpan?>(null));
        var transcription = Substitute.For<ITranscriptionService>();
        transcription.TranscribeStreamAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns("hello world");
        var extractor = CreateExtractor(prober, transcription, TimeSpan.FromMinutes(30));

        var result = await extractor.ExtractTextAsync(StreamOf("fake"), "mystery.bin", "audio/mpeg");

        result.Text.Should().Be("hello world");
    }

    [Fact]
    public async Task ExtractTextAsync_GuardDisabled_DoesNotProbe()
    {
        var prober = Substitute.For<IAudioDurationProber>();
        var transcription = Substitute.For<ITranscriptionService>();
        transcription.TranscribeStreamAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns("hello world");
        var extractor = CreateExtractor(prober, transcription, TimeSpan.Zero);

        var result = await extractor.ExtractTextAsync(StreamOf("fake"), "any.mp3", "audio/mpeg");

        result.Text.Should().Be("hello world");
        await prober.DidNotReceive().ProbeDurationAsync(Arg.Any<Stream>(), Arg.Any<string>());
    }

    [Fact]
    public async Task FfprobeDurationProber_ReportsDurationOfRealWav()
    {
        var prober = new FfprobeDurationProber(NullLogger<FfprobeDurationProber>.Instance);

        // 1 second of 8 kHz mono 16-bit PCM WAV.
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + 16000);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(8000);
            writer.Write(16000);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            writer.Write(16000);
            for (var i = 0; i < 8000; i++)
            {
                writer.Write((short)0);
            }
        }
        stream.Position = 0;

        var duration = await prober.ProbeDurationAsync(stream, "tone.wav");

        duration.Should().NotBeNull();
        duration!.Value.Should().Be(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task FfprobeDurationProber_GarbageContent_ReturnsNull()
    {
        var prober = new FfprobeDurationProber(NullLogger<FfprobeDurationProber>.Instance);

        var duration = await prober.ProbeDurationAsync(StreamOf("not media at all"), "junk.mp3");

        duration.Should().BeNull();
    }
}
