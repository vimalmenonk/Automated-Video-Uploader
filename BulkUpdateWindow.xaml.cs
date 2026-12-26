using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using YouTubeShortsUploader.Models;
using YouTubeShortsUploader.Services;

namespace YouTubeShortsUploader;

public partial class BulkUpdateWindow : Window
{
    private readonly YouTubeService _youTube;
    private readonly OAuthClientConfig _oauthConfig;
    private readonly string _titleTemplate;
    private readonly ObservableCollection<ChannelVideoItem> _videos = [];
    private CancellationTokenSource? _cts;
    private bool _isBusy;

    public string AppliedDescriptionTemplate => DescriptionBox.Text;
    public string AppliedTags => TagsBox.Text.Trim();
    public bool DidUsePresetOrSave { get; private set; }

    public BulkUpdateWindow(
        YouTubeService youTube,
        OAuthClientConfig oauthConfig,
        string titleTemplate,
        string initialDescriptionTemplate,
        string initialTags,
        bool ensureShorts)
    {
        InitializeComponent();
        _youTube = youTube;
        _oauthConfig = oauthConfig;
        _titleTemplate = titleTemplate;

        VideosListView.ItemsSource = _videos;
        DescriptionBox.Text = initialDescriptionTemplate;
        TagsBox.Text = initialTags;
        EnsureShortsCheck.IsChecked = ensureShorts;

        if (!_youTube.CanUpdateVideos)
            ScopeWarningBanner.Visibility = Visibility.Visible;

        UpdateCharacterCounts();
        UpdateQuotaSummary();
    }

