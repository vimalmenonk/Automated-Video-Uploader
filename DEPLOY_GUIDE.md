# Launch Guide — Direct Sales (UPI / WhatsApp / Razorpay / PayPal)

This setup lets you sell your app **directly to buyers** with **unique, revocable per-buyer license keys** and **automatic YouTube channel locking** (so one buyer can't share their key with others).

**Customers NEVER run commands, NEVER create Google Cloud projects, and NEVER see your API secrets.**

---

## Step 1: Create Free Cloudflare KV & Deploy Your Auth Broker (Once, ~3 Min)

```powershell
cd "C:\Personal Projects\Automated Video Uploader\auth-worker"
npx wrangler login
npx wrangler kv namespace create LICENSES
```

1. Copy the `id = "..."` printed by Wrangler and paste it into `auth-worker/wrangler.toml` (replacing `REPLACE_WITH_KV_NAMESPACE_ID`).
2. Store your private secrets in Cloudflare (never inside the `.exe`!):
   ```powershell
   npx wrangler secret put GOOGLE_CLIENT_ID
   npx wrangler secret put GOOGLE_CLIENT_SECRET
   npx wrangler secret put ADMIN_SECRET
   npx wrangler deploy
   ```
   *(Pick a strong random password for `ADMIN_SECRET` — you'll use it to create/revoke buyer keys.)*
3. Copy your deployed Worker URL, e.g.:
   `https://youtube-shorts-auth-broker.YOURNAME.workers.dev`
4. Verify in your browser:
   `https://youtube-shorts-auth-broker.YOURNAME.workers.dev/health` → `{"ok":true,...,"licenseProvider":"kv"}`.

---

## Step 2: Create & Manage Buyer License Keys Anytime

Whenever someone pays you (UPI / WhatsApp / Razorpay / PayPal / Telegram), generate them a unique key:

```powershell
cd "C:\Personal Projects\Automated Video Uploader\auth-worker"

# Optional: set once per PowerShell session so you aren't prompted
$env:YT_AUTH_ADMIN_URL    = "https://youtube-shorts-auth-broker.YOURNAME.workers.dev"
$env:YT_AUTH_ADMIN_SECRET = "YOUR_ADMIN_SECRET"

# Create a lifetime key locked to 1 YouTube channel
.\manage-licenses.ps1 create -Buyer "Rahul UPI"

# Create a 30-day subscription key for an agency (up to 3 channels)
.\manage-licenses.ps1 create -Buyer "Agency XYZ" -MaxChannels 3 -Days 30

# View all keys, buyers, channel slots used, and expiry
.\manage-licenses.ps1 list

# Revoke a buyer immediately (blocks sign-in & future token refreshes)
.\manage-licenses.ps1 revoke -Key "YTS-ABCD-EFGH-JKLM"

# Restore a revoked key
.\manage-licenses.ps1 restore -Key "YTS-ABCD-EFGH-JKLM"

# Let a buyer switch to a new YouTube channel
.\manage-licenses.ps1 reset -Key "YTS-ABCD-EFGH-JKLM"
```

---

## Step 3: Host Legal Pages & Get Google Verification (Once)
1. Replace `SUPPORT_EMAIL_HERE` in `legal/index.html`, `legal/privacy.html`, and `legal/terms.html`.
2. Host the `legal/` folder free on **Cloudflare Pages** or **GitHub Pages**.
3. In Google Cloud Console (**Google Auth Platform → Branding & Audience**):
   - Add your Homepage URL, Privacy Policy URL, Terms URL, and Support Email.
   - Publish the app and submit **OAuth App Verification** + **YouTube API Quota Extension** (with a short screen recording of the **Sign in with Google** → upload flow).
   *(While waiting for verification, you can already test the full flow with up to 100 Google Test Users!)*

---

## Step 4: Publish the Single-File Customer `.exe`
`Models/ProductConfig.cs` is already wired to your live Worker URL (`https://youtube-shorts-auth-broker.vimal-yt-tools-1999.workers.dev`) and uses the `CUSTOMER_BUILD` flag so you never have to edit code before building:

```powershell
cd "C:\Personal Projects\Automated Video Uploader"
dotnet publish -c Release -p:DefineConstants=CUSTOMER_BUILD -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -o "dist\CustomerBuild"
```

Send the buyer **two things** after payment:
- `dist\CustomerBuild\YouTubeShortsUploader.exe` (zipped)
- Their unique license key (`YTS-XXXX-XXXX-XXXX`)
