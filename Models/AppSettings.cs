namespace YouTubeShortsUploader.Models;

public sealed class AppSettings
{
    public string FolderPath { get; set; } = string.Empty;

    /// <summary>
    /// Remembered "already uploaded" count per normalized folder path.
    /// </summary>
    public Dictionary<string, int> UploadedCountByFolder { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public int AlreadyUploadedCount { get; set; } = 0;

    public bool AutoDetectFromYouTube { get; set; } = true;

    public string TitleTemplate { get; set; } = "Stick Animation #{n} #shorts";

    public string DescriptionTemplate { get; set; } = Services.TemplateFormatter.RecommendedStickAnimationDescription;

    public string Tags { get; set; } = Services.TemplateFormatter.RecommendedStickAnimationTags;

    public string PrivacyStatus { get; set; } = "public";

    public string CategoryId { get; set; } = "24"; // Entertainment

    public bool MadeForKids { get; set; } = false;

    public bool PostAsShorts { get; set; } = true;

    public int IntervalSeconds { get; set; } = 60;

    public int JitterSeconds { get; set; } = 10;

    public int TimeLimitMinutes { get; set; } = 30;

    public bool DryRun { get; set; } = false;

    public string ClientSecretFilePath { get; set; } = string.Empty;

    /// <summary>
    /// "broker" (one-click Sign in with Google via Auth Server) or "local_json" (own client_secret.json).
    /// </summary>
    public string AuthMode { get; set; } = string.IsNullOrWhiteSpace(ProductConfig.DefaultAuthBrokerUrl) ? "local_json" : "broker";

    public string AuthBrokerUrl { get; set; } = ProductConfig.DefaultAuthBrokerUrl;

    public string LicenseKey { get; set; } = string.Empty;

    public string ConnectedChannelName { get; set; } = string.Empty;

    public string ConnectedChannelId { get; set; } = string.Empty;

    public int GetUploadedCountForFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return Math.Max(0, AlreadyUploadedCount);

        var key = NormalizeFolder(folderPath);
        if (UploadedCountByFolder.TryGetValue(key, out var count))
            return Math.Max(0, count);

        return 0;
    }

    public void SetUploadedCountForFolder(string folderPath, int count)
    {
        var clamped = Math.Max(0, count);
        AlreadyUploadedCount = clamped;
        if (!string.IsNullOrWhiteSpace(folderPath))
        {
            UploadedCountByFolder[NormalizeFolder(folderPath)] = clamped;
        }
    }

    private static string NormalizeFolder(string path)
    {
        try
        {
            return System.IO.Path.GetFullPath(path).TrimEnd('\\', '/');
        }
        catch
        {
            return path.Trim();
        }
    }
}

public sealed class CategoryOption
{
    public string Id { get; init; } = "24";
    public string Name { get; init; } = "Entertainment";

    public override string ToString() => Name;

    public static readonly IReadOnlyList<CategoryOption> All =
    [
        new() { Id = "1", Name = "Film & Animation" },
        new() { Id = "2", Name = "Autos & Vehicles" },
        new() { Id = "10", Name = "Music" },
        new() { Id = "15", Name = "Pets & Animals" },
        new() { Id = "17", Name = "Sports" },
        new() { Id = "20", Name = "Gaming" },
        new() { Id = "22", Name = "People & Blogs" },
        new() { Id = "23", Name = "Comedy" },
        new() { Id = "24", Name = "Entertainment" },
        new() { Id = "25", Name = "News & Politics" },
        new() { Id = "26", Name = "Howto & Style" },
        new() { Id = "27", Name = "Education" },
        new() { Id = "28", Name = "Science & Technology" },
    ];
}