    private void AppendLog(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => AppendLog(message));
            return;
        }

        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        LogBox.ScrollToEnd();
    }

    private void SetBusyUi(bool busy)
    {
        _isBusy = busy;
        LoadButton.IsEnabled = !busy;
        SelectAllButton.IsEnabled = !busy;
        SelectNoneButton.IsEnabled = !busy;
        OnlyMatchingCheck.IsEnabled = !busy;
        MaxVideosBox.IsEnabled = !busy;
        DescriptionBox.IsEnabled = !busy;
        TagsBox.IsEnabled = !busy;
        UpdateDescriptionCheck.IsEnabled = !busy;
        UpdateTagsCheck.IsEnabled = !busy;
        EnsureShortsCheck.IsEnabled = !busy;
        StopButton.IsEnabled = busy;
        UpdateQuotaSummary();
    }

    private void UpdateCharacterCounts()
    {
        if (DescLengthText is null || TagsLengthText is null) return;

        var descLen = DescriptionBox.Text.Length;
        DescLengthText.Text = $"{descLen} / {TemplateFormatter.MaxDescriptionLength} chars";
        DescLengthText.Foreground = descLen > TemplateFormatter.MaxDescriptionLength
            ? (Brush)FindResource("ErrorBrush")
            : (Brush)FindResource("TextMutedBrush");

        var ensureShorts = EnsureShortsCheck.IsChecked == true;
        var tagLen = TemplateFormatter.EstimateYouTubeTagsLength(TagsBox.Text, ensureShorts);
        TagsLengthText.Text = $"{tagLen} / {TemplateFormatter.MaxTotalTagsLength} chars";
        TagsLengthText.Foreground = tagLen >= TemplateFormatter.MaxTotalTagsLength
            ? (Brush)FindResource("WarningBrush")
            : (Brush)FindResource("TextMutedBrush");
    }

    private void UpdateQuotaSummary()
    {
        if (QuotaEstimateText is null || ApplyButton is null) return;

        var selectedCount = _videos.Count(v => v.IsSelected);
        var hasAction = UpdateDescriptionCheck.IsChecked == true || UpdateTagsCheck.IsChecked == true;
        var units = selectedCount * 50;

        QuotaEstimateText.Text = $"{selectedCount} selected · Est. quota: {units:N0} units (50 units per updated video)";
        ApplyButton.IsEnabled = !_isBusy && selectedCount > 0 && hasAction && _youTube.CanUpdateVideos;
    }

    private void UsePreset_Click(object sender, RoutedEventArgs e)
    {
        DescriptionBox.Text = TemplateFormatter.RecommendedStickAnimationDescription;
        TagsBox.Text = TemplateFormatter.RecommendedStickAnimationTags;
        EnsureShortsCheck.IsChecked = true;
        DidUsePresetOrSave = true;
        AppendLog("Loaded high-views Stick Animation description & tags preset.");
    }

    private void MetadataField_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateCharacterCounts();
    }

    private void SelectionOption_Changed(object sender, RoutedEventArgs e)
    {
        UpdateCharacterCounts();
        UpdateQuotaSummary();
    }

    private void RowSelection_Changed(object sender, RoutedEventArgs e)
    {
        UpdateQuotaSummary();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var v in _videos) v.IsSelected = true;
        VideosListView.Items.Refresh();
        UpdateQuotaSummary();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var v in _videos) v.IsSelected = false;
        VideosListView.Items.Refresh();
        UpdateQuotaSummary();
    }

    private async void LoadVideos_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;

        var maxVideos = int.TryParse(MaxVideosBox.Text.Trim(), out var parsed) && parsed > 0
            ? Math.Min(parsed, 500)
            : 50;
        var onlyMatching = OnlyMatchingCheck.IsChecked == true;

        _cts = new CancellationTokenSource();
        SetBusyUi(true);
        StatusText.Text = "Loading uploaded videos from YouTube...";
        AppendLog($"Fetching up to {maxVideos} video(s) from YouTube (onlyMatching={onlyMatching})...");

        try
        {
            var items = await _youTube.FetchChannelVideosAsync(_oauthConfig, _titleTemplate, onlyMatching, maxVideos, _cts.Token);
            _videos.Clear();
            foreach (var item in items)
                _videos.Add(item);

            StatusText.Text = $"Loaded {_videos.Count} video(s). Review selection and click Update.";
            AppendLog($"Loaded {_videos.Count} video(s) from channel.");
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Cancelled loading videos.";
            AppendLog("Loading cancelled.");
        }
        catch (Exception ex)
        {
            StatusText.Text = "Failed to load videos.";
            AppendLog($"ERROR loading videos: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Load Failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusyUi(false);
        }
    }

    private async void ApplyUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;

        if (!_youTube.CanUpdateVideos)
        {
            MessageBox.Show(this, "Please close this window, click 'Reconnect Channel' on the main screen, and approve edit permission first.", "Reconnect Required", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var selected = _videos.Where(v => v.IsSelected).ToList();
        if (selected.Count == 0)
            return;

        var updateDesc = UpdateDescriptionCheck.IsChecked == true;
        var updateTags = UpdateTagsCheck.IsChecked == true;
        var ensureShorts = EnsureShortsCheck.IsChecked == true;

        var confirm = MessageBox.Show(
            this,
            $"Update {selected.Count} YouTube video(s) now?\n\n" +
            $"• Update description: {(updateDesc ? "Yes" : "No")}\n" +
            $"• Update tags: {(updateTags ? "Yes" : "No")}\n" +
            $"• Estimated API quota: {selected.Count * 50:N0} units\n\n" +
            "Titles, categories, and privacy settings will be preserved.",
            "Confirm Bulk Update",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        var descTemplate = DescriptionBox.Text;
        var newTagsArray = updateTags ? TemplateFormatter.ParseTags(TagsBox.Text, ensureShorts) : [];

        _cts = new CancellationTokenSource();
        SetBusyUi(true);
        UpdateProgressBar.Value = 0;

        var updatedCount = 0;
        var failedCount = 0;
        var stopReason = "All selected videos updated";

        try
        {
            for (int i = 0; i < selected.Count; i++)
            {
                _cts.Token.ThrowIfCancellationRequested();

                var video = selected[i];
                var finalDesc = updateDesc
                    ? TemplateFormatter.FormatDescriptionOptionalNumber(descTemplate, video.ExtractedNumber, ensureShorts)
                    : video.Description;
                var finalTags = updateTags ? newTagsArray : video.Tags;

                StatusText.Text = $"Updating {i + 1}/{selected.Count}: {video.Title}";
                try
                {
                    await _youTube.UpdateVideoSnippetAsync(_oauthConfig, video, finalDesc, finalTags, _cts.Token);
                    updatedCount++;
                    AppendLog($"Updated: {video.Title} (desc={finalDesc.Length} chars, tags={finalTags.Length})");
                }
                catch (YouTubeApiException ex)
                {
                    failedCount++;
                    AppendLog($"ERROR updating \"{video.Title}\": {ex.Message}");
                    if (ex.IsFatalForSession)
                    {
                        stopReason = $"Stopped due to YouTube API error ({ex.ErrorReason})";
                        break;
                    }
                }
                catch (Exception ex)
                {
                    failedCount++;
                    AppendLog($"ERROR updating \"{video.Title}\": {ex.Message}");
                }

                UpdateProgressBar.Value = (i + 1) * 100.0 / selected.Count;

                // Small human-friendly pause between updates
                if (i + 1 < selected.Count)
                    await Task.Delay(500, _cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            stopReason = "Stopped by user";
            AppendLog("Bulk update stopped by user.");
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            SetBusyUi(false);
        }

        DidUsePresetOrSave = true;
        StatusText.Text = $"Done — {updatedCount} updated, {failedCount} failed ({stopReason})";
        MessageBox.Show(
            this,
            $"Bulk Update Complete\n\n" +
            $"Reason: {stopReason}\n" +
            $"Videos updated: {updatedCount}\n" +
            $"Failed: {failedCount}",
            "Bulk Update Summary",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null && !_cts.IsCancellationRequested)
        {
            StopButton.IsEnabled = false;
            StatusText.Text = "Stopping...";
            _cts.Cancel();
        }
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_isBusy)
        {
            var confirm = MessageBox.Show(this, "Updates are still running. Stop and close?", "Update In Progress", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _cts?.Cancel();
        }
    }
}
