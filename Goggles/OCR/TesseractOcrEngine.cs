using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Tesseract;

namespace Goggles.OCR;

public class TesseractOcrEngine : IOcrEngine, IDisposable
{
    private readonly ILogger<TesseractOcrEngine> _logger;
    private readonly SemaphoreSlim _engineLock = new(1, 1);
    private TesseractEngine? _engine;
    private bool _engineFailed;

    private const string ALPHANUMERIC_WHITELIST = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ 0123456789";
    private const string ALPHANUMERIC_WITH_PUNCTUATION = ALPHANUMERIC_WHITELIST + ".'?!-";

    public TesseractOcrEngine(ILogger<TesseractOcrEngine> logger)
    {
        _logger = logger;
    }

    public void Dispose()
    {
        _logger.LogInformation("Disposing TesseractOcrEngine");
        _engine?.Dispose();
        _engineLock.Dispose();
        GC.SuppressFinalize(this);
    }

    private TesseractEngine? GetEngine()
    {
        // Lazily create the engine on first use: the native Tesseract
        // libraries may not be installed (e.g. the Goggles Docker image),
        // and an eager constructor failure would take down every endpoint
        // including /api/status. Fail soft instead.
        if (_engine is not null || _engineFailed)
        {
            return _engine;
        }
        try
        {
            // Resolve tessdata relative to the app base directory, not the process
            // working directory, which may differ when launched from a container or script.
            var tessdataPath = Path.Combine(AppContext.BaseDirectory, "tessdata");
            if (!Directory.Exists(tessdataPath))
            {
                tessdataPath = "./tessdata";
            }
            _logger.LogInformation("Loading Tesseract data from {Path}", tessdataPath);
            _engine = new TesseractEngine(tessdataPath, "eng", EngineMode.Default);
            _engine.SetVariable("tessedit_char_whitelist", ALPHANUMERIC_WITH_PUNCTUATION);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Tesseract OCR is unavailable; image text extraction will be skipped.");
            _engineFailed = true;
            return null;
        }
        return _engine;
    }

    public async Task<OcrResult> ExtractText(Stream stream, string filename, string contentType)
    {
        await using var memoryStream = new MemoryStream();
        await stream.CopyToAsync(memoryStream);
        var imageBytes = memoryStream.ToArray();
        // TesseractEngine is not thread-safe, and this instance is a singleton,
        // so serialize access.
        await _engineLock.WaitAsync();
        try
        {
            var engine = GetEngine();
            if (engine is null)
            {
                return new(null, null);
            }
            using var img = Pix.LoadFromMemory(imageBytes);
            using var page = engine.Process(img);
            var text = page.GetText();
            _logger.LogDebug("Tesseract extracted {Count} characters.", text.Length);
            return new(text, null);
        }
        finally
        {
            _engineLock.Release();
        }
    }
}