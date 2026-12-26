using System.IO;
using YouTubeShortsUploader.Models;

namespace YouTubeShortsUploader.Services;

public static class VideoScanner
{
    public static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mkv", ".webm", ".avi", ".m4v", ".wmv"
    };

    public static List<VideoItem> ScanFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return [];

        var files = Directory.EnumerateFiles(folderPath, "*.*", SearchOption.TopDirectoryOnly)
            .Where(path => SupportedExtensions.Contains(Path.GetExtension(path)))
            .OrderBy(path => Path.GetFileName(path), NaturalStringComparer.Instance)
            .ToList();

        var result = new List<VideoItem>(files.Count);
        for (var i = 0; i < files.Count; i++)
        {
            var info = new FileInfo(files[i]);
            result.Add(new VideoItem
            {
                Index = i + 1,
                FullPath = info.FullName,
                FileName = info.Name,
                FileSizeBytes = info.Exists ? info.Length : 0
            });
        }

        return result;
    }

    public static string GetMimeType(string filePath)
    {
        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".mp4" or ".m4v" => "video/mp4",
            ".mov" => "video/quicktime",
            ".mkv" => "video/x-matroska",
            ".webm" => "video/webm",
            ".avi" => "video/x-msvideo",
            ".wmv" => "video/x-ms-wmv",
            _ => "application/octet-stream"
        };
    }

    public sealed class NaturalStringComparer : IComparer<string>
    {
        public static readonly NaturalStringComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            int ix = 0, iy = 0;
            while (ix < x.Length && iy < y.Length)
            {
                if (char.IsDigit(x[ix]) && char.IsDigit(y[iy]))
                {
                    int startX = ix;
                    while (ix < x.Length && char.IsDigit(x[ix])) ix++;
                    int startY = iy;
                    while (iy < y.Length && char.IsDigit(y[iy])) iy++;

                    var numX = x.AsSpan(startX, ix - startX).TrimStart('0');
                    var numY = y.AsSpan(startY, iy - startY).TrimStart('0');

                    if (numX.Length != numY.Length)
                        return numX.Length.CompareTo(numY.Length);

                    int digitCmp = numX.SequenceCompareTo(numY);
                    if (digitCmp != 0)
                        return digitCmp;

                    // Tie-break by original digit length (e.g. "01" vs "1")
                    int rawLenCmp = (ix - startX).CompareTo(iy - startY);
                    if (rawLenCmp != 0)
                        return rawLenCmp;
                }
                else
                {
                    int charCmp = char.ToUpperInvariant(x[ix]).CompareTo(char.ToUpperInvariant(y[iy]));
                    if (charCmp != 0)
                        return charCmp;
                    ix++;
                    iy++;
                }
            }

            return (x.Length - ix).CompareTo(y.Length - iy);
        }
    }
}
