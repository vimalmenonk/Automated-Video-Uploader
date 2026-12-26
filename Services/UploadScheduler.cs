using System.Diagnostics;
using YouTubeShortsUploader.Models;

namespace YouTubeShortsUploader.Services;

public sealed class UploadSchedulerCallbacks
{
    public required Action<string> Log { get; init; }
    public required Action<string> StatusChanged { get; init; }
    public required Action<double> UploadProgressChanged { get; init; }
    public required Action<int> FolderUploadedCountChanged { get; init; }
    public required Action<int, int> SessionCountsChanged { get; init; }
    public required Action<TimeSpan, TimeSpan?> TimersChanged { get; init; }
    public Action<int, int, int>? WaitCountdownChanged { get; init; }
}

public sealed class UploadScheduler
{
    private readonly YouTubeService _youTube;
    private readonly Random _rng = new();

    public UploadScheduler(YouTubeService youTube)
    {
        _youTube = youTube;
    }

    public async Task<SessionSummary> RunAsync(
        AppSettings settings,
        IReadOnlyList<VideoItem> videos,
        OAuthClientConfig? oauthConfig,
        UploadSchedulerCallbacks callbacks,
        CancellationToken ct)
    {
        var startingCount = Math.Clamp(settings.AlreadyUploadedCount, 0, videos.Count);
        var currentIndex = startingCount;
        var lastSuccessfulCount = startingCount;
        var uploadedThisSession = 0;
        var failedThisSession = 0;
        var stopReason = "All videos uploaded";

        var stopwatch = Stopwatch.StartNew();
        var hasTimeLimit = settings.TimeLimitMinutes > 0;
        var timeLimit = TimeSpan.FromMinutes(Math.Max(0, settings.TimeLimitMinutes));
        var deadline = DateTimeOffset.UtcNow + timeLimit;

        var modeTag = settings.DryRun ? "[DRY RUN] " : string.Empty;
        callbacks.Log($"{modeTag}Starting upload session: {videos.Count - currentIndex} remaining video(s), limit {(hasTimeLimit ? $"{settings.TimeLimitMinutes} min" : "none")}, interval ~{settings.IntervalSeconds}s (±{settings.JitterSeconds}s).");

        var progress = new Progress<double>(pct => callbacks.UploadProgressChanged(pct));

        try
        {
            while (currentIndex < videos.Count)
            {
                ct.ThrowIfCancellationRequested();

                var remainingTime = hasTimeLimit ? deadline - DateTimeOffset.UtcNow : (TimeSpan?)null;
                if (remainingTime.HasValue && remainingTime.Value <= TimeSpan.Zero)
                {
                    stopReason = $"Time limit reached ({settings.TimeLimitMinutes} min)";
                    break;
                }

                var video = videos[currentIndex];
                var videoNumber = currentIndex + 1;
                var title = TemplateFormatter.FormatTitle(settings.TitleTemplate, videoNumber, settings.PostAsShorts);
                var description = TemplateFormatter.FormatDescription(settings.DescriptionTemplate, videoNumber, settings.PostAsShorts);
                var tags = TemplateFormatter.ParseTags(settings.Tags, settings.PostAsShorts);

                callbacks.UploadProgressChanged(0);
                callbacks.StatusChanged($"{modeTag}Uploading #{videoNumber}: {video.FileName}");
                callbacks.Log($"{modeTag}Uploading {video.FileName} ({video.FormattedSize}) → \"{title}\"");

                try
                {
                    if (settings.DryRun)
                    {
                        for (int step = 10; step <= 100; step += 15)
                        {
                            ct.ThrowIfCancellationRequested();
                            await Task.Delay(250, ct);
                            callbacks.UploadProgressChanged(Math.Min(100, step));
                            UpdateTimers(stopwatch.Elapsed, hasTimeLimit ? deadline - DateTimeOffset.UtcNow : null, callbacks);
                        }

                        callbacks.Log($"{modeTag}Simulated upload complete for #{videoNumber}: \"{title}\"");
                    }
                    else
                    {
                        if (oauthConfig is null)
                            throw new InvalidOperationException("OAuth client configuration is missing.");

                        var videoId = await _youTube.UploadVideoAsync(
                            oauthConfig,
                            video.FullPath,
                            title,
                            description,
                            tags,
                            settings.CategoryId,
                            settings.PrivacyStatus,
                            settings.MadeForKids,
                            progress,
                            ct);

                        var shortUrl = string.IsNullOrEmpty(videoId) ? "(no id returned)" : $"https://youtube.com/shorts/{videoId}";
                        callbacks.Log($"Uploaded #{videoNumber} successfully! {shortUrl}");
                    }

                    currentIndex++;
                    uploadedThisSession++;
                    if (failedThisSession == 0)
                    {
                        lastSuccessfulCount = currentIndex;
                        callbacks.FolderUploadedCountChanged(lastSuccessfulCount);
                    }
                    else
                    {
                        callbacks.Log($"Note: Video #{videoNumber} uploaded, but an earlier video failed — folder count held at {lastSuccessfulCount} so you can review it.");
                    }
                    callbacks.SessionCountsChanged(uploadedThisSession, failedThisSession);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (YouTubeApiException ex)
                {
                    failedThisSession++;
                    callbacks.SessionCountsChanged(uploadedThisSession, failedThisSession);
                    callbacks.Log($"ERROR on {video.FileName}: {ex.Message}");

                    if (ex.IsFatalForSession)
                    {
                        stopReason = ex.ErrorReason == "quotaExceeded"
                            ? "YouTube daily API quota exceeded"
                            : $"Stopped due to YouTube API error ({ex.ErrorReason})";
                        break;
                    }

                    currentIndex++;
                }
                catch (Exception ex)
                {
                    failedThisSession++;
                    callbacks.SessionCountsChanged(uploadedThisSession, failedThisSession);
                    callbacks.Log($"ERROR on {video.FileName}: {ex.Message}");
                    currentIndex++;
                }

                // Check if more videos remain before waiting
                if (currentIndex >= videos.Count)
                {
                    stopReason = failedThisSession == 0
                        ? "All videos in folder uploaded"
                        : "Reached end of folder (some videos failed)";
                    break;
                }

                // Compute natural human-paced wait interval
                var baseSec = Math.Max(5, settings.IntervalSeconds);
                var jitter = Math.Max(0, settings.JitterSeconds);
                var delta = jitter > 0 ? _rng.Next(-jitter, jitter + 1) : 0;
                var waitSeconds = Math.Max(5, baseSec + delta);
                var nextUploadAt = DateTimeOffset.UtcNow.AddSeconds(waitSeconds);

                if (hasTimeLimit && nextUploadAt >= deadline)
                {
                    stopReason = $"Time limit reached ({settings.TimeLimitMinutes} min)";
                    break;
                }

                callbacks.Log($"{modeTag}Waiting {waitSeconds}s before next upload...");
                var lastLoggedSecond = -1;

                while (DateTimeOffset.UtcNow < nextUploadAt)
                {
                    ct.ThrowIfCancellationRequested();

                    var timeLeft = hasTimeLimit ? deadline - DateTimeOffset.UtcNow : (TimeSpan?)null;
                    if (timeLeft.HasValue && timeLeft.Value <= TimeSpan.Zero)
                    {
                        stopReason = $"Time limit reached ({settings.TimeLimitMinutes} min)";
                        callbacks.WaitCountdownChanged?.Invoke(0, waitSeconds, currentIndex + 1);
                        goto Finished;
                    }

                    var waitLeft = nextUploadAt - DateTimeOffset.UtcNow;
                    var displayWait = Math.Max(0, (int)Math.Ceiling(waitLeft.TotalSeconds));
                    callbacks.StatusChanged($"{modeTag}Next upload in {displayWait}s (video #{currentIndex + 1})");
                    if (displayWait != lastLoggedSecond)
                    {
                        lastLoggedSecond = displayWait;
                        callbacks.WaitCountdownChanged?.Invoke(displayWait, waitSeconds, currentIndex + 1);
                    }
                    UpdateTimers(stopwatch.Elapsed, timeLeft, callbacks);

                    await Task.Delay(Math.Min(250, Math.Max(50, (int)waitLeft.TotalMilliseconds)), ct);
                }

                callbacks.WaitCountdownChanged?.Invoke(0, waitSeconds, currentIndex + 1);
            }
        }
        catch (OperationCanceledException)
        {
            stopReason = "Stopped by user";
            callbacks.Log($"{modeTag}Session stopped by user.");
        }

    Finished:
        stopwatch.Stop();
        callbacks.UploadProgressChanged(0);
        callbacks.StatusChanged($"Idle — {stopReason}");

        return new SessionSummary
        {
            UploadedCount = uploadedThisSession,
            FailedCount = failedThisSession,
            StartingFolderCount = startingCount,
            EndingFolderCount = lastSuccessfulCount,
            TotalFilesInFolder = videos.Count,
            Elapsed = stopwatch.Elapsed,
            StopReason = stopReason,
            WasDryRun = settings.DryRun
        };
    }

    private static void UpdateTimers(TimeSpan elapsed, TimeSpan? remaining, UploadSchedulerCallbacks callbacks)
    {
        callbacks.TimersChanged(elapsed, remaining.HasValue && remaining.Value < TimeSpan.Zero ? TimeSpan.Zero : remaining);
    }
}
