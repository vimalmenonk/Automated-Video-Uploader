using System.Diagnostics;
using System.Windows;

namespace YouTubeShortsUploader;

public partial class SetupGuideWindow : Window
{
    public SetupGuideWindow()
    {
        InitializeComponent();
    }

    private void OpenConsole_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("https://console.cloud.google.com/apis/library/youtube.googleapis.com")
        {
            UseShellExecute = true
        });
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
