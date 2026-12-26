using Goggles.OCR;
using Goggles.TextExtraction;
using Goggles.Transcription;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Goggles;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddLens(
        this IServiceCollection services,
        Action<GogglesConfiguration> configureOptions)
    {
        services.Configure(configureOptions);
        var config = new GogglesConfiguration();
        configureOptions(config);

        services.AddSingleton<ILens, Lens>();

        // OCR engine(s): pick the first configured engine in the
        // preferred order, falling back to Tesseract (which fails soft
        // when its native libraries are unavailable).
        var preferred = config.LlmOcrConfiguration?.PreferredEngines ?? [];
        var candidates = new List<(string Name, Action<IServiceCollection> Register)>
        {
            ("azure", s => s.AddHttpClient<IOcrEngine, AzureOcrEngine>()),
            ("llm", s => s.AddSingleton<IOcrEngine, LlmOcrEngine>()),
            ("tesseract", s => s.AddSingleton<IOcrEngine, TesseractOcrEngine>()),
        };
        var ordered = preferred
            .SelectMany(name => candidates.Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
            .Concat(candidates.Where(c => preferred.All(n => !string.Equals(n, c.Name, StringComparison.OrdinalIgnoreCase))))
            .DistinctBy(c => c.Name);
        foreach (var (name, register) in ordered)
        {
            if (IsConfigured(name, config))
            {
                register(services);
                break;
            }
        }

        static bool IsConfigured(string engine, GogglesConfiguration cfg) => engine switch
        {
            "azure" => !string.IsNullOrWhiteSpace(cfg.AzureOCRConfiguration?.SubscriptionKey)
                       && !string.IsNullOrWhiteSpace(cfg.AzureOCRConfiguration?.VisionEndpoint),
            "llm" => !string.IsNullOrWhiteSpace(cfg.LlmOcrConfiguration?.ApiBaseUrl)
                     && !string.IsNullOrWhiteSpace(cfg.LlmOcrConfiguration?.Model),
            _ => true // tesseract is always "available" (fails soft without native libs)
        };

        // Audio Transcriber(s)
        var whisperUrl = config.WhisperTranscriptionConfiguration?.Url;
        if (!string.IsNullOrWhiteSpace(whisperUrl) && Uri.TryCreate(whisperUrl, UriKind.Absolute, out var whisperBaseAddress))
        {
            services.AddHttpClient<ITranscriptionService, WhisperTranscriptionService>(c =>
            {
                c.Timeout = TimeSpan.FromMinutes(30);
                c.BaseAddress = whisperBaseAddress;
            });
        }

        services.AddSingleton<IAudioDurationProber, FfprobeDurationProber>();

        // Text extractors
        services.AddSingleton<ITextExtractor, PlainTextExtractor>();
        services.AddSingleton<ITextExtractor, PdfExtractor>();
        services.AddSingleton<ITextExtractor, ImageExtractor>();
        services.AddSingleton<ITextExtractor, AudioExtractor>();

        return services;
    }
}