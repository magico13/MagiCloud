using System;
using System.Linq;

namespace MagiCommon
{
    public static class PathAnalog
    {
        public static string Combine(string path1, string path2)
        {
            if (string.Equals(path2, ".."))
            {
                // Go up a directory, ie chop off the last part of the path
                var newPath = string.Join('/', path1.Split('/')[..^1]);
                return !string.IsNullOrWhiteSpace(newPath) ? newPath : "/";
            }
            // This might need smart "relative" pathing logic if path2 is a whole path

            return path1.TrimEnd('/') + $"/{path2}";
        }

        public static string? GetFileNameWithoutExtension(string path)
        {
            var filenameWithExtension = path.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (filenameWithExtension is null)
            {
                return null;
            }
            // Split on the last '.' to get the filename without extension
            var lastPeriodIndex = filenameWithExtension.LastIndexOf('.');
            if (lastPeriodIndex >= 0)
            {
                return filenameWithExtension[..lastPeriodIndex];
            }
            return filenameWithExtension;
        }

        public static string? GetExtension(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }
            var lastPeriodIndex = path.LastIndexOf('.');
            // No dot, or a leading-dot filename like ".gitignore", means no extension.
            if (lastPeriodIndex <= 0 || lastPeriodIndex == path.Length - 1)
            {
                return string.Empty;
            }
            return path[(lastPeriodIndex + 1)..];
        }
    }
}