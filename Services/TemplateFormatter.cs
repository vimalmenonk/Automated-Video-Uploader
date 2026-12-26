using System.Text.RegularExpressions;

namespace YouTubeShortsUploader.Services;

public sealed class ContentPreset
{
    public string Name { get; init; } = string.Empty;
    public string TitleTemplate { get; init; } = string.Empty;
    public string DescriptionTemplate { get; init; } = string.Empty;
    public string Tags { get; init; } = string.Empty;
    public string CategoryId { get; init; } = "24";

    public override string ToString() => Name;

    public static readonly IReadOnlyList<ContentPreset> All =
    [
        new()
        {
            Name = "Stick Animation",
            TitleTemplate = "Stick Animation #{n} #shorts",
            DescriptionTemplate = TemplateFormatter.RecommendedStickAnimationDescription,
            Tags = TemplateFormatter.RecommendedStickAnimationTags,
            CategoryId = "1"
        },
        new()
        {
            Name = "Motivational / Facts",
            TitleTemplate = "Daily Fact #{n} #shorts",
            DescriptionTemplate =
                "Episode #{n} — watch until the end! 🔥\n\n" +
                "Agree or disagree? Drop your thoughts in the comments and subscribe for daily Shorts!\n\n" +
                "👍 Like if this inspired you\n" +
                "🔔 Subscribe for a new Short every day\n\n" +
                "#shorts #motivation #facts #mindset #viral #trending",
            Tags = "shorts, motivation, daily motivation, facts, interesting facts, mindset, self improvement, viral shorts, youtube shorts, trending shorts, inspiration, life lessons, daily shorts",
            CategoryId = "27"
        },
        new()
        {
            Name = "Gaming Clips",
            TitleTemplate = "Epic Gaming Moment #{n} #shorts",
            DescriptionTemplate =
                "Gaming Clip #{n} — did you catch that play? 🎮\n\n" +
                "Rate this clip 1-10 in the comments! Subscribe for daily highlights and funny gaming moments.\n\n" +
                "👍 Like & share with your squad\n" +
                "🔔 Subscribe for more Shorts\n\n" +
                "#shorts #gaming #gamingshorts #gameplay #clips #viral",
            Tags = "shorts, gaming, gaming shorts, epic moments, gameplay, gaming clips, funny gaming, pro plays, youtube shorts, viral shorts, trending shorts, gamer",
            CategoryId = "20"
        },
        new()
        {
            Name = "Generic Shorts",
            TitleTemplate = "Short Video #{n} #shorts",
            DescriptionTemplate =
                "Watch Episode #{n}! Stay till the end... ✨\n\n" +
                "Comment your favorite part and subscribe for more daily Shorts!\n\n" +
                "👍 Like & share\n" +
                "🔔 Subscribe so you never miss the next one\n\n" +
                "#shorts #viral #trending #youtubeshorts #fyp",
            Tags = "shorts, youtube shorts, viral shorts, trending shorts, short video, daily shorts, entertainment, trending, viral",
            CategoryId = "24"
        }
    ];
}

public static class TemplateFormatter
{
    public const int MaxTitleLength = 100;
    public const int MaxDescriptionLength = 5000;
    public const int MaxTotalTagsLength = 500;

    public const string RecommendedStickAnimationDescription =
        "Watch Stick Animation #{n}! Wait for the ending... 😂\n\n" +
        "Which moment was your favorite? Drop a comment below and subscribe for more daily stickman animations & funny Shorts!\n\n" +
        "🔥 New Stick Animation Shorts every single day!\n" +
        "👍 Like & share if this made you smile\n" +
        "🔔 Subscribe so you never miss the next episode\n\n" +
        "#shorts #stickanimation #stickman #animation #funnyshorts #cartoon #viral #trending";

    public const string RecommendedStickAnimationTags =
        "shorts, stick animation, stickman, stick figure animation, stickman animation, funny animation, short animation, 2d animation, stick fight, stickman comedy, viral shorts, youtube shorts, funny shorts, animation shorts, cartoon shorts, comedy animation, trending shorts, mini animation, stick figure, daily shorts";

