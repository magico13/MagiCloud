using MagiCloud.Storage;
using MagiCommon.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace MagiCloud.Services;

/// <summary>
/// The service that actually processes the text extraction queue.
/// </summary>
public class TextExtractionQueueBackgroundService(
    ILogger<TextExtractionQueueBackgroundService> logger,
    TextExtractionQueueWrapper extractionQueueWrapper,
    ExtractionHelper extractionHelper,
    IStorageFileRepository elasticManager) : BackgroundService
{
    public int DefaultMaxAttempts { get; set; } = 5;
    public TimeSpan PollingPeriod { get; set; } = TimeSpan.FromSeconds(1);

    private async Task ProcessMessage(Message<string>? message)
    {
        var fileId = message?.Content;
        if (string.IsNullOrWhiteSpace(fileId))
        {
            return;
        }

        extractionQueueWrapper.SetCurrentFileId(fileId);
        try
        {
            // Process the message by getting the required info from the StorageManager
            // And then calling the ExtractionHelper to extract the text
            // Then update the file in Elastic
            logger.LogInformation("Text Processing for file: {FileId}", fileId);
            var (_, text, contentType) = await extractionHelper.ExtractTextAsync(fileId, true);
            if (contentType is null)
            {
                logger.LogWarning("No content type for file {FileId}; skipping text update.", fileId);
                return;
            }
            // Update the document with the new text
            if (!string.IsNullOrEmpty(text))
            {
                var fileInfo = await elasticManager.GetDocumentByIdAsync(fileId, false);
                if (fileInfo is null)
                {
                    logger.LogWarning("Document {FileId} no longer exists; skipping text update.", fileId);
                    return;
                }
                fileInfo.Text = text;
                fileInfo.MimeType = contentType;
                await elasticManager.UpdateFileAttributesAsync(fileInfo);
            }
            // If we got no text we don't bother updating the file
        }
        catch (Exception ex)
        {
            // Log error and retry, but drop the message once attempts are exhausted
            logger.LogError(ex, "Error processing file {FileId}: {Message}", fileId, ex.Message);
            if (message is not null && message.RetryCount < DefaultMaxAttempts)
            {
                extractionQueueWrapper.AddMessage(message);
            }
            else
            {
                logger.LogError("Message reached max attempts of {MaxAttempts}: {FileId}", DefaultMaxAttempts, fileId);
            }
        }
        finally
        {
            extractionQueueWrapper.SetCurrentFileId(null);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // while there are messages, process them as fast as possible
                Message<string>? message;
                while ((message = extractionQueueWrapper.PopMessage()) is not null
                    && !stoppingToken.IsCancellationRequested)
                {
                    await ProcessMessage(message);
                    // TODO: If cancellation is requested while ProcessMessage is running,
                    // it may not stop within the allowed time. Extract Text should allow cancellation.
                }

                // Sleep between polls
                await Task.Delay(PollingPeriod, stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Text Extraction Queue processing encountered an exception. Ignoring and continuing.");
            }
        }

        logger.LogInformation("Shutting down Text Extraction Queue processing");
    }
}