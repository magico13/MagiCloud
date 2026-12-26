using MagiCloud.Services;
using MagiCloud.Storage;
using MagiCommon.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace MagiCloud.Controllers;

[Route("api/[controller]")]
[Authorize]
[ApiController]
public class AdminController : ControllerBase
{
    private ILogger<AdminController> Logger { get; }
    private IStorageFileRepository Elastic { get; }
    private TextExtractionQueueWrapper ExtractionQueue { get; }

    public AdminController(
        ILogger<AdminController> logger,
        IStorageFileRepository elastic,
        TextExtractionQueueWrapper extractionQueue)
    {
        Logger = logger;
        Elastic = elastic;
        ExtractionQueue = extractionQueue;
    }

    [HttpPost]
    [Route("extractText")]
    public async Task<IActionResult> ExtractText([FromQuery] bool force = false, [FromQuery] string? mimeTypes = null)
    {
        // run text extraction on all docs that are missing text
        // if force is true then do it for docs that already have text as well
        var userId = User.GetUserId();
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Forbid();
        }
        var docList = await Elastic.GetDocumentsAsync(userId, false);
        var filteredList = docList;
        if (!string.IsNullOrWhiteSpace(mimeTypes))
        {
            var split = mimeTypes.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            filteredList = docList.FindAll(f => split.Contains(f.MimeType, StringComparer.OrdinalIgnoreCase));
        }
        Logger.LogInformation(
            "Performing text extraction on up to {Count} documents. Force is {Flag}",
            filteredList.Count,
            force);

        foreach (var doc in filteredList)
        {
            // GetDocumentsAsync excludes the text field, so check the
            // document itself to see whether extraction is needed.
            if (force || string.IsNullOrWhiteSpace((await Elastic.GetDocumentByIdAsync(doc.Id, true))?.Text))
            {
                ExtractionQueue.AddFileToQueue(doc.Id);
            }
        }

        return Ok(filteredList.Count);
    }
}