    public static bool HasNumberPlaceholder(string template)
    {
        if (string.IsNullOrEmpty(template)) return false;
        return template.Contains("{n}", StringComparison.OrdinalIgnoreCase)
            || template.Contains("{num}", StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatTitle(string template, int number, bool ensureShortsTag)
    {
        var raw = string.IsNullOrWhiteSpace(template)
            ? $"Stick Animation #{number}"
            : ReplacePlaceholders(template.Trim(), number);

        raw = raw.Replace("\r", " ").Replace("\n", " ").Trim();

        if (ensureShortsTag && !ContainsShortsHashtag(raw))
        {
            const string suffix = " #shorts";
            if (raw.Length + suffix.Length <= MaxTitleLength)
            {
                raw += suffix;
            }
            else
            {
                raw = raw[..(MaxTitleLength - suffix.Length)].TrimEnd() + suffix;
            }
        }

        return raw.Length > MaxTitleLength ? raw[..MaxTitleLength].TrimEnd() : raw;
    }

    public static string FormatDescription(string template, int number, bool ensureShortsTag)
    {
        var raw = string.IsNullOrWhiteSpace(template)
            ? string.Empty
            : ReplacePlaceholders(template.Trim(), number);

        if (ensureShortsTag && !ContainsShortsHashtag(raw))
        {
            raw = string.IsNullOrEmpty(raw) ? "#shorts" : $"{raw}\n\n#shorts";
        }

        return raw.Length > MaxDescriptionLength ? raw[..MaxDescriptionLength] : raw;
    }

    public static string FormatDescriptionOptionalNumber(string template, int? number, bool ensureShortsTag)
    {
        if (number.HasValue)
            return FormatDescription(template, number.Value, ensureShortsTag);

        var raw = string.IsNullOrWhiteSpace(template) ? string.Empty : template.Trim();
        raw = Regex.Replace(raw, @"\s*#?\{(?:n|num)\}", string.Empty, RegexOptions.IgnoreCase).Trim();

        if (ensureShortsTag && !ContainsShortsHashtag(raw))
        {
            raw = string.IsNullOrEmpty(raw) ? "#shorts" : $"{raw}\n\n#shorts";
        }

        return raw.Length > MaxDescriptionLength ? raw[..MaxDescriptionLength] : raw;
    }

    public static string[] ParseTags(string tagsCsv, bool ensureShortsTag)
    {
        var rawList = (tagsCsv ?? string.Empty)
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.TrimStart('#').Trim())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (ensureShortsTag && !rawList.Contains("shorts", StringComparer.OrdinalIgnoreCase))
        {
            rawList.Insert(0, "shorts");
        }

        // Enforce YouTube's 500-character total tag length limit cleanly (tags with spaces are counted with quotes by YouTube).
        var result = new List<string>(rawList.Count);
        var totalLength = 0;
        foreach (var tag in rawList)
        {
            var effectiveLen = tag.Contains(' ') ? tag.Length + 2 : tag.Length;
            var separatorLen = result.Count > 0 ? 1 : 0;
            if (totalLength + separatorLen + effectiveLen > MaxTotalTagsLength)
                break;

            result.Add(tag);
            totalLength += separatorLen + effectiveLen;
        }

        return [.. result];
    }

    public static int EstimateYouTubeTagsLength(string tagsCsv, bool ensureShortsTag)
    {
        var tags = ParseTags(tagsCsv, ensureShortsTag);
        if (tags.Length == 0) return 0;

        var total = 0;
        for (var i = 0; i < tags.Length; i++)
        {
            if (i > 0) total += 1;
            total += tags[i].Contains(' ') ? tags[i].Length + 2 : tags[i].Length;
        }
        return total;
    }

    private static string ReplacePlaceholders(string template, int number)
    {
        var numStr = number.ToString();
        return template
            .Replace("{n}", numStr, StringComparison.OrdinalIgnoreCase)
            .Replace("{num}", numStr, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsShortsHashtag(string text)
    {
        return text.Contains("#shorts", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Extracts the auto-incrementing number from an existing YouTube video title
    /// using the user's title template (supports {n} / {num}).
    /// </summary>
    public static int? TryExtractNumber(string videoTitle, string template)
    {
        if (string.IsNullOrWhiteSpace(videoTitle) || string.IsNullOrWhiteSpace(template))
            return null;

        var cleanTemplate = template.Trim();
        var cleanTitle = videoTitle.Trim();

        // 1. Primary regex: exact template with {n}/{num} replaced by digits, and optional #shorts hashtag
        var tokenPattern = @"\{(?:n|num)\}";
        if (Regex.IsMatch(cleanTemplate, tokenPattern, RegexOptions.IgnoreCase))
        {
            var parts = Regex.Split(cleanTemplate, tokenPattern, RegexOptions.IgnoreCase);
            var escapedParts = parts.Select(p =>
            {
                // Strip trailing #shorts from literal segment so titles with/without it still match
                var trimmed = Regex.Replace(p, @"\s*#shorts\s*$", string.Empty, RegexOptions.IgnoreCase);
                var escaped = Regex.Escape(trimmed);
                return Regex.Replace(escaped, @"(?:\\ )+", @"\s+");
            }).ToArray();

            // Replace placeholder between parts with capture group (first group named 'n')
            var fullPattern = "^" + escapedParts[0] + @"(?<n>\d+)" + string.Join(@"\d+", escapedParts.Skip(1)) + @"(?:\s*#shorts)?\s*$";
            var match = Regex.Match(cleanTitle, fullPattern, RegexOptions.IgnoreCase);
            if (match.Success && int.TryParse(match.Groups["n"].Value, out var exactNum) && exactNum >= 0)
                return exactNum;

            // 2. Fallback regex: prefix before {n} + digits anywhere in title (handles changed hashtags/suffixes)
            var prefix = parts[0];
            if (!string.IsNullOrWhiteSpace(prefix))
            {
                var prefixEscaped = Regex.Replace(Regex.Escape(prefix), @"(?:\\ )+", @"\s+");
                var fallbackMatch = Regex.Match(cleanTitle, "^" + prefixEscaped + @"(?<n>\d+)\b", RegexOptions.IgnoreCase);
                if (fallbackMatch.Success && int.TryParse(fallbackMatch.Groups["n"].Value, out var prefixNum) && prefixNum >= 0)
                    return prefixNum;
            }
        }

        return null;
    }
}
