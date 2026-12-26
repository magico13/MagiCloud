using System;
using System.Collections.Generic;

namespace MagiCloud.Storage;

/// <summary>
/// Translates free-text search input into an FTS5 MATCH expression.
/// Bare words become OR-joined quoted phrases (so "foo bar" matches either),
/// double-quoted segments become exact phrases, and a leading '-' excludes
/// a term. Returns null when nothing searchable remains.
/// </summary>
public static class FtsQueryBuilder
{
    public static string? Build(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        var positive = new List<string>();
        var negative = new List<string>();

        var i = 0;
        while (i < query.Length)
        {
            while (i < query.Length && char.IsWhiteSpace(query[i]))
            {
                i++;
            }
            if (i >= query.Length)
            {
                break;
            }

            var negated = false;
            if (query[i] is '-' or '+')
            {
                negated = query[i] == '-';
                i++;
                while (i < query.Length && char.IsWhiteSpace(query[i]))
                {
                    i++;
                }
            }

            string term;
            if (i < query.Length && query[i] == '"')
            {
                var end = query.IndexOf('"', i + 1);
                if (end < 0)
                {
                    term = query[(i + 1)..];
                    i = query.Length;
                }
                else
                {
                    term = query[(i + 1)..end];
                    i = end + 1;
                }
            }
            else
            {
                var start = i;
                while (i < query.Length && !char.IsWhiteSpace(query[i]))
                {
                    i++;
                }
                term = query[start..i];
            }

            if (string.IsNullOrWhiteSpace(term))
            {
                continue;
            }
            (negated ? negative : positive).Add(Quote(term));
        }

        if (positive.Count == 0)
        {
            return null;
        }

        var expression = string.Join(" OR ", positive);
        if (negative.Count > 0)
        {
            expression += " NOT (" + string.Join(" OR ", negative) + ")";
        }
        return expression;
    }

    private static string Quote(string term)
    {
        // FTS5 phrase quoting: wrap in double quotes and escape inner quotes.
        return "\"" + term.Replace("\"", "\"\"") + "\"";
    }
}