using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using YouTubeShortsUploader.Models;
using YouTubeShortsUploader.Services;

namespace YouTubeShortsUploader;

public partial class MainWindow : Window
{
    private readonly YouTubeService _youTube = new();
    private readonly UploadScheduler _scheduler;
    private AppSettings _settings;
    private List<VideoItem> _videos = [];
    private CancellationTokenSource? _uploadCts;
    private bool _isLoadingUi = true;
    private bool _isRunning;
    private int _totalUploadedInAppRun;
    private int _totalFailedInAppRun;
    private bool _lastRunWasDryRun;
    private int _activeWaitLogStart = -1;
    private string _activeWaitLogPrefix = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        _scheduler = new UploadScheduler(_youTube);
        _settings = SettingsStore.LoadSettings();

        PopulateCategories();
        PopulatePresets();
        LoadSettingsIntoUi();
        _isLoadingUi = false;

        ApplyAuthModeUi();
        RefreshFolder(updateCountFromFolderHistory: false);
        UpdateTitlePreview();
        UpdateConnectionUi();
    }

    private void PopulateCategories()
    {
        CategoryCombo.ItemsSource = CategoryOption.All;
        CategoryCombo.DisplayMemberPath = nameof(CategoryOption.Name);
        CategoryCombo.SelectedValuePath = nameof(CategoryOption.Id);
    }

    private void PopulatePresets()
    {
        PresetCombo.ItemsSource = ContentPreset.All;
        PresetCombo.DisplayMemberPath = nameof(ContentPreset.Name);
        PresetCombo.SelectedIndex = 0;
    }

    private void LoadSettingsIntoUi()
    {
        if (ProductConfig.CustomerBuild)
        {
            _settings.AuthMode = "broker";
            _settings.AuthBrokerUrl = ProductConfig.DefaultAuthBrokerUrl;
        }

        var useBroker = string.Equals(_settings.AuthMode, "broker", StringComparison.OrdinalIgnoreCase);
        BrokerModeRadio.IsChecked = useBroker;
        LocalJsonModeRadio.IsChecked = !useBroker;
        AuthBrokerUrlBox.Text = string.IsNullOrWhiteSpace(_settings.AuthBrokerUrl)
            ? ProductConfig.DefaultAuthBrokerUrl
            : _settings.AuthBrokerUrl;
        LicenseKeyBox.Text = _settings.LicenseKey;

        ClientSecretPathBox.Text = _settings.ClientSecretFilePath;
        FolderPathBox.Text = _settings.FolderPath;
        AlreadyUploadedBox.Text = _settings.GetUploadedCountForFolder(_settings.FolderPath).ToString();
        AutoDetectCheck.IsChecked = _settings.AutoDetectFromYouTube;
        TitleTemplateBox.Text = _settings.TitleTemplate;
        DescriptionTemplateBox.Text = _settings.DescriptionTemplate;
        TagsBox.Text = _settings.Tags;
        PostAsShortsCheck.IsChecked = _settings.PostAsShorts;
        MadeForKidsCheck.IsChecked = _settings.MadeForKids;
        IntervalSecondsBox.Text = _settings.IntervalSeconds.ToString();
        JitterSecondsBox.Text = _settings.JitterSeconds.ToString();
        TimeLimitMinutesBox.Text = _settings.TimeLimitMinutes.ToString();
        DryRunCheck.IsChecked = _settings.DryRun;

        foreach (ComboBoxItem item in PrivacyCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), _settings.PrivacyStatus, StringComparison.OrdinalIgnoreCase))
            {
                PrivacyCombo.SelectedItem = item;
                break;
            }
        }

        CategoryCombo.SelectedValue = _settings.CategoryId;
        if (CategoryCombo.SelectedIndex < 0)
            CategoryCombo.SelectedValue = "24";

        RemainingTimerText.Text = FormatRemainingTime(_settings.TimeLimitMinutes);
    }

    private void SaveUiToSettings()
    {
        _settings.AuthMode = ProductConfig.CustomerBuild || BrokerModeRadio.IsChecked == true ? "broker" : "local_json";
        _settings.AuthBrokerUrl = ProductConfig.CustomerBuild && !string.IsNullOrWhiteSpace(ProductConfig.DefaultAuthBrokerUrl)
            ? ProductConfig.DefaultAuthBrokerUrl
            : AuthBrokerUrlBox.Text.Trim();
        _settings.LicenseKey = LicenseKeyBox.Text.Trim();
        _settings.ClientSecretFilePath = ClientSecretPathBox.Text.Trim();
        _settings.FolderPath = FolderPathBox.Text.Trim();
        var count = ParseNonNegativeInt(AlreadyUploadedBox.Text, 0);
        _settings.SetUploadedCountForFolder(_settings.FolderPath, count);
        _settings.AutoDetectFromYouTube = AutoDetectCheck.IsChecked == true;
        _settings.TitleTemplate = TitleTemplateBox.Text;
        _settings.DescriptionTemplate = DescriptionTemplateBox.Text;
        _settings.Tags = TagsBox.Text.Trim();
        _settings.PostAsShorts = PostAsShortsCheck.IsChecked == true;
        _settings.MadeForKids = MadeForKidsCheck.IsChecked == true;
        _settings.IntervalSeconds = Math.Max(5, ParseNonNegativeInt(IntervalSecondsBox.Text, 60));
        _settings.JitterSeconds = Math.Max(0, ParseNonNegativeInt(JitterSecondsBox.Text, 10));
        _settings.TimeLimitMinutes = Math.Max(0, ParseNonNegativeInt(TimeLimitMinutesBox.Text, 30));
        _settings.DryRun = DryRunCheck.IsChecked == true;

        if (PrivacyCombo.SelectedItem is ComboBoxItem privacyItem && privacyItem.Tag is string privacy)
            _settings.PrivacyStatus = privacy;

        if (CategoryCombo.SelectedValue is string catId)
            _settings.CategoryId = catId;

        SettingsStore.SaveSettings(_settings);
    }

    private void ApplyAuthModeUi()
    {
        var isCustomer = ProductConfig.CustomerBuild;
        var useBroker = isCustomer || BrokerModeRadio.IsChecked == true;

        AuthModePanel.Visibility = isCustomer ? Visibility.Collapsed : Visibility.Visible;
        SetupGuideButton.Visibility = isCustomer ? Visibility.Collapsed : Visibility.Visible;
        BrokerAuthPanel.Visibility = useBroker ? Visibility.Visible : Visibility.Collapsed;
        LocalJsonAuthPanel.Visibility = useBroker ? Visibility.Collapsed : Visibility.Visible;
        BrokerUrlRow.Visibility = isCustomer ? Visibility.Collapsed : Visibility.Visible;
        LicenseKeyRow.Visibility = ProductConfig.ShowLicenseKeyField ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AuthMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        ApplyAuthModeUi();
        SaveUiToSettings();
    }

    private async Task<OAuthClientConfig> ResolveOAuthConfigAsync(CancellationToken ct)
    {
        var useBroker = ProductConfig.CustomerBuild || string.Equals(_settings.AuthMode, "broker", StringComparison.OrdinalIgnoreCase);
        if (useBroker)
        {
            var brokerUrl = ProductConfig.CustomerBuild && !string.IsNullOrWhiteSpace(ProductConfig.DefaultAuthBrokerUrl)
                ? ProductConfig.DefaultAuthBrokerUrl
                : _settings.AuthBrokerUrl;
            return await YouTubeService.LoadBrokerConfigAsync(brokerUrl, _settings.LicenseKey, ct);
        }

        return YouTubeService.LoadClientConfig(_settings.ClientSecretFilePath);
    }

    private void UpdateConnectionUi()
    {
        var connected = _youTube.IsSignedIn && !string.IsNullOrWhiteSpace(_settings.ConnectedChannelName);
        if (connected)
        {
            ChannelStatusDot.Fill = (Brush)FindResource("SuccessBrush");
            ChannelStatusPillText.Text = _settings.ConnectedChannelName;
            ChannelDetailText.Text = $"Connected ({_settings.ConnectedChannelId})";
            ConnectButton.Content = "Reconnect Channel";
            DisconnectButton.IsEnabled = !_isRunning;
        }
        else
        {
            ChannelStatusDot.Fill = (Brush)FindResource("ErrorBrush");
            ChannelStatusPillText.Text = "Not connected";
            ChannelDetailText.Text = "Sign in with Google to connect your YouTube channel.";
            ConnectButton.Content = "Sign in with Google";
            DisconnectButton.IsEnabled = false;
        }
    }

    private void RefreshFolder(bool updateCountFromFolderHistory)
    {
        var folder = FolderPathBox.Text.Trim();
        if (updateCountFromFolderHistory)
        {
            var remembered = _settings.GetUploadedCountForFolder(folder);
            _isLoadingUi = true;
            AlreadyUploadedBox.Text = remembered.ToString();
            _isLoadingUi = false;
        }

        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            _videos = [];
            FolderSummaryText.Text = string.IsNullOrWhiteSpace(folder)
                ? "Select a folder to scan videos."
                : "Folder not found.";
            FolderSummaryText.Foreground = (Brush)FindResource("TextSecondaryBrush");
            UpdateTitlePreview();
            return;
        }

        _videos = VideoScanner.ScanFolder(folder);
        UpdateFolderSummary();
        UpdateTitlePreview();
    }

    private void UpdateFolderSummary()
    {
        var already = ParseNonNegativeInt(AlreadyUploadedBox.Text, 0);
        if (_videos.Count == 0)
        {
            FolderSummaryText.Text = "No supported video files found in this folder.";
            FolderSummaryText.Foreground = (Brush)FindResource("WarningBrush");
            return;
        }

        if (already >= _videos.Count)
        {
            FolderSummaryText.Text = $"Found {_videos.Count} video(s) — all marked as uploaded.";
            FolderSummaryText.Foreground = (Brush)FindResource("SuccessBrush");
            return;
        }

        var remaining = _videos.Count - already;
        var nextFile = _videos[already].FileName;
        FolderSummaryText.Text = $"Found {_videos.Count} · {remaining} remaining · Next: {nextFile}";
        FolderSummaryText.Foreground = (Brush)FindResource("TextPrimaryBrush");
    }

    private void UpdateTitlePreview()
    {
        if (TitlePreviewText is null) return;

        var nextNum = ParseNonNegativeInt(AlreadyUploadedBox.Text, 0) + 1;
        var ensureShorts = PostAsShortsCheck.IsChecked == true;
        var template = TitleTemplateBox.Text;
        var preview = TemplateFormatter.FormatTitle(template, nextNum, ensureShorts);

        if (!TemplateFormatter.HasNumberPlaceholder(template))
        {
            TitlePreviewText.Foreground = (Brush)FindResource("WarningBrush");
            TitlePreviewText.Text = $"Preview: \"{preview}\"  (Tip: add {{n}} to auto-increment the number)";
        }
        else
        {
            var nextNext = TemplateFormatter.FormatTitle(template, nextNum + 1, ensureShorts);
            TitlePreviewText.Foreground = new SolidColorBrush(Color.FromRgb(134, 239, 172));
            TitlePreviewText.Text = $"Next: \"{preview}\"   ·   Then: \"{nextNext}\"";
        }
    }

    private void AppendLog(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => AppendLog(message));
            return;
        }

        var prefix = $"[{DateTime.Now:HH:mm:ss}] ";
        var line = $"{prefix}{message}{Environment.NewLine}";
        var isWaitStart = message.Contains("Waiting ", StringComparison.Ordinal) &&
                          message.Contains("s before next upload...", StringComparison.Ordinal);

        if (isWaitStart)
        {
            _activeWaitLogStart = LogBox.Text.Length;
            _activeWaitLogPrefix = message.StartsWith("[DRY RUN] ", StringComparison.Ordinal)
                ? prefix + "[DRY RUN] "
                : prefix;
        }
        else
        {
            _activeWaitLogStart = -1;
            _activeWaitLogPrefix = string.Empty;
        }

        LogBox.AppendText(line);
        LogBox.ScrollToEnd();
    }

    private void UpdateWaitCountdown(int secondsLeft, int totalWaitSeconds, int nextVideoNumber)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => UpdateWaitCountdown(secondsLeft, totalWaitSeconds, nextVideoNumber));
            return;
        }

        if (secondsLeft > 0)
        {
            NextUploadTimerText.Text = $"Next in: {secondsLeft}s";
            UploadProgressBar.Foreground = (Brush)FindResource("WarningBrush");
            if (totalWaitSeconds > 0)
                UploadProgressBar.Value = Math.Clamp(secondsLeft * 100.0 / totalWaitSeconds, 0, 100);

            if (_activeWaitLogStart >= 0 && _activeWaitLogStart <= LogBox.Text.Length)
            {
                var updatedLine = $"{_activeWaitLogPrefix}Waiting {secondsLeft}s before next upload (#{nextVideoNumber})...{Environment.NewLine}";
                LogBox.Text = LogBox.Text[.._activeWaitLogStart] + updatedLine;
                LogBox.ScrollToEnd();
            }
        }
        else
        {
            NextUploadTimerText.Text = "Next in: --";
            UploadProgressBar.Foreground = (Brush)FindResource("AccentBrush");
            UploadProgressBar.Value = 0;

            if (_activeWaitLogStart >= 0 && _activeWaitLogStart <= LogBox.Text.Length && totalWaitSeconds > 0)
            {
                var doneLine = $"{_activeWaitLogPrefix}Waited {totalWaitSeconds}s — starting next upload.{Environment.NewLine}";
                LogBox.Text = LogBox.Text[.._activeWaitLogStart] + doneLine;
                _activeWaitLogStart = -1;
                _activeWaitLogPrefix = string.Empty;
                LogBox.ScrollToEnd();
            }
        }
    }

    private void SetRunningUi(bool running)
    {
        _isRunning = running;
        ConfigPanel.IsEnabled = !running;
        StartButton.IsEnabled = !running;
        StopButton.IsEnabled = running;
        DisconnectButton.IsEnabled = !running && _youTube.IsSignedIn;
    }

    private void SetupGuide_Click(object sender, RoutedEventArgs e)
    {
        var win = new SetupGuideWindow { Owner = this };
        win.ShowDialog();
    }

    private void BrowseClientSecret_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select Google OAuth client_secret.json",
            Filter = "JSON Files (*.json)|*.json|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == true)
        {
            ClientSecretPathBox.Text = dialog.FileName;
            SaveUiToSettings();
            AppendLog($"Selected OAuth client config: {Path.GetFileName(dialog.FileName)}");
        }
    }

    private async void ConnectChannel_Click(object sender, RoutedEventArgs e)
    {
        SaveUiToSettings();
        var useBroker = ProductConfig.CustomerBuild || string.Equals(_settings.AuthMode, "broker", StringComparison.OrdinalIgnoreCase);

        if (!useBroker && (string.IsNullOrWhiteSpace(_settings.ClientSecretFilePath) || !File.Exists(_settings.ClientSecretFilePath)))
        {
            var result = MessageBox.Show(
                this,
                "Please select your Google OAuth client_secret.json file first (or switch to One-Click Sign in).\n\nWould you like to open the step-by-step Setup Guide?",
                "OAuth Setup Needed",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (result == MessageBoxResult.Yes)
                SetupGuide_Click(sender, e);
            return;
        }

        ConnectButton.IsEnabled = false;
        StatusText.Text = useBroker ? "Connecting to auth server..." : "Opening browser for Google sign-in...";
        using var cts = new CancellationTokenSource();

        OAuthClientConfig config;
        try
        {
            config = await ResolveOAuthConfigAsync(cts.Token);
        }
        catch (Exception ex)
        {
            ConnectButton.IsEnabled = true;
            StatusText.Text = "Idle — sign-in config error";
            AppendLog($"ERROR preparing sign-in: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Sign-In Configuration Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        StatusText.Text = "Waiting for Google sign-in in browser...";
        AppendLog(useBroker
            ? "Opening browser for one-click Google sign-in..."
            : "Opening browser for Google OAuth sign-in...");

        try
        {
            var channel = await _youTube.SignInAsync(config, cts.Token);
            _settings.ConnectedChannelName = channel.Title;
            _settings.ConnectedChannelId = channel.ChannelId;
            SaveUiToSettings();
            UpdateConnectionUi();
            StatusText.Text = $"Connected to {channel.Title}";
            AppendLog($"Connected YouTube channel: {channel.Title} ({channel.ChannelId})");
        }
        catch (Exception ex)
        {
            StatusText.Text = "Idle — sign-in failed";
            AppendLog($"ERROR connecting channel: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Connection Failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
    }

    private void DisconnectChannel_Click(object sender, RoutedEventArgs e)
    {
        _youTube.SignOut();
        _settings.ConnectedChannelName = string.Empty;
        _settings.ConnectedChannelId = string.Empty;
        SaveUiToSettings();
        UpdateConnectionUi();
        AppendLog("Disconnected YouTube channel and removed local token.");
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select folder containing videos to upload"
        };

        if (!string.IsNullOrWhiteSpace(FolderPathBox.Text) && Directory.Exists(FolderPathBox.Text))
            dialog.InitialDirectory = FolderPathBox.Text;

        if (dialog.ShowDialog(this) == true)
        {
            FolderPathBox.Text = dialog.FolderName;
            RefreshFolder(updateCountFromFolderHistory: true);
            SaveUiToSettings();
            AppendLog($"Attached folder: {dialog.FolderName} ({_videos.Count} video(s) found)");
        }
    }

    private void RefreshFolder_Click(object sender, RoutedEventArgs e)
    {
        RefreshFolder(updateCountFromFolderHistory: false);
        AppendLog($"Refreshed folder: {_videos.Count} video(s) found.");
    }

    private void SettingsField_Changed(object sender, TextChangedEventArgs e)
    {
        if (_isLoadingUi) return;
        UpdateFolderSummary();
        UpdateTitlePreview();
    }

    private void SettingsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        UpdateTitlePreview();
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        _activeWaitLogStart = -1;
        _activeWaitLogPrefix = string.Empty;
        LogBox.Clear();
    }

    private void UseRecommendedPreset_Click(object sender, RoutedEventArgs e)
    {
        var preset = PresetCombo.SelectedItem as ContentPreset ?? ContentPreset.All[0];
        TitleTemplateBox.Text = preset.TitleTemplate;
        DescriptionTemplateBox.Text = preset.DescriptionTemplate;
        TagsBox.Text = preset.Tags;
        CategoryCombo.SelectedValue = preset.CategoryId;
        PostAsShortsCheck.IsChecked = true;
        SaveUiToSettings();
        UpdateTitlePreview();
        AppendLog($"Applied \"{preset.Name}\" Shorts preset.");
    }

    private async void BulkUpdateExisting_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) return;

        SaveUiToSettings();

        if (!_youTube.IsSignedIn)
        {
            MessageBox.Show(this, "Please sign in with Google first.", "Channel Not Connected", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        OAuthClientConfig config;
        try
        {
            config = await ResolveOAuthConfigAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "OAuth Config Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var win = new BulkUpdateWindow(
            _youTube,
            config,
            TitleTemplateBox.Text,
            DescriptionTemplateBox.Text,
            TagsBox.Text,
            PostAsShortsCheck.IsChecked == true)
        {
            Owner = this
        };
        win.ShowDialog();

        if (win.DidUsePresetOrSave)
        {
            DescriptionTemplateBox.Text = win.AppliedDescriptionTemplate;
            TagsBox.Text = win.AppliedTags;
            SaveUiToSettings();
        }
    }

    private async void DetectFromYouTube_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) return;

        SaveUiToSettings();
        var detected = await TryDetectLastCountFromYouTubeAsync(showMessageBox: true);
        if (detected)
        {
            RefreshFolder(updateCountFromFolderHistory: false);
        }
    }

    private async Task<bool> TryDetectLastCountFromYouTubeAsync(bool showMessageBox)
    {
        if (!_youTube.IsSignedIn)
        {
            if (showMessageBox)
                MessageBox.Show(this, "Please connect your YouTube channel first.", "Channel Not Connected", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        OAuthClientConfig config;
        try
        {
            config = await ResolveOAuthConfigAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            if (showMessageBox)
                MessageBox.Show(this, ex.Message, "OAuth Config Error", MessageBoxButton.OK, MessageBoxImage.Error);
            else
                AppendLog($"Auto-detect skipped: {ex.Message}");
            return false;
        }

        DetectCountButton.IsEnabled = false;
        StatusText.Text = "Checking YouTube for last uploaded video...";
        AppendLog($"Checking YouTube uploads matching template \"{TitleTemplateBox.Text}\"...");

        try
        {
            var result = await _youTube.DetectLastUploadedCountAsync(config, TitleTemplateBox.Text, CancellationToken.None);

            if (result.MatchedByTemplate)
            {
                _isLoadingUi = true;
                AlreadyUploadedBox.Text = result.DetectedCount.ToString();
                _isLoadingUi = false;

                _settings.SetUploadedCountForFolder(_settings.FolderPath, result.DetectedCount);
                SettingsStore.SaveSettings(_settings);
                UpdateFolderSummary();
                UpdateTitlePreview();

                var nextNum = result.DetectedCount + 1;
                var msg = $"Detected last uploaded #{result.DetectedCount} (\"{result.MatchedTitle}\"). Next video will be #{nextNum}.";
                StatusText.Text = msg;
                AppendLog(msg + $" [scanned {result.ScannedVideos} upload(s)]");

                if (showMessageBox)
                {
                    MessageBox.Show(
                        this,
                        $"Latest matching video on YouTube:\n\"{result.MatchedTitle}\"\n\n" +
                        $"Already uploaded count set to: {result.DetectedCount}\n" +
                        $"Next video to upload: #{nextNum}\n\n" +
                        $"(Scanned {result.ScannedVideos} recent upload(s); channel total: {result.TotalChannelVideos})",
                        "Detected from YouTube",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                return true;
            }
            else
            {
                var msg = result.TotalChannelVideos == 0 && result.ScannedVideos == 0
                    ? "No videos uploaded on this YouTube channel yet (keeping count at " + ParseNonNegativeInt(AlreadyUploadedBox.Text, 0) + ")."
                    : $"No uploads matched \"{TitleTemplateBox.Text}\" (scanned {result.ScannedVideos} of {result.TotalChannelVideos} channel video(s)). Keeping current count.";
                StatusText.Text = "Idle — no matching template found on YouTube";
                AppendLog(msg);

                if (showMessageBox)
                {
                    MessageBox.Show(this, msg, "No Match Found", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return false;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "Idle — detection failed";
            AppendLog($"ERROR detecting from YouTube: {ex.Message}");
            if (showMessageBox)
                MessageBox.Show(this, ex.Message, "Detection Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            DetectCountButton.IsEnabled = !_isRunning;
        }
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) return;

        SaveUiToSettings();
        RefreshFolder(updateCountFromFolderHistory: false);

        if (string.IsNullOrWhiteSpace(_settings.FolderPath) || !Directory.Exists(_settings.FolderPath))
        {
            MessageBox.Show(this, "Please select a valid video folder first.", "Folder Required", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_videos.Count == 0)
        {
            MessageBox.Show(this, "No supported video files (.mp4, .mov, .mkv, .webm, .avi, .m4v, .wmv) were found in the selected folder.", "No Videos Found", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        OAuthClientConfig? oauthConfig = null;
        if (!_settings.DryRun)
        {
            if (!_youTube.IsSignedIn)
            {
                MessageBox.Show(this, "Please connect your YouTube channel first (or enable Dry Run to test without posting).", "Channel Not Connected", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                oauthConfig = await ResolveOAuthConfigAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "OAuth Config Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (_settings.AutoDetectFromYouTube)
            {
                StartButton.IsEnabled = false;
                await TryDetectLastCountFromYouTubeAsync(showMessageBox: false);
                StartButton.IsEnabled = true;
                RefreshFolder(updateCountFromFolderHistory: false);
            }
        }

        if (_settings.AlreadyUploadedCount >= _videos.Count)
        {
            MessageBox.Show(this, $"All {_videos.Count} video(s) in this folder are already marked as uploaded.\nLower the 'Videos already uploaded' count to re-upload.", "Nothing Left to Upload", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _uploadCts = new CancellationTokenSource();
        SetRunningUi(true);

        SessionUploadedText.Text = "Uploaded: 0";
        SessionFailedText.Text = "Failed: 0";
        NextUploadTimerText.Text = "Next in: --";
        ElapsedTimerText.Text = "Elapsed: 00:00:00";
        UploadProgressBar.Foreground = (Brush)FindResource("AccentBrush");
        RemainingTimerText.Text = FormatRemainingTime(_settings.TimeLimitMinutes);

        var callbacks = new UploadSchedulerCallbacks
        {
            Log = AppendLog,
            StatusChanged = status => Dispatcher.Invoke(() => StatusText.Text = status),
            UploadProgressChanged = pct => Dispatcher.Invoke(() =>
            {
                UploadProgressBar.Foreground = (Brush)FindResource("AccentBrush");
                UploadProgressBar.Value = pct;
            }),
            FolderUploadedCountChanged = newCount => Dispatcher.Invoke(() =>
            {
                _settings.SetUploadedCountForFolder(_settings.FolderPath, newCount);
                SettingsStore.SaveSettings(_settings);
                _isLoadingUi = true;
                AlreadyUploadedBox.Text = newCount.ToString();
                _isLoadingUi = false;
                UpdateFolderSummary();
                UpdateTitlePreview();
            }),
            SessionCountsChanged = (uploaded, failed) => Dispatcher.Invoke(() =>
            {
                SessionUploadedText.Text = $"Uploaded: {uploaded}";
                SessionFailedText.Text = $"Failed: {failed}";
            }),
            TimersChanged = (elapsed, remaining) => Dispatcher.Invoke(() =>
            {
                ElapsedTimerText.Text = $"Elapsed: {elapsed:hh\\:mm\\:ss}";
                if (remaining.HasValue)
                {
                    var totalMin = (int)Math.Floor(remaining.Value.TotalMinutes);
                    RemainingTimerText.Text = $"Time left: {totalMin:D2}:{remaining.Value.Seconds:D2}";
                }
                else
                {
                    RemainingTimerText.Text = "Time left: Unlimited";
                }
            }),
            WaitCountdownChanged = UpdateWaitCountdown
        };

        try
        {
            var summary = await _scheduler.RunAsync(_settings, _videos, oauthConfig, callbacks, _uploadCts.Token);
            _totalUploadedInAppRun += summary.UploadedCount;
            _totalFailedInAppRun += summary.FailedCount;
            _lastRunWasDryRun = summary.WasDryRun;

            AppendLog($"=== SESSION COMPLETE: {summary.UploadedCount} uploaded, {summary.FailedCount} failed, reason: {summary.StopReason} ===");

            MessageBox.Show(
                this,
                summary.FormatMessage(),
                summary.WasDryRun ? "Dry Run Complete" : "Upload Session Complete",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        finally
        {
            _uploadCts.Dispose();
            _uploadCts = null;
            NextUploadTimerText.Text = "Next in: --";
            UploadProgressBar.Foreground = (Brush)FindResource("AccentBrush");
            SetRunningUi(false);
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_uploadCts is not null && !_uploadCts.IsCancellationRequested)
        {
            StopButton.IsEnabled = false;
            StatusText.Text = "Stopping...";
            _uploadCts.Cancel();
        }
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_isRunning)
        {
            var confirm = MessageBox.Show(
                this,
                "An upload session is currently running. Stop and close the app?",
                "Uploads In Progress",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }

            _uploadCts?.Cancel();
        }

        if (!_isLoadingUi)
            SaveUiToSettings();

        if (_totalUploadedInAppRun > 0 || _totalFailedInAppRun > 0)
        {
            var mode = _lastRunWasDryRun ? " (includes Dry Run)" : string.Empty;
            MessageBox.Show(
                this,
                $"Final Summary{mode}\n\n" +
                $"Total videos uploaded before closing: {_totalUploadedInAppRun}\n" +
                $"Failed / skipped: {_totalFailedInAppRun}\n" +
                $"Current folder uploaded count: {_settings.GetUploadedCountForFolder(_settings.FolderPath)}",
                "YouTube Shorts Uploader Summary",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    private static int ParseNonNegativeInt(string text, int fallback)
    {
        return int.TryParse(text?.Trim(), out var value) && value >= 0 ? value : fallback;
    }

    private static string FormatRemainingTime(int minutes)
    {
        if (minutes <= 0) return "Time left: Unlimited";
        var ts = TimeSpan.FromMinutes(minutes);
        var totalMin = (int)Math.Floor(ts.TotalMinutes);
        return $"Time left: {totalMin:D2}:{ts.Seconds:D2}";
    }
}
