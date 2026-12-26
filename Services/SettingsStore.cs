using System.IO;
using System.Text.Json;
using YouTubeShortsUploader.Models;

namespace YouTubeShortsUploader.Services;

public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string AppDataDirectory
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "YouTubeShortsUploader");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string SettingsFilePath => Path.Combine(AppDataDirectory, "settings.json");
    public static string TokenFilePath => Path.Combine(AppDataDirectory, "youtube_token.dat");

    public static AppSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
                return new AppSettings();

            var json = File.ReadAllText(SettingsFilePath);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void SaveSettings(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        WriteAtomic(SettingsFilePath, json);
    }

    public static OAuthTokenData? LoadToken()
    {
        try
        {
            if (!File.Exists(TokenFilePath))
                return null;

            var encrypted = File.ReadAllBytes(TokenFilePath);
            var plain = TokenProtector.Unprotect(encrypted);
            return JsonSerializer.Deserialize<OAuthTokenData>(plain, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static void SaveToken(OAuthTokenData token)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(token, JsonOptions);
        var encrypted = TokenProtector.Protect(plain);
        WriteAtomicBytes(TokenFilePath, encrypted);
    }

    public static void DeleteToken()
    {
        try
        {
            if (File.Exists(TokenFilePath))
                File.Delete(TokenFilePath);
        }
        catch
        {
            // Ignore cleanup failure
        }
    }

    private static void WriteAtomic(string path, string content)
    {
        WriteAtomicBytes(path, System.Text.Encoding.UTF8.GetBytes(content));
    }

    private static void WriteAtomicBytes(string path, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = path + ".tmp";
        File.WriteAllBytes(tempPath, bytes);
        File.Move(tempPath, path, overwrite: true);
    }
}
