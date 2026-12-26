using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using YouTubeShortsUploader.Models;

namespace YouTubeShortsUploader.Services;

public sealed class YouTubeApiException : Exception
{
    public HttpStatusCode? StatusCode { get; }
    public string? ErrorReason { get; }
    public bool IsFatalForSession =>
        ErrorReason is "quotaExceeded" or "dailyLimitExceeded" or "uploadLimitExceeded" or "youtubeSignupRequired" or "forbidden";

    public YouTubeApiException(string message, HttpStatusCode? statusCode = null, string? errorReason = null)
        : base(message)
    {
        StatusCode = statusCode;
        ErrorReason = errorReason;
    }
}

public sealed class YouTubeService
{
    private const string Scopes = "https://www.googleapis.com/auth/youtube.upload https://www.googleapis.com/auth/youtube.readonly https://www.googleapis.com/auth/youtube.force-ssl";
    private const string ChannelsEndpoint = "https://www.googleapis.com/youtube/v3/channels?part=snippet&mine=true";
    private const string ChannelUploadsEndpoint = "https://www.googleapis.com/youtube/v3/channels?part=contentDetails,statistics&mine=true";
    private const string PlaylistItemsEndpoint = "https://www.googleapis.com/youtube/v3/playlistItems?part=snippet&maxResults=50";
    private const string VideosListEndpoint = "https://www.googleapis.com/youtube/v3/videos?part=snippet";
    private const string VideosUpdateEndpoint = "https://www.googleapis.com/youtube/v3/videos?part=snippet";
    private const string UploadInitEndpoint = "https://www.googleapis.com/upload/youtube/v3/videos?uploadType=resumable&part=snippet,status";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(15)
    };

    private OAuthTokenData? _token;

    public bool IsSignedIn => _token is not null && (!string.IsNullOrWhiteSpace(_token.RefreshToken) || !_token.IsAccessTokenExpired());

    public bool CanUpdateVideos
    {
        get
        {
            if (_token is null || string.IsNullOrWhiteSpace(_token.Scope))
                return false;

            var scopes = _token.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return scopes.Contains("https://www.googleapis.com/auth/youtube.force-ssl", StringComparer.OrdinalIgnoreCase)
                || scopes.Contains("https://www.googleapis.com/auth/youtube", StringComparer.OrdinalIgnoreCase);
        }
    }

    public YouTubeService()
    {
        _token = SettingsStore.LoadToken();
    }

    public static async Task<OAuthClientConfig> LoadBrokerConfigAsync(string brokerBaseUrl, string licenseKey, CancellationToken ct)
    {
        var baseUrl = NormalizeBrokerUrl(brokerBaseUrl);
        if (string.IsNullOrEmpty(baseUrl))
            throw new InvalidOperationException("Auth server URL is empty. Enter your deployed Cloudflare Worker URL.");

        using var resp = await Http.GetAsync($"{baseUrl}/oauth/config", ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Auth server error ({(int)resp.StatusCode}): {ExtractErrorMessage(body)}");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var clientId = root.GetProperty("clientId").GetString()
            ?? throw new InvalidDataException("Auth server did not return clientId.");
        var authUri = root.TryGetProperty("authUri", out var au) && !string.IsNullOrWhiteSpace(au.GetString())
            ? au.GetString()!
            : "https://accounts.google.com/o/oauth2/v2/auth";

        return new OAuthClientConfig
        {
            ClientId = clientId,
            AuthUri = authUri,
            AuthBrokerUrl = baseUrl,
            LicenseKey = (licenseKey ?? string.Empty).Trim()
        };
    }

    public static string NormalizeBrokerUrl(string url)
    {
        return (url ?? string.Empty).Trim().TrimEnd('/');
    }

    private static string ExtractErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.String)
                    return err.GetString() ?? body;
                if (err.TryGetProperty("message", out var msg))
                    return msg.GetString() ?? body;
            }
        }
        catch
        {
            // Return raw body
        }
        return string.IsNullOrWhiteSpace(body) ? "Unknown error" : body;
    }

    public static OAuthClientConfig LoadClientConfig(string jsonFilePath)
    {
        if (string.IsNullOrWhiteSpace(jsonFilePath) || !File.Exists(jsonFilePath))
            throw new FileNotFoundException("Google OAuth client_secret JSON file not found.", jsonFilePath);

        using var doc = JsonDocument.Parse(File.ReadAllText(jsonFilePath));
        var root = doc.RootElement;

        JsonElement section;
        if (root.TryGetProperty("installed", out var installed))
            section = installed;
        else if (root.TryGetProperty("web", out var web))
            section = web;
        else
            throw new InvalidDataException("Invalid client_secret.json: expected 'installed' (Desktop app) object.");

        var clientId = section.GetProperty("client_id").GetString()
            ?? throw new InvalidDataException("Missing client_id in client_secret.json.");
        var clientSecret = section.TryGetProperty("client_secret", out var cs) ? cs.GetString() ?? string.Empty : string.Empty;
        var authUri = section.TryGetProperty("auth_uri", out var au) ? au.GetString() ?? "https://accounts.google.com/o/oauth2/v2/auth" : "https://accounts.google.com/o/oauth2/v2/auth";
        var tokenUri = section.TryGetProperty("token_uri", out var tu) ? tu.GetString() ?? "https://oauth2.googleapis.com/token" : "https://oauth2.googleapis.com/token";

        return new OAuthClientConfig
        {
            ClientId = clientId,
            ClientSecret = clientSecret,
            AuthUri = authUri,
            TokenUri = tokenUri
        };
    }

    public async Task<YouTubeChannelInfo> SignInAsync(OAuthClientConfig config, CancellationToken ct)
    {
        var port = GetUnusedLoopbackPort();
        var redirectUri = $"http://127.0.0.1:{port}/";
        var state = GenerateBase64UrlRandom(24);
        var codeVerifier = GenerateBase64UrlRandom(48);
        var codeChallenge = ComputeS256Challenge(codeVerifier);

        using var listener = new HttpListener();
        listener.Prefixes.Add(redirectUri);
        listener.Start();

        var authUrl =
            $"{config.AuthUri}" +
            $"?client_id={Uri.EscapeDataString(config.ClientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
            $"&response_type=code" +
            $"&scope={Uri.EscapeDataString(Scopes)}" +
            $"&access_type=offline" +
            $"&prompt=consent" +
            $"&state={Uri.EscapeDataString(state)}" +
            $"&code_challenge={Uri.EscapeDataString(codeChallenge)}" +
            $"&code_challenge_method=S256";

        Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));

        HttpListenerContext context;
        try
        {
            context = await listener.GetContextAsync().WaitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Timed out waiting for Google sign-in in the browser (3 minutes).");
        }

        var query = context.Request.QueryString;
        var error = query["error"];
        var returnedState = query["state"];
        var code = query["code"];

        if (!string.IsNullOrEmpty(error))
        {
            await SendBrowserResponseAsync(context, "Sign-in cancelled", $"Google returned error: {WebUtility.HtmlEncode(error)}. You can close this tab.");
            throw new InvalidOperationException($"Google sign-in failed: {error}");
        }

        if (string.IsNullOrEmpty(code) || !string.Equals(returnedState, state, StringComparison.Ordinal))
        {
            await SendBrowserResponseAsync(context, "Sign-in failed", "Invalid OAuth state or missing authorization code. Please try again.");
            throw new InvalidOperationException("OAuth state validation failed.");
        }

        await SendBrowserResponseAsync(context, "Connected!", "Your YouTube channel is now connected to YouTube Shorts Uploader. You can close this tab and return to the app.");

        var token = await ExchangeCodeForTokenAsync(config, code, redirectUri, codeVerifier, ct);
        _token = token;
        SettingsStore.SaveToken(token);

        return await GetConnectedChannelAsync(config, ct);
    }

    public void SignOut()
    {
        _token = null;
        SettingsStore.DeleteToken();
    }

    public async Task<YouTubeChannelInfo> GetConnectedChannelAsync(OAuthClientConfig config, CancellationToken ct)
    {
        var accessToken = await EnsureValidAccessTokenAsync(config, ct);
        using var req = new HttpRequestMessage(HttpMethod.Get, ChannelsEndpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var resp = await Http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
            throw ParseApiError(body, resp.StatusCode, "Failed to fetch YouTube channel info");

        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.GetArrayLength() == 0)
            throw new YouTubeApiException("No YouTube channel found for this Google account. Create a channel on YouTube first.", HttpStatusCode.NotFound, "youtubeSignupRequired");

        var item = items[0];
        var id = item.GetProperty("id").GetString() ?? string.Empty;
        var snippet = item.GetProperty("snippet");
        var title = snippet.GetProperty("title").GetString() ?? "Unknown Channel";
        var customUrl = snippet.TryGetProperty("customUrl", out var cu) ? cu.GetString() ?? string.Empty : string.Empty;

        return new YouTubeChannelInfo
        {
            ChannelId = id,
            Title = title,
            CustomUrl = customUrl
        };
    }

    /// <summary>
    /// Scans the connected channel's uploads playlist (newest first) to detect the highest
    /// uploaded video number matching the given title template. Uses minimal quota (~2 units for 50 recent videos).
    /// </summary>
    public async Task<ChannelUploadDetectResult> DetectLastUploadedCountAsync(
        OAuthClientConfig config,
        string titleTemplate,
        CancellationToken ct,
        int maxPages = 10)
    {
        var accessToken = await EnsureValidAccessTokenAsync(config, ct);

        using var chReq = new HttpRequestMessage(HttpMethod.Get, ChannelUploadsEndpoint);
        chReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var chResp = await Http.SendAsync(chReq, ct);
        var chBody = await chResp.Content.ReadAsStringAsync(ct);

        if (!chResp.IsSuccessStatusCode)
            throw ParseApiError(chBody, chResp.StatusCode, "Failed to inspect YouTube channel uploads");

        using var chDoc = JsonDocument.Parse(chBody);
        if (!chDoc.RootElement.TryGetProperty("items", out var chItems) || chItems.GetArrayLength() == 0)
            throw new YouTubeApiException("No YouTube channel found for this Google account.", HttpStatusCode.NotFound, "youtubeSignupRequired");

        var chItem = chItems[0];
        var uploadsPlaylistId = chItem
            .GetProperty("contentDetails")
            .GetProperty("relatedPlaylists")
            .GetProperty("uploads")
            .GetString() ?? string.Empty;

        var totalChannelVideos = 0;
        if (chItem.TryGetProperty("statistics", out var stats) &&
            stats.TryGetProperty("videoCount", out var vc) &&
            int.TryParse(vc.GetString(), out var parsedTotal))
        {
            totalChannelVideos = parsedTotal;
        }

        if (string.IsNullOrEmpty(uploadsPlaylistId))
        {
            return new ChannelUploadDetectResult
            {
                MatchedByTemplate = false,
                DetectedCount = 0,
                ScannedVideos = 0,
                TotalChannelVideos = totalChannelVideos
            };
        }

        var pageToken = string.Empty;
        var scanned = 0;
        var bestNumber = -1;
        var bestTitle = string.Empty;

        for (int page = 0; page < Math.Max(1, maxPages); page++)
        {
            var url = $"{PlaylistItemsEndpoint}&playlistId={Uri.EscapeDataString(uploadsPlaylistId)}";
            if (!string.IsNullOrEmpty(pageToken))
                url += $"&pageToken={Uri.EscapeDataString(pageToken)}";

            using var plReq = new HttpRequestMessage(HttpMethod.Get, url);
            plReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var plResp = await Http.SendAsync(plReq, ct);
            var plBody = await plResp.Content.ReadAsStringAsync(ct);

            if (!plResp.IsSuccessStatusCode)
                throw ParseApiError(plBody, plResp.StatusCode, "Failed to read uploaded videos list");

            using var plDoc = JsonDocument.Parse(plBody);
            if (plDoc.RootElement.TryGetProperty("items", out var items))
            {
                foreach (var item in items.EnumerateArray())
                {
                    scanned++;
                    if (!item.TryGetProperty("snippet", out var snippet))
                        continue;

                    var title = snippet.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? string.Empty : string.Empty;
                    var extracted = TemplateFormatter.TryExtractNumber(title, titleTemplate);
                    if (extracted.HasValue && extracted.Value > bestNumber)
                    {
                        bestNumber = extracted.Value;
                        bestTitle = title;
                    }
                }
            }

            // If we found at least one match on this page, stop so we only spend ~2 API units total.
            if (bestNumber >= 0)
                break;

            if (plDoc.RootElement.TryGetProperty("nextPageToken", out var nextEl) && !string.IsNullOrWhiteSpace(nextEl.GetString()))
                pageToken = nextEl.GetString()!;
            else
                break;
        }

        return new ChannelUploadDetectResult
        {
            MatchedByTemplate = bestNumber >= 0,
            DetectedCount = bestNumber >= 0 ? bestNumber : 0,
            MatchedTitle = bestTitle,
            ScannedVideos = scanned,
            TotalChannelVideos = totalChannelVideos
        };
    }

    /// <summary>
    /// Fetches uploaded videos from the connected channel (newest first) with full snippet details
    /// so descriptions and tags can be updated safely without losing titles, categories, or language metadata.
    /// </summary>
    public async Task<List<ChannelVideoItem>> FetchChannelVideosAsync(
        OAuthClientConfig config,
        string titleTemplate,
        bool onlyMatchingTemplate,
        int maxVideos,
        CancellationToken ct)
    {
        var accessToken = await EnsureValidAccessTokenAsync(config, ct);

        using var chReq = new HttpRequestMessage(HttpMethod.Get, ChannelUploadsEndpoint);
        chReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var chResp = await Http.SendAsync(chReq, ct);
        var chBody = await chResp.Content.ReadAsStringAsync(ct);

        if (!chResp.IsSuccessStatusCode)
            throw ParseApiError(chBody, chResp.StatusCode, "Failed to inspect YouTube channel uploads");

        using var chDoc = JsonDocument.Parse(chBody);
        if (!chDoc.RootElement.TryGetProperty("items", out var chItems) || chItems.GetArrayLength() == 0)
            throw new YouTubeApiException("No YouTube channel found for this Google account.", HttpStatusCode.NotFound, "youtubeSignupRequired");

        var uploadsPlaylistId = chItems[0]
            .GetProperty("contentDetails")
            .GetProperty("relatedPlaylists")
            .GetProperty("uploads")
            .GetString() ?? string.Empty;

        if (string.IsNullOrEmpty(uploadsPlaylistId))
            return [];

        var collectedIds = new List<string>();
        var pageToken = string.Empty;
        var limit = Math.Clamp(maxVideos, 1, 500);

        while (collectedIds.Count < limit)
        {
            var url = $"{PlaylistItemsEndpoint}&playlistId={Uri.EscapeDataString(uploadsPlaylistId)}";
            if (!string.IsNullOrEmpty(pageToken))
                url += $"&pageToken={Uri.EscapeDataString(pageToken)}";

            using var plReq = new HttpRequestMessage(HttpMethod.Get, url);
            plReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var plResp = await Http.SendAsync(plReq, ct);
            var plBody = await plResp.Content.ReadAsStringAsync(ct);

            if (!plResp.IsSuccessStatusCode)
                throw ParseApiError(plBody, plResp.StatusCode, "Failed to read uploaded videos list");

            using var plDoc = JsonDocument.Parse(plBody);
            if (plDoc.RootElement.TryGetProperty("items", out var items))
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (!item.TryGetProperty("snippet", out var snippet))
                        continue;

                    var title = snippet.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? string.Empty : string.Empty;
                    if (onlyMatchingTemplate && TemplateFormatter.TryExtractNumber(title, titleTemplate) is null)
                        continue;

                    if (snippet.TryGetProperty("resourceId", out var resId) &&
                        resId.TryGetProperty("videoId", out var vidEl) &&
                        !string.IsNullOrWhiteSpace(vidEl.GetString()))
                    {
                        collectedIds.Add(vidEl.GetString()!);
                        if (collectedIds.Count >= limit)
                            break;
                    }
                }
            }

            if (collectedIds.Count >= limit)
                break;

            if (plDoc.RootElement.TryGetProperty("nextPageToken", out var nextEl) && !string.IsNullOrWhiteSpace(nextEl.GetString()))
                pageToken = nextEl.GetString()!;
            else
                break;
        }

        // Fetch full snippet metadata in batches of 50 (1 quota unit per batch)
        var results = new List<ChannelVideoItem>(collectedIds.Count);
        for (int i = 0; i < collectedIds.Count; i += 50)
        {
            var batch = collectedIds.Skip(i).Take(50);
            var idParam = string.Join(",", batch);
            var url = $"{VideosListEndpoint}&id={Uri.EscapeDataString(idParam)}";

            using var vReq = new HttpRequestMessage(HttpMethod.Get, url);
            vReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var vResp = await Http.SendAsync(vReq, ct);
            var vBody = await vResp.Content.ReadAsStringAsync(ct);

            if (!vResp.IsSuccessStatusCode)
                throw ParseApiError(vBody, vResp.StatusCode, "Failed to load video details");

            using var vDoc = JsonDocument.Parse(vBody);
            if (!vDoc.RootElement.TryGetProperty("items", out var vItems))
                continue;

            foreach (var vItem in vItems.EnumerateArray())
            {
                var vid = vItem.GetProperty("id").GetString() ?? string.Empty;
                if (!vItem.TryGetProperty("snippet", out var sn))
                    continue;

                var title = sn.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? string.Empty : string.Empty;
                var description = sn.TryGetProperty("description", out var dEl) ? dEl.GetString() ?? string.Empty : string.Empty;
                var categoryId = sn.TryGetProperty("categoryId", out var cEl) ? cEl.GetString() ?? "24" : "24";
                var defaultLang = sn.TryGetProperty("defaultLanguage", out var dlEl) ? dlEl.GetString() ?? string.Empty : string.Empty;
                var defaultAudioLang = sn.TryGetProperty("defaultAudioLanguage", out var dalEl) ? dalEl.GetString() ?? string.Empty : string.Empty;

                DateTimeOffset? publishedAt = null;
                if (sn.TryGetProperty("publishedAt", out var pEl) &&
                    DateTimeOffset.TryParse(pEl.GetString(), out var parsedDate))
                {
                    publishedAt = parsedDate;
                }

                var tags = Array.Empty<string>();
                if (sn.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
                {
                    tags = tagsEl.EnumerateArray()
                        .Select(t => t.GetString() ?? string.Empty)
                        .Where(s => s.Length > 0)
                        .ToArray();
                }

                results.Add(new ChannelVideoItem
                {
                    VideoId = vid,
                    Title = title,
                    Description = description,
                    Tags = tags,
                    CategoryId = categoryId,
                    DefaultLanguage = defaultLang,
                    DefaultAudioLanguage = defaultAudioLang,
                    ExtractedNumber = TemplateFormatter.TryExtractNumber(title, titleTemplate),
                    PublishedAt = publishedAt,
                    IsSelected = true
                });
            }
        }

        return results;
    }

    /// <summary>
    /// Updates a video's description and tags while preserving its title, categoryId, and language settings.
    /// Costs 50 YouTube Data API quota units per call.
    /// </summary>
    public async Task UpdateVideoSnippetAsync(
        OAuthClientConfig config,
        ChannelVideoItem video,
        string newDescription,
        string[] newTags,
        CancellationToken ct)
    {
        var accessToken = await EnsureValidAccessTokenAsync(config, ct);

        var snippet = new Dictionary<string, object?>
        {
            ["title"] = video.Title,
            ["description"] = newDescription,
            ["tags"] = newTags,
            ["categoryId"] = string.IsNullOrWhiteSpace(video.CategoryId) ? "24" : video.CategoryId
        };

        if (!string.IsNullOrWhiteSpace(video.DefaultLanguage))
            snippet["defaultLanguage"] = video.DefaultLanguage;
        if (!string.IsNullOrWhiteSpace(video.DefaultAudioLanguage))
            snippet["defaultAudioLanguage"] = video.DefaultAudioLanguage;

        var payload = new
        {
            id = video.VideoId,
            snippet
        };

        using var req = new HttpRequestMessage(HttpMethod.Put, VideosUpdateEndpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var resp = await Http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
            throw ParseApiError(body, resp.StatusCode, $"Failed to update video {video.VideoId}");
    }

    public async Task<string> UploadVideoAsync(
        OAuthClientConfig config,
        string filePath,
        string title,
        string description,
        string[] tags,
        string categoryId,
        string privacyStatus,
        bool madeForKids,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        var accessToken = await EnsureValidAccessTokenAsync(config, ct);
        var fileInfo = new FileInfo(filePath);
        if (!fileInfo.Exists)
            throw new FileNotFoundException("Video file not found.", filePath);

        var mimeType = VideoScanner.GetMimeType(filePath);

        var metadata = new
        {
            snippet = new
            {
                title,
                description,
                tags,
                categoryId
            },
            status = new
            {
                privacyStatus = privacyStatus.ToLowerInvariant(),
                selfDeclaredMadeForKids = madeForKids
            }
        };

        var metadataJson = JsonSerializer.Serialize(metadata);
        using var initReq = new HttpRequestMessage(HttpMethod.Post, UploadInitEndpoint);
        initReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        initReq.Headers.Add("X-Upload-Content-Length", fileInfo.Length.ToString());
        initReq.Headers.Add("X-Upload-Content-Type", mimeType);
        initReq.Content = new StringContent(metadataJson, Encoding.UTF8, "application/json");

        using var initResp = await Http.SendAsync(initReq, ct);
        var initBody = await initResp.Content.ReadAsStringAsync(ct);

        if (!initResp.IsSuccessStatusCode)
            throw ParseApiError(initBody, initResp.StatusCode, "Failed to initiate video upload");

        var uploadUri = initResp.Headers.Location
            ?? throw new YouTubeApiException("YouTube did not return a resumable upload URL.");

        // Upload file bytes via streaming with live progress updates
        await using var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 64, useAsync: true);
        using var uploadReq = new HttpRequestMessage(HttpMethod.Put, uploadUri);
        uploadReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        uploadReq.Content = new ProgressStreamContent(fileStream, fileInfo.Length, mimeType, progress, ct);

        using var uploadResp = await Http.SendAsync(uploadReq, HttpCompletionOption.ResponseContentRead, ct);
        var uploadBody = await uploadResp.Content.ReadAsStringAsync(ct);

        if (!uploadResp.IsSuccessStatusCode)
            throw ParseApiError(uploadBody, uploadResp.StatusCode, "Video upload failed");

        progress?.Report(100);

        using var doc = JsonDocument.Parse(uploadBody);
        return doc.RootElement.TryGetProperty("id", out var idEl)
            ? idEl.GetString() ?? string.Empty
            : string.Empty;
    }

    private async Task<string> EnsureValidAccessTokenAsync(OAuthClientConfig config, CancellationToken ct)
    {
        if (_token is null)
            throw new InvalidOperationException("Not connected to a YouTube channel. Please click 'Connect YouTube Channel' first.");

        if (!_token.IsAccessTokenExpired())
            return _token.AccessToken;

        if (string.IsNullOrWhiteSpace(_token.RefreshToken))
            throw new InvalidOperationException("Your YouTube session expired. Please reconnect your channel.");

        if (config.IsBrokerMode)
        {
            var payload = new
            {
                refreshToken = _token.RefreshToken,
                licenseKey = config.LicenseKey
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{NormalizeBrokerUrl(config.AuthBrokerUrl)}/oauth/refresh");
            req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var bResp = await Http.SendAsync(req, ct);
            var bBody = await bResp.Content.ReadAsStringAsync(ct);
            if (!bResp.IsSuccessStatusCode)
                throw new YouTubeApiException($"Failed to refresh session via auth server: {ExtractErrorMessage(bBody)}", bResp.StatusCode, "invalid_grant");

            var bRefreshed = ParseTokenResponse(bBody, _token.RefreshToken);
            _token = bRefreshed;
            SettingsStore.SaveToken(bRefreshed);
            return bRefreshed.AccessToken;
        }

        var form = new Dictionary<string, string>
        {
            ["client_id"] = config.ClientId,
            ["refresh_token"] = _token.RefreshToken,
            ["grant_type"] = "refresh_token"
        };
        if (!string.IsNullOrEmpty(config.ClientSecret))
            form["client_secret"] = config.ClientSecret;

        using var resp = await Http.PostAsync(config.TokenUri, new FormUrlEncodedContent(form), ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new YouTubeApiException($"Failed to refresh Google access token. Please reconnect your channel. ({body})", resp.StatusCode, "invalid_grant");

        var refreshed = ParseTokenResponse(body, _token.RefreshToken);
        _token = refreshed;
        SettingsStore.SaveToken(refreshed);
        return refreshed.AccessToken;
    }

    private static async Task<OAuthTokenData> ExchangeCodeForTokenAsync(
        OAuthClientConfig config,
        string code,
        string redirectUri,
        string codeVerifier,
        CancellationToken ct)
    {
        if (config.IsBrokerMode)
        {
            var payload = new
            {
                code,
                redirectUri,
                codeVerifier,
                licenseKey = config.LicenseKey
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{NormalizeBrokerUrl(config.AuthBrokerUrl)}/oauth/exchange");
            req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var bResp = await Http.SendAsync(req, ct);
            var bBody = await bResp.Content.ReadAsStringAsync(ct);
            if (!bResp.IsSuccessStatusCode)
                throw new InvalidOperationException($"Auth server sign-in failed ({(int)bResp.StatusCode}): {ExtractErrorMessage(bBody)}");

            return ParseTokenResponse(bBody, string.Empty);
        }

        var form = new Dictionary<string, string>
        {
            ["code"] = code,
            ["client_id"] = config.ClientId,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = codeVerifier,
            ["grant_type"] = "authorization_code"
        };
        if (!string.IsNullOrEmpty(config.ClientSecret))
            form["client_secret"] = config.ClientSecret;

        using var resp = await Http.PostAsync(config.TokenUri, new FormUrlEncodedContent(form), ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Token exchange failed ({(int)resp.StatusCode}): {body}");

        return ParseTokenResponse(body, string.Empty);
    }

    private static OAuthTokenData ParseTokenResponse(string json, string fallbackRefreshToken)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var accessToken = root.GetProperty("access_token").GetString() ?? string.Empty;
        var refreshToken = root.TryGetProperty("refresh_token", out var rt) && !string.IsNullOrWhiteSpace(rt.GetString())
            ? rt.GetString()!
            : fallbackRefreshToken;
        var expiresIn = root.TryGetProperty("expires_in", out var ei) ? ei.GetInt32() : 3600;
        var scope = root.TryGetProperty("scope", out var sc) ? sc.GetString() ?? string.Empty : string.Empty;

        return new OAuthTokenData
        {
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(expiresIn),
            Scope = scope
        };
    }

    private static YouTubeApiException ParseApiError(string body, HttpStatusCode statusCode, string prefix)
    {
        string? reason = null;
        string? message = null;

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.TryGetProperty("message", out var msg))
                    message = msg.GetString();

                if (err.TryGetProperty("errors", out var errs) && errs.GetArrayLength() > 0)
                {
                    var first = errs[0];
                    if (first.TryGetProperty("reason", out var r))
                        reason = r.GetString();
                }
            }
        }
        catch
        {
            // Keep raw body fallback
        }

        var friendly = reason switch
        {
            "quotaExceeded" => "YouTube API daily quota exceeded. Default Google quota allows ~6 video uploads/day (1,600 units each). You can request a quota increase in Google Cloud Console or wait until midnight Pacific Time.",
            "uploadLimitExceeded" => "This YouTube channel has reached its daily upload limit. Try again later.",
            "dailyLimitExceeded" => "Daily API limit exceeded. Try again tomorrow.",
            _ => message ?? (string.IsNullOrWhiteSpace(body) ? $"HTTP {(int)statusCode}" : body)
        };

        return new YouTubeApiException($"{prefix}: {friendly}", statusCode, reason);
    }

    private static int GetUnusedLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    private static string GenerateBase64UrlRandom(int byteCount)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string ComputeS256Challenge(string verifier)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        return Convert.ToBase64String(hash)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static async Task SendBrowserResponseAsync(HttpListenerContext context, string title, string message)
    {
        var html = $$"""
            <!DOCTYPE html>
            <html>
            <head>
              <meta charset="utf-8" />
              <title>{{title}}</title>
              <style>
                body { font-family: 'Segoe UI', sans-serif; background: #0f1115; color: #f3f4f6; display: flex; align-items: center; justify-content: center; height: 100vh; margin: 0; }
                .card { background: #171a21; border: 1px solid #272c38; border-radius: 12px; padding: 32px 40px; max-width: 440px; text-align: center; }
                h1 { margin: 0 0 12px; font-size: 22px; color: #ff3b5c; }
                p { margin: 0; line-height: 1.5; color: #d1d5db; }
              </style>
            </head>
            <body>
              <div class="card">
                <h1>{{title}}</h1>
                <p>{{message}}</p>
              </div>
            </body>
            </html>
            """;

        var bytes = Encoding.UTF8.GetBytes(html);
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    private sealed class ProgressStreamContent : HttpContent
    {
        private readonly Stream _stream;
        private readonly long _totalLength;
        private readonly IProgress<double>? _progress;
        private readonly CancellationToken _ct;

        public ProgressStreamContent(Stream stream, long totalLength, string contentType, IProgress<double>? progress, CancellationToken ct)
        {
            _stream = stream;
            _totalLength = totalLength;
            _progress = progress;
            _ct = ct;
            Headers.ContentType = new MediaTypeHeaderValue(contentType);
            Headers.ContentLength = totalLength;
        }

        protected override async Task SerializeToStreamAsync(Stream target, TransportContext? context)
        {
            var buffer = new byte[1024 * 64];
            long sent = 0;
            int read;
            var lastReported = -1.0;

            while ((read = await _stream.ReadAsync(buffer, _ct)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), _ct);
                sent += read;

                if (_totalLength > 0 && _progress is not null)
                {
                    var pct = Math.Min(99.0, sent * 100.0 / _totalLength);
                    if (pct - lastReported >= 1.0)
                    {
                        lastReported = pct;
                        _progress.Report(pct);
                    }
                }
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _totalLength;
            return true;
        }
    }
}
