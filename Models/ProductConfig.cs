namespace YouTubeShortsUploader.Models;

/// <summary>
/// Single place to configure product branding and the live auth broker URL.
/// Use `-p:DefineConstants=CUSTOMER_BUILD` during `dotnet publish` to generate
/// the clean customer-facing .exe (hides client_secret.json &amp; server URL).
/// </summary>
public static class ProductConfig
{
    public const string ProductName = "YouTube Shorts Auto Uploader";

    /// <summary>
    /// Deployed Cloudflare Worker URL.
    /// </summary>
    public static readonly string DefaultAuthBrokerUrl = "https://youtube-shorts-auth-broker.vimal-yt-tools-1999.workers.dev";

#if CUSTOMER_BUILD
    public static readonly bool CustomerBuild = true;
#else
    public static readonly bool CustomerBuild = false;
#endif

    /// <summary>
    /// Set to true when LICENSE_PROVIDER on your Cloudflare Worker requires buyer keys (kv, gumroad, lemonsqueezy, shared_key).
    /// </summary>
    public static readonly bool ShowLicenseKeyField = true;

    public const string PrivacyPolicyUrl = "";
    public const string SupportEmail = "";
}
