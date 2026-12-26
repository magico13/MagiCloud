using System;
using System.Collections.Generic;
using System.Linq;

namespace MagiCloud.Services.ChatServices;

/// <summary>
/// Finds excerpts of a document's extracted text around occurrences of
/// search terms. Pure string work over already-loaded text: FTS5
/// snippet()/highlight() would re-tokenize up to 1MB per match.
/// </summary>
public static class SearchExcerpts
{
    public sealed record Excerpt(int Start, int Segment, string Text);

    public static List<Excerpt> Find(
        string? text,
        IEnumerable<string> terms,
        int maxResults = 5,
        int contextChars = 250,
        int segmentLength = 100_000)
    {
        var excerpts = new List<Excerpt>();
        if (string.IsNullOrEmpty(text) || terms is null)
        {
            return excerpts;
        }

        var candidates = new List<int>();
        foreach (var term in terms.Where(t => !string.IsNullOrWhiteSpace(t)))
        {
            for (var index = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                 index >= 0;
                 index = text.IndexOf(term, index + term.Length, StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(index);
            }
        }

        candidates.Sort();
        var lastEnd = -1;
        foreach (var matchIndex in candidates)
        {
            var start = Math.Max(0, matchIndex - contextChars);
            if (start < lastEnd)
            {
                continue; // Excerpt overlaps the previous one; skip
            }
            var end = Math.Min(text.Length, matchIndex + contextChars);
            excerpts.Add(new Excerpt(start, segmentLength > 0 ? start / segmentLength : 0, text[start..end]));
            lastEnd = end;
            if (excerpts.Count >= maxResults)
            {
                break;
            }
        }
        return excerpts;
    }
}
