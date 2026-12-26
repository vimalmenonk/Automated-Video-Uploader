# YouTube Shorts Auto Uploader

A simple native Windows desktop app (.NET 10 WPF) that uploads local videos from a folder to your YouTube channel as **YouTube Shorts** on a human-paced schedule using the **official YouTube Data API v3**.

## Features

- **Folder attachment & auto-resume count** — Select any folder of videos (`.mp4`, `.mov`, `.mkv`, `.webm`, `.avi`, `.m4v`, `.wmv`) sorted naturally (`video2.mp4` before `video10.mp4`). Set how many videos are already uploaded manually, or click **Detect from YouTube** (and keep **Auto-detect last uploaded count from YouTube before starting** checked) so the app reads your channel's latest matching uploads (~2 API quota units) and automatically resumes from the next video. Counts are remembered per folder.
- **YouTube Channel OAuth 2.0 connection** — Connects via Google OAuth Desktop App flow with PKCE (`S256`) and loopback redirect. Refresh tokens are saved locally encrypted with Windows DPAPI.
- **Auto-incrementing title & description templates** — Use `{n}` for the video number (for example: `Stick Animation #{n} #shorts` → `Stick Animation #1 #shorts`, `Stick Animation #2 #shorts`). Live preview shows the exact next two titles. Includes a one-click **Use High-Views Preset** button for Stick Animation Shorts.
- **Bulk edit existing Shorts** — Click **Bulk Edit Existing Shorts...** in Card 3 to load your already-uploaded YouTube videos and update their descriptions and tags all at once (preserving titles, categories, and language settings; uses `youtube.force-ssl` scope and 50 quota units per updated video).
- **Post as YouTube Shorts** — Automatically ensures `#shorts` is included in title, description, and tags (respecting YouTube's 500-character tag limit).
- **Human-paced interval & time limit** — Configurable upload interval (default `60` sec), optional random timing jitter (default `±10` sec), and session time limit (default `30` min, or `0` for unlimited).
- **Session & closing upload count summaries** — Displays the exact number of videos uploaded, failed/skipped, folder progress, and elapsed time both when a run finishes and when closing the app.
- **Dry Run mode** — Test folder order, numbering, intervals, and time limits without actually uploading anything to YouTube.

## How to Run

Build and launch the executable:

```powershell
dotnet build -c Release
.\bin\Release\net10.0-windows\YouTubeShortsUploader.exe
```

## One-Time Google OAuth Setup

Click **? Setup Guide** inside the app, or follow these steps:

1. Open [Google Cloud Console](https://console.cloud.google.com/) and create a project.
2. Enable **YouTube Data API v3** under **APIs & Services → Library**.
3. Configure the **OAuth consent screen** (External), and add your Google account email under **Test users**.
4. Under **Credentials → Create Credentials → OAuth client ID**, select **Desktop app** and download the `client_secret.json` file.
5. In the app, browse to `client_secret.json` and click **Connect YouTube Channel**.

## Important Notes

- **YouTube Shorts requirements:** Upload vertical (9:16) or square videos up to 3 minutes long. YouTube classifies them as Shorts automatically when `#shorts` is present.
- **Daily YouTube API quota:** Google's default quota is **10,000 units/day**, and each `videos.insert` upload costs **1,600 units** (~6 uploads/day). You can request a quota increase in Google Cloud Console if you need more daily uploads.
- **Settings & token location:** Stored locally in `%APPDATA%\YouTubeShortsUploader\`.
