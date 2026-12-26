namespace YouTubeShortsUploader.Models;

public sealed class VideoItem
{
    public int Index { get; init; }
    public string FullPath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public long FileSizeBytes { get; init; }

    public string FormattedSize
    {
        get
        {
            if (FileSizeBytes >= 1024L * 1024 * 1024)
                return $"{FileSizeBytes / (1024.0 * 1024 * 1024):F2} GB";
            if (FileSizeBytes >= 1024L * 1024)
                return $"{FileSizeBytes / (1024.0 * 1024):F1} MB";
            if (FileSizeBytes >= 1024L)
                return $"{FileSizeBytes / 1024.0:F0} KB";
            return $"{FileSizeBytes} B";
        }
    }
}

public sealed class SessionSummary
{
    public int UploadedCount { get; init; }
    public int FailedCount { get; init; }
    public int StartingFolderCount { get; init; }
    public int EndingFolderCount { get; init; }
    public int TotalFilesInFolder { get; init; }
    public TimeSpan Elapsed { get; init; }
    public string StopReason { get; init; } = "Completed";
    public bool WasDryRun { get; init; }

    public string FormatMessage()
    {
        var mode = WasDryRun ? " (Dry Run - nothing posted)" : string.Empty;
        return
            $"Session complete{mode}\n\n" +
            $"Reason: {StopReason}\n" +
            $"Videos uploaded this session: {UploadedCount}\n" +
            $"Failed / skipped: {FailedCount}\n" +
            $"Folder uploaded count: {StartingFolderCount} → {EndingFolderCount} of {TotalFilesInFolder}\n" +
            $"Elapsed time: {Elapsed:hh\\:mm\\:ss}";
    }
}

public sealed class YouTubeChannelInfo
{
    public string ChannelId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string CustomUrl { get; init; } = string.Empty;
}

public sealed class ChannelUploadDetectResult
{
    public bool MatchedByTemplate { get; init; }
    public int DetectedCount { get; init; }
    public string MatchedTitle { get; init; } = string.Empty;
    public int ScannedVideos { get; init; }
    public int TotalChannelVideos { get; init; }
}

public sealed class ChannelVideoItem
{
    public string VideoId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string[] Tags { get; init; } = [];
    public string CategoryId { get; init; } = "24";
    public string DefaultLanguage { get; init; } = string.Empty;
    public string DefaultAudioLanguage { get; init; } = string.Empty;
    public int? ExtractedNumber { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
    public bool IsSelected { get; set; } = true;

    public string NumberDisplay => ExtractedNumber.HasValue ? $"#{ExtractedNumber.Value}" : "—";
    public string PublishedDisplay => PublishedAt.HasValue ? PublishedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : string.Empty;
    public string DescriptionStatus => string.IsNullOrWhiteSpace(Description) ? "(empty)" : $"{Description.Length} chars";
}

public sealed class OAuthClientConfig
{
    public string ClientId { get; init; } = string.Empty;
    public string ClientSecret { get; init; } = string.Empty;
    public string AuthUri { get; init; } = "https://accounts.google.com/o/oauth2/v2/auth";
    public string TokenUri { get; init; } = "https://oauth2.googleapis.com/token";
    public string AuthBrokerUrl { get; init; } = string.Empty;
    public string LicenseKey { get; init; } = string.Empty;
    public bool IsBrokerMode => !string.IsNullOrWhiteSpace(AuthBrokerUrl);
}

public sealed class OAuthTokenData
{
    public string AccessToken { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public string TokenType { get; set; } = "Bearer";
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public string Scope { get; set; } = string.Empty;

    public bool IsAccessTokenExpired(TimeSpan? buffer = null)
    {
        var margin = buffer ?? TimeSpan.FromMinutes(2);
        return string.IsNullOrWhiteSpace(AccessToken) || DateTimeOffset.UtcNow.Add(margin) >= ExpiresAtUtc;
    }
}
