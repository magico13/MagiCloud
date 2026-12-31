using MagiCloud.Configuration;
using MagiCloud.DataManager;
using MagiCommon.Extensions;
using MagiCommon.Models;
using MagiCommon.Models.AssistantChat;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI.Responses;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace MagiCloud.Services.ChatServices;

public class ChatAssistantCommandHandler(
    ILogger<ChatAssistantCommandHandler> logger,
    StorageManager storageManager,
    TextExtractionQueueWrapper extractionQueue,
    TextExtractionQueueStatusService queueStatus,
    IDataManager dataManager,
    ShareService shareService,
    IOptions<AssistantSettings> assistantSettings)
{
    public static Dictionary<string, Function> AvailableFunctionDefinitions { get; } = new()
    {
        ["get_time"] = new()
        {
            Name = "get_time",
            Description = "Gets the current time.",
            Parameters = new()
        },
        ["get_text"] = new()
        {
            Name = "get_text",
            Description = "Gets a segment of the text rendition of a document. Provide a segment number to request a specific segment.",
            Parameters = new()
            {
                Properties = new()
                {
                    ["doc_id"] = new()
                    {
                        Description = "The ID of the document to get the text of.",
                        Type = "string"
                    },
                    ["segment"] = new()
                    {
                        Description = "The segment number of document to get. Defaults to the first segment (0).",
                        Type = "string"
                    }
                },
                Required = ["doc_id"]
            }
        },
        ["get_metadata"] = new()
        {
            Name = "get_metadata",
            Description = "Gets the metadata of a document, such as owner, last modified, and who it is shared with.",
            Parameters = new()
            {
                Properties = new()
                {
                    ["doc_id"] = new()
                    {
                        Description = "The ID of the document to get the metadata of.",
                        Type = "string"
                    }
                },
                Required = ["doc_id"]
            }
        },
        ["process"] = new()
        {
            Name = "process",
            Description = "Reruns automatic processing on a document. This is a long process and requires user confirmation. Jobs requested here go to the front of the processing queue; use queue_status to check on them.",
            Parameters = new()
            {
                Properties = new()
                {
                    ["doc_id"] = new()
                    {
                        Description = "The ID of the document to process.",
                        Type = "string"
                    }
                },
                Required = ["doc_id"]
            }
        },
        ["queue_status"] = new()
        {
            Name = "queue_status",
            Description = "Checks the text extraction processing queue: which file is currently being processed and which files are waiting (in processing order). Filenames are only shown for the user's own files; other users' files appear as IDs. Optionally pass doc_id to get the status of one document.",
            Parameters = new()
            {
                Properties = new()
                {
                    ["doc_id"] = new()
                    {
                        Description = "Optional ID of a document to check the status of.",
                        Type = "string"
                    }
                }
            }
        },
        ["search"] = new()
        {
            Name = "search",
            Description = "Searches through the user's documents for the given keywords.",
            Parameters = new()
            {
                Properties = new()
                {
                    ["keywords"] = new()
                    {
                        Description = "The keywords to search for.",
                        Type = "string"
                    }
                },
                Required = ["keywords"]
            }
        },
        ["search_within"] = new()
        {
            Name = "search_within",
            Description = "Searches within a single document for the given keywords and returns excerpts of text around each match, including the character offset and the get_text segment number containing the match.",
            Parameters = new()
            {
                Properties = new()
                {
                    ["doc_id"] = new()
                    {
                        Description = "The ID of the document to search within.",
                        Type = "string"
                    },
                    ["keywords"] = new()
                    {
                        Description = "The keywords to search for. Multiple whitespace-separated terms are searched independently.",
                        Type = "string"
                    }
                },
                Required = ["doc_id", "keywords"]
            }
        },
        ["list_folder"] = new()
        {
            Name = "list_folder",
            Description = "Lists the files and folders directly inside a folder (not recursive). Omit folder_id to list the root folder. Returns each entry's id, name, and type (\"folder\" or \"file\"). Use the returned folder ids to walk deeper.",
            Parameters = new()
            {
                Properties = new()
                {
                    ["folder_id"] = new()
                    {
                        Description = "The ID of the folder to list. Omit for the root folder.",
                        Type = "string"
                    }
                }
            }
        },
        ["view_image"] = new()
        {
            Name = "view_image",
            Description = "Shows the assistant an image file so it can describe or answer questions about its visual contents. Only works for image files. The image is attached to the next message and is displayed to the user in the chat, so don't embed it in your reply.",
            Parameters = new()
            {
                Properties = new()
                {
                    ["doc_id"] = new()
                    {
                        Description = "The ID of the image file to view.",
                        Type = "string"
                    }
                },
                Required = ["doc_id"]
            }
        }
    };

    public async Task<ResponseResult?> HandleFunctionCallAsync(Chat chat, string userId, FunctionCallResponseItem functionCallItem)
    {
        var functionName = functionCallItem.FunctionName;
        var arguments = functionCallItem.FunctionArguments?.ToString() ?? "{}";
        var callId = functionCallItem.CallId;

        // switch on the function name, pass the arguments as-is
        (object? Response, byte[]? Image) result = functionName switch
        {
            "get_time" => (new Dictionary<string, object> { ["time"] = DateTimeOffset.Now }, null),
            "get_text" => (await HandleTextCommand(userId, arguments), null),
            "get_metadata" => (await HandleMetadataCommand(userId, arguments), null),
            "process" => (await HandleProcessCommand(userId, arguments), null),
            "queue_status" => (await HandleQueueStatusCommand(userId, arguments), null),
            "search" => (await HandleSearchCommand(userId, arguments), null),
            "search_within" => (await HandleSearchWithinCommand(userId, arguments), null),
            "view_image" => await HandleImageCommand(userId, arguments),
            "list_folder" => (await HandleListFolderCommand(userId, arguments), null),
            _ => (new Dictionary<string, object> { ["message"] = "Unknown command" }, null)
        };
        var (response, image) = result;

        if (response is null)
        {
            return null;
        }

        var completion = await chat.SendFunctionResult(
            callId,
            functionName,
            JsonSerializer.Serialize(response),
            image
        );

        return completion;
    }

    private async Task<(Dictionary<string, object>?, byte[]?)> HandleImageCommand(string userId, string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments) || string.IsNullOrWhiteSpace(userId))
        {
            return (new Dictionary<string, object> { ["message"] = "Invalid arguments." }, null);
        }

        var extractedArgs = ExtractArguments(arguments);
        var docId = extractedArgs?.GetValueOrDefault("doc_id");
        if (string.IsNullOrWhiteSpace(docId))
        {
            return (new Dictionary<string, object> { ["message"] = "Invalid arguments." }, null);
        }

        var (access, doc) = await storageManager.Files.GetDocumentAsync(userId, docId, false);
        if (access is not (FileAccessResult.FullAccess or FileAccessResult.ReadOnly))
        {
            return (new()
            {
                ["doc_id"] = docId,
                ["message"] = "Document not found or user does not have permission."
            }, null);
        }
        if (doc is null)
        {
            return (new()
            {
                ["doc_id"] = docId,
                ["message"] = "Document not found."
            }, null);
        }
        if (!doc.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return (new()
            {
                ["doc_id"] = doc.Id,
                ["message"] = "Document is not an image."
            }, null);
        }
        if (!dataManager.FileExists(doc.Id))
        {
            return (new()
            {
                ["doc_id"] = doc.Id,
                ["message"] = "Image content not found."
            }, null);
        }

        using var stream = dataManager.GetFile(doc.Id);
        var image = ImageResizer.ToJpeg(stream);
        if (image is null)
        {
            return (new()
            {
                ["doc_id"] = doc.Id,
                ["message"] = "Could not read image file."
            }, null);
        }

        // The chat renders attached images for the user, so say so: otherwise
        // the model tends to call view_image again, or to paste a duplicate
        // ![image](/api/filecontent/...) link into its answer.
        return (new()
        {
            ["doc_id"] = doc.Id,
            ["message"] = "Image attached and already displayed to the user in the chat. Describe it; do not call view_image for this file again and do not repeat the image link in your reply."
        }, image);
    }

    private async Task<Dictionary<string, object>?> HandleSearchCommand(string userId, string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments) || string.IsNullOrWhiteSpace(userId))
        {
            return new() { ["message"] = "Invalid arguments." };
        }

        // try to extract the search terms from the arguments
        string? searchTerms = null;
        try
        {
            var args = JsonSerializer.Deserialize<Dictionary<string, string>>(arguments);
            args?.TryGetValue("keywords", out searchTerms);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to deserialize arguments '{Arguments}' for user '{UserId}'", arguments, userId);
        }
        if (string.IsNullOrWhiteSpace(searchTerms))
        {
            return new()
            {
                ["Message"] = "Failed to parse arguments"
            };
        }

        logger.LogInformation("Assistant is searching for query '{Query}' for user '{UserId}'", searchTerms, userId);

        var response = new Dictionary<string, object>
        {
            ["search_terms"] = searchTerms,
            ["result_count"] = 0,
            ["results"] = null!
        };

        var searchResults = await storageManager.Files.SearchAsync(userId, searchTerms);
        // Convert the searchResults into a message
        if (searchResults?.Where(d => !d.IsDeleted)?.Any() != true)
        {
            // No results, return an empty response
            return response;
        }
        // We have results, grab the top N
        var filteredResults = searchResults.Where(d => !d.IsDeleted).Take(assistantSettings.Value.MaxSearchResults);
        response["result_count"] = filteredResults.Count();
        var jsonResultList = new List<Dictionary<string, string>>();
        response["results"] = jsonResultList;
        foreach (var doc in filteredResults)
        {
            jsonResultList.Add(new()
            {
                ["doc_id"] = doc.Id,
                ["filename"] = doc.GetFileName(),
                ["highlight"] = doc.Highlights?.FirstOrDefault() ?? string.Empty
            });
        }

        return response;
    }

    private async Task<Dictionary<string, object>?> HandleSearchWithinCommand(string userId, string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments) || string.IsNullOrWhiteSpace(userId))
        {
            return new() { ["message"] = "Invalid arguments." };
        }

        var extractedArgs = ExtractArguments(arguments);
        var docId = extractedArgs?.GetValueOrDefault("doc_id");
        var keywords = extractedArgs?.GetValueOrDefault("keywords");
        if (string.IsNullOrWhiteSpace(docId) || string.IsNullOrWhiteSpace(keywords))
        {
            return new() { ["message"] = "Invalid arguments." };
        }

        var (access, doc) = await storageManager.Files.GetDocumentAsync(userId, docId, true);
        if (access is not (FileAccessResult.FullAccess or FileAccessResult.ReadOnly))
        {
            return new()
            {
                ["doc_id"] = docId,
                ["message"] = "Document not found or user does not have permission."
            };
        }

        var terms = keywords.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var excerpts = SearchExcerpts.Find(
            doc?.Text ?? string.Empty,
            terms,
            maxResults: 5,
            contextChars: 250,
            segmentLength: assistantSettings.Value.TextSegmentLength);

        return new()
        {
            ["doc_id"] = doc?.Id ?? docId,
            ["keywords"] = keywords,
            ["total_length"] = (doc?.Text?.Length ?? 0).ToString(),
            ["matches"] = excerpts.Select(e => (object)new Dictionary<string, object>
            {
                ["start"] = e.Start.ToString(),
                ["segment"] = e.Segment.ToString(),
                ["text"] = e.Text
            }).ToList()
        };
    }

    private async Task<Dictionary<string, string>?> HandleTextCommand(string userId, string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments) || string.IsNullOrWhiteSpace(userId))
        {
            return new() { ["message"] = "Invalid arguments." };
        }

        var extractedArgs = ExtractArguments(arguments);
        var docId = extractedArgs?.GetValueOrDefault("doc_id");
        if (string.IsNullOrWhiteSpace(docId))
        {
            return new() { ["message"] = "Invalid arguments." };
        }
        var (access, doc) = await storageManager.Files.GetDocumentAsync(userId, docId, true);

        if (access is not (FileAccessResult.FullAccess or FileAccessResult.ReadOnly))
        {
            return new()
            {
                ["doc_id"] = docId,
                ["message"] = "Document not found or user does not have permission."
            };
        }
        // Limit text to N characters
        var segment = 0;
        var segmentStr = extractedArgs?.GetValueOrDefault("segment");
        if (!string.IsNullOrWhiteSpace(segmentStr) && int.TryParse(segmentStr, out var segmentInt) && segmentInt >= 0)
        {
            segment = segmentInt;
        }

        var charLimit = assistantSettings.Value.TextSegmentLength;
        var originalLength = doc?.Text?.Length ?? 0;
        var startIndex = segment * charLimit;
        var endIndex = startIndex + charLimit;
        if (startIndex >= originalLength)
        {
            return new()
            {
                ["doc_id"] = doc?.Id ?? docId,
                ["segment"] = segment.ToString(),
                ["message"] = "Segment out of range."
            };
        }
        if (endIndex > originalLength)
        {
            endIndex = originalLength;
        }
        var docText = doc?.Text?[startIndex..endIndex] ?? string.Empty;

        return new()
        {
            ["doc_id"] = doc?.Id ?? docId,
            ["text"] = docText,
            ["segment"] = segment.ToString(),
            ["segment_length"] = docText.Length.ToString(),
            ["total_length"] = originalLength.ToString()
        };
    }

    private async Task<Dictionary<string, string>?> HandleMetadataCommand(string userId, string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments) || string.IsNullOrWhiteSpace(userId))
        {
            return new() { ["message"] = "Invalid arguments." };
        }

        var docId = TryToGetDocIdFromArg(arguments);
        if (string.IsNullOrWhiteSpace(docId))
        {
            return new() { ["message"] = "Invalid arguments." };
        }
        var (access, doc) = await storageManager.Files.GetDocumentAsync(userId, docId, false);

        if (access is not (FileAccessResult.FullAccess or FileAccessResult.ReadOnly) || doc is null)
        {
            return new()
            {
                ["doc_id"] = docId,
                ["message"] = "Document not found or user does not have permission."
            };
        }


        var serialized = JsonSerializer.Serialize(doc);
        var deserialized = JsonSerializer.Deserialize<ElasticFileInfo>(serialized);

        if (deserialized is null)
        {
            return new()
            {
                ["doc_id"] = docId,
                ["message"] = "Document metadata could not be read."
            };
        }
        deserialized.Hash = null;
        deserialized.Name = deserialized.GetFileName();

        // The public flag is an implementation detail the user manages through
        // the share dialog; what's useful to the assistant is who has access,
        // reported as shared_with below. Drop the flag rather than faking it.
        var metadataNode = JsonSerializer.SerializeToNode(deserialized)?.AsObject();
        metadataNode?.Remove(nameof(ElasticObject.IsPublic));
        var metadata = metadataNode?.ToJsonString()
            ?? JsonSerializer.Serialize(deserialized);
        var result = new Dictionary<string, string>
        {
            ["doc_id"] = doc.Id,
            ["metadata"] = metadata
        };

        var grantees = await shareService.GetGrantsAsync(doc.Id);
        if (grantees.Count > 0)
        {
            result["shared_with"] = string.Join(
                ", ",
                grantees.Select(g => g.GranteeEmail));
        }
        else
        {
            result["shared_with"] = "not shared with anyone";
        }

        return result;
    }

    private async Task<Dictionary<string, string>?> HandleProcessCommand(string userId, string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments) || string.IsNullOrWhiteSpace(userId))
        {
            return new() { ["message"] = "Invalid arguments." };
        }

        var docId = TryToGetDocIdFromArg(arguments);
        if (docId is null)
        {
            return new() { ["message"] = "Invalid arguments." };
        }
        var (access, doc) = await storageManager.Files.GetDocumentAsync(userId, docId, false);

        if (access != FileAccessResult.FullAccess || doc is null)
        {
            return new()
            {
                ["doc_id"] = docId,
                ["message"] = "Document not found or user does not have permission."
            };
        }

        if (extractionQueue.CurrentFileId == doc.Id)
        {
            return new()
            {
                ["doc_id"] = doc.Id,
                ["status"] = "processing",
                ["message"] = "Document is already being processed."
            };
        }

        var queued = extractionQueue.Snapshot()
            .Select((m, index) => (m.Content, index))
            .FirstOrDefault(x => x.Content == doc.Id);
        if (queued.Content is not null)
        {
            return new()
            {
                ["doc_id"] = doc.Id,
                ["status"] = "waiting",
                ["position"] = (queued.index + 1).ToString(),
                ["message"] = $"Document is already waiting in the queue at position {queued.index + 1}."
            };
        }

        extractionQueue.AddFileToQueue(doc.Id, priority: true);
        var position = extractionQueue.Snapshot()
            .Select((m, index) => (m.Content, index))
            .FirstOrDefault(x => x.Content == doc.Id);
        return new()
        {
            ["doc_id"] = doc.Id,
            ["status"] = "waiting",
            ["position"] = position.Content is null ? "unknown" : (position.index + 1).ToString(),
            ["message"] = "Document queued for reprocessing at the front of the queue. Could take several minutes; use queue_status to check on it. No completion notification will be sent."
        };
    }

    private async Task<Dictionary<string, object>> HandleQueueStatusCommand(string userId, string arguments)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return new() { ["message"] = "Invalid arguments." };
        }

        var snapshot = await queueStatus.GetSnapshotAsync();

        Dictionary<string, object> Describe(QueueEntry entry)
        {
            var described = new Dictionary<string, object> { ["doc_id"] = entry.FileId };
            if (entry.OwnerUserId == userId && entry.FileName is not null)
            {
                described["filename"] = entry.FileName;
            }
            if (entry.MimeType is not null)
            {
                described["mime_type"] = entry.MimeType;
            }
            return described;
        }

        var result = new Dictionary<string, object>
        {
            ["currently_processing"] = snapshot.CurrentlyProcessing is null
                ? null!
                : Describe(snapshot.CurrentlyProcessing),
            ["waiting_count"] = snapshot.Waiting.Count.ToString()
        };

        var docId = TryToGetDocIdFromArg(arguments ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(docId))
        {
            var (access, _) = await storageManager.Files.GetDocumentAsync(userId, docId, false);
            if (access is not (FileAccessResult.FullAccess or FileAccessResult.ReadOnly))
            {
                return new()
                {
                    ["doc_id"] = docId,
                    ["message"] = "Document not found or user does not have permission."
                };
            }
            if (snapshot.CurrentlyProcessing?.FileId == docId)
            {
                result["requested"] = new Dictionary<string, object>
                {
                    ["doc_id"] = docId,
                    ["status"] = "processing"
                };
            }
            else
            {
                var waitingMatch = snapshot.Waiting
                    .Select((e, index) => (e, index))
                    .FirstOrDefault(x => x.e.FileId == docId);
                result["requested"] = waitingMatch.e is not null
                    ? new Dictionary<string, object>
                    {
                        ["doc_id"] = docId,
                        ["status"] = "waiting",
                        ["position"] = (waitingMatch.index + 1).ToString()
                    }
                    : new Dictionary<string, object>
                    {
                        ["doc_id"] = docId,
                        ["status"] = "not_queued"
                    };
            }
            return result;
        }

        const int maxWaiting = 25;
        result["waiting"] = snapshot.Waiting.Take(maxWaiting).Select(Describe).ToList();
        if (snapshot.Waiting.Count > maxWaiting)
        {
            result["waiting_truncated"] = "true";
        }
        return result;
    }

    private async Task<Dictionary<string, object>> HandleListFolderCommand(string userId, string arguments)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return new() { ["message"] = "Invalid arguments." };
        }

        string? folderId = null;
        var args = ExtractArguments(arguments ?? "{}");
        if (args?.TryGetValue("folder_id", out var folderArg) == true && folderArg is string value)
        {
            folderId = value;
        }

        if (!string.IsNullOrWhiteSpace(folderId))
        {
            var (access, _) = await storageManager.Folders.GetFolderAsync(userId, folderId);
            if (access is not (FileAccessResult.FullAccess or FileAccessResult.ReadOnly))
            {
                return new()
                {
                    ["folder_id"] = folderId,
                    ["message"] = "Folder not found or user does not have permission."
                };
            }
        }

        var (folders, files) = await storageManager.GetFolderContentsAsync(userId, folderId, onlyOwned: true);
        var entries = folders
            .Select(f => new Dictionary<string, object> { ["id"] = f.Id, ["name"] = f.Name, ["type"] = "folder" })
            .Concat(files.Select(f => new Dictionary<string, object> { ["id"] = f.Id, ["name"] = f.GetFileName() ?? f.Name, ["type"] = "file" }))
            .ToList();

        return new()
        {
            ["folder_id"] = folderId ?? string.Empty,
            ["entries"] = entries
        };
    }

    private string? TryToGetDocIdFromArg(string arg)
    {
        var args = ExtractArguments(arg);

        if (args?.TryGetValue("doc_id", out var obj) == true
            && obj is string docId)
        {
            return docId;
        }

        return null;
    }

    private Dictionary<string, string>? ExtractArguments(string arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return null;
        }

        // In theory the arguments should be json like {"doc_id": "1234" }
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(arg);
        }
        catch (Exception)
        {
            // Couldn't deserialize so we could try regex or something but for now just log it
            logger.LogError("Could not deserialize arguments '{Arguments}'", arg);
        }
        return null;
    }
}