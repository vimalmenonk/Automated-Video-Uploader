/**
 * YouTube Shorts Uploader — OAuth 2.0 Token Broker + Direct-Sale License Manager
 *
 * Runs on Cloudflare Workers (free tier) with optional Cloudflare KV for unique,
 * revocable per-buyer license keys with YouTube channel locking & optional expiry.
 *
 * Public Endpoints:
 *   GET  /health
 *   GET  /oauth/config
 *   POST /oauth/exchange
 *   POST /oauth/refresh
 *
 * Admin Endpoints (require `Authorization: Bearer <ADMIN_SECRET>`):
 *   POST /admin/licenses/create          { buyer, maxChannels?, expiresInDays?, customKey? }
 *   POST /admin/licenses/revoke          { licenseKey }
 *   POST /admin/licenses/restore         { licenseKey }
 *   POST /admin/licenses/reset-channels  { licenseKey }
 *   GET  /admin/licenses/get?key=...
 *   GET  /admin/licenses/list
 */

const GOOGLE_TOKEN_URI = "https://oauth2.googleapis.com/token";
const GOOGLE_AUTH_URI = "https://accounts.google.com/o/oauth2/v2/auth";
const YOUTUBE_CHANNEL_ID_URI = "https://www.googleapis.com/youtube/v3/channels?part=id&mine=true";
const ALLOWED_SCOPES =
  "https://www.googleapis.com/auth/youtube.upload https://www.googleapis.com/auth/youtube.readonly https://www.googleapis.com/auth/youtube.force-ssl";

export default {
  async fetch(request, env) {
    const url = new URL(request.url);

    if (request.method === "OPTIONS") {
      return new Response(null, { status: 204, headers: corsHeaders() });
    }

    try {
      // Admin API routes
      if (url.pathname.startsWith("/admin/")) {
        return await handleAdmin(request, url, env);
      }

      if (url.pathname === "/health" && request.method === "GET") {
        const provider = (env.LICENSE_PROVIDER || "none").toLowerCase();
        return json({ ok: true, service: "youtube-shorts-auth-broker", licenseProvider: provider });
      }

      if (url.pathname === "/oauth/config" && request.method === "GET") {
        if (!env.GOOGLE_CLIENT_ID) {
          return json({ error: "Server missing GOOGLE_CLIENT_ID secret." }, 500);
        }
        const provider = (env.LICENSE_PROVIDER || "none").toLowerCase();
        return json({
          clientId: env.GOOGLE_CLIENT_ID,
          authUri: GOOGLE_AUTH_URI,
          scopes: ALLOWED_SCOPES,
          licenseRequired: provider !== "none",
        });
      }

      if (url.pathname === "/oauth/exchange" && request.method === "POST") {
        const body = await readJson(request);
        if (!body) return json({ error: "Invalid JSON body." }, 400);

        const licenseCheck = await verifyLicense(body.licenseKey, env);
        if (!licenseCheck.ok) {
          return json({ error: licenseCheck.message }, 403);
        }

        const { code, redirectUri, codeVerifier } = body;
        if (!code || !redirectUri || !codeVerifier) {
          return json({ error: "Missing code, redirectUri, or codeVerifier." }, 400);
        }

        if (!isLoopbackRedirect(redirectUri)) {
          return json({ error: "Only local loopback redirect URIs are allowed." }, 400);
        }

        const params = new URLSearchParams({
          code: String(code),
          client_id: env.GOOGLE_CLIENT_ID,
          client_secret: env.GOOGLE_CLIENT_SECRET,
          redirect_uri: String(redirectUri),
          code_verifier: String(codeVerifier),
          grant_type: "authorization_code",
        });

        const googleResp = await fetch(GOOGLE_TOKEN_URI, {
          method: "POST",
          headers: { "Content-Type": "application/x-www-form-urlencoded" },
          body: params.toString(),
        });

        const text = await googleResp.text();
        if (!googleResp.ok) {
          return new Response(text, {
            status: googleResp.status,
            headers: { "Content-Type": "application/json; charset=utf-8", ...corsHeaders() },
          });
        }

        // Bind the buyer's YouTube channel ID to their KV license key to stop key sharing
        if (licenseCheck.provider === "kv" && licenseCheck.record) {
          let tokenObj;
          try {
            tokenObj = JSON.parse(text);
          } catch {
            return json({ error: "Unexpected response from Google token endpoint." }, 502);
          }

          const channelId = await fetchYouTubeChannelId(tokenObj.access_token);
          if (channelId) {
            const bindResult = await bindChannelToLicense(env, licenseCheck.normalizedKey, licenseCheck.record, channelId);
            if (!bindResult.ok) {
              return json({ error: bindResult.message }, 403);
            }
          }
        }

        return new Response(text, {
          status: 200,
          headers: { "Content-Type": "application/json; charset=utf-8", ...corsHeaders() },
        });
      }

      if (url.pathname === "/oauth/refresh" && request.method === "POST") {
        const body = await readJson(request);
        if (!body) return json({ error: "Invalid JSON body." }, 400);

        const licenseCheck = await verifyLicense(body.licenseKey, env);
        if (!licenseCheck.ok) {
          return json({ error: licenseCheck.message }, 403);
        }

        const { refreshToken } = body;
        if (!refreshToken) {
          return json({ error: "Missing refreshToken." }, 400);
        }

        const params = new URLSearchParams({
          client_id: env.GOOGLE_CLIENT_ID,
          client_secret: env.GOOGLE_CLIENT_SECRET,
          refresh_token: String(refreshToken),
          grant_type: "refresh_token",
        });

        const googleResp = await fetch(GOOGLE_TOKEN_URI, {
          method: "POST",
          headers: { "Content-Type": "application/x-www-form-urlencoded" },
          body: params.toString(),
        });

        const text = await googleResp.text();
        return new Response(text, {
          status: googleResp.status,
          headers: { "Content-Type": "application/json; charset=utf-8", ...corsHeaders() },
        });
      }

      return json({ error: "Not found." }, 404);
    } catch (err) {
      return json({ error: err?.message || "Internal server error." }, 500);
    }
  },
};

async function handleAdmin(request, url, env) {
  if (!env.ADMIN_SECRET) {
    return json({ error: "Server missing ADMIN_SECRET secret." }, 500);
  }

  const authHeader = request.headers.get("Authorization") || "";
  const expected = `Bearer ${env.ADMIN_SECRET}`;
  if (!timingSafeEqual(authHeader, expected)) {
    return json({ error: "Unauthorized." }, 401);
  }

  if (!env.LICENSES) {
    return json({ error: "Cloudflare KV binding 'LICENSES' is not configured in wrangler.toml." }, 500);
  }

  if (url.pathname === "/admin/licenses/create" && request.method === "POST") {
    const body = (await readJson(request)) || {};
    const buyer = String(body.buyer || "Direct Buyer").trim();
    const maxChannels = Math.max(1, Math.min(100, Number(body.maxChannels || 1)));
    const expiresInDays = body.expiresInDays ? Number(body.expiresInDays) : 0;

    let key = body.customKey ? normalizeKey(body.customKey) : generateLicenseKey();
    if (!key) return json({ error: "Invalid customKey." }, 400);

    const existing = await env.LICENSES.get(`lic:${key}`);
    if (existing) return json({ error: `License key ${key} already exists.` }, 409);

    const expiresAt =
      expiresInDays > 0
        ? new Date(Date.now() + expiresInDays * 86400 * 1000).toISOString()
        : null;

    const record = {
      licenseKey: key,
      buyer,
      active: true,
      maxChannels,
      boundChannels: [],
      createdAt: new Date().toISOString(),
      expiresAt,
      lastUsedAt: null,
    };

    await env.LICENSES.put(`lic:${key}`, JSON.stringify(record));
    return json({ ok: true, license: record }, 201);
  }

  if (url.pathname === "/admin/licenses/revoke" && request.method === "POST") {
    return await mutateLicense(env, await readJson(request), (rec) => {
      rec.active = false;
      rec.revokedAt = new Date().toISOString();
    });
  }

  if (url.pathname === "/admin/licenses/restore" && request.method === "POST") {
    return await mutateLicense(env, await readJson(request), (rec) => {
      rec.active = true;
      delete rec.revokedAt;
    });
  }

  if (url.pathname === "/admin/licenses/reset-channels" && request.method === "POST") {
    return await mutateLicense(env, await readJson(request), (rec) => {
      rec.boundChannels = [];
    });
  }

  if (url.pathname === "/admin/licenses/get" && request.method === "GET") {
    const key = normalizeKey(url.searchParams.get("key") || "");
    if (!key) return json({ error: "Missing ?key= parameter." }, 400);
    const raw = await env.LICENSES.get(`lic:${key}`);
    if (!raw) return json({ error: "License key not found." }, 404);
    return json({ ok: true, license: JSON.parse(raw) });
  }

  if (url.pathname === "/admin/licenses/list" && request.method === "GET") {
    const list = await env.LICENSES.list({ prefix: "lic:" });
    const licenses = [];
    for (const entry of list.keys) {
      const raw = await env.LICENSES.get(entry.name);
      if (raw) {
        try {
          licenses.push(JSON.parse(raw));
        } catch {
          // skip corrupt entry
        }
      }
    }
    licenses.sort((a, b) => String(b.createdAt || "").localeCompare(String(a.createdAt || "")));
    return json({ ok: true, count: licenses.length, licenses });
  }

  return json({ error: "Unknown admin endpoint." }, 404);
}

async function mutateLicense(env, body, mutator) {
  const key = normalizeKey(body?.licenseKey || "");
  if (!key) return json({ error: "Missing licenseKey." }, 400);

  const raw = await env.LICENSES.get(`lic:${key}`);
  if (!raw) return json({ error: `License key ${key} not found.` }, 404);

  const record = JSON.parse(raw);
  mutator(record);
  await env.LICENSES.put(`lic:${key}`, JSON.stringify(record));
  return json({ ok: true, license: record });
}

async function verifyLicense(licenseKey, env) {
  const provider = (env.LICENSE_PROVIDER || "none").toLowerCase();
  if (provider === "none") return { ok: true, provider };

  const key = normalizeKey(licenseKey);
  if (!key) return { ok: false, message: "A valid license key is required." };

  if (provider === "kv") {
    if (!env.LICENSES) {
      return { ok: false, message: "Server licensing database is not configured." };
    }
    const raw = await env.LICENSES.get(`lic:${key}`);
    if (!raw) {
      return { ok: false, message: "Invalid license key. Check for typos or contact support." };
    }

    let record;
    try {
      record = JSON.parse(raw);
    } catch {
      return { ok: false, message: "License record is invalid. Contact support." };
    }

    if (!record.active) {
      return { ok: false, message: "This license key has been revoked or deactivated." };
    }

    if (record.expiresAt && new Date(record.expiresAt).getTime() <= Date.now()) {
      return { ok: false, message: "This license key has expired. Contact support to renew." };
    }

    return { ok: true, provider: "kv", normalizedKey: key, record };
  }

  if (provider === "shared_key") {
    const expected = String(env.SHARED_LICENSE_KEY || "").trim();
    if (!expected || String(licenseKey || "").trim() !== expected) {
      return { ok: false, message: "Invalid license key." };
    }
    return { ok: true, provider };
  }

  if (provider === "gumroad") {
    const params = new URLSearchParams({
      product_id: String(env.GUMROAD_PRODUCT_ID || ""),
      license_key: String(licenseKey || "").trim(),
      increment_uses_count: "false",
    });
    const resp = await fetch("https://api.gumroad.com/v2/licenses/verify", {
      method: "POST",
      headers: { "Content-Type": "application/x-www-form-urlencoded" },
      body: params.toString(),
    });
    const data = await resp.json().catch(() => ({}));
    if (resp.ok && data.success && !data.purchase?.refunded && !data.purchase?.chargebacked) {
      return { ok: true, provider };
    }
    return { ok: false, message: "Invalid or refunded Gumroad license key." };
  }

  if (provider === "lemonsqueezy") {
    const resp = await fetch("https://api.lemonsqueezy.com/v1/licenses/validate", {
      method: "POST",
      headers: { "Content-Type": "application/x-www-form-urlencoded" },
      body: new URLSearchParams({ license_key: String(licenseKey || "").trim() }).toString(),
    });
    const data = await resp.json().catch(() => ({}));
    if (resp.ok && data.valid === true) {
      return { ok: true, provider };
    }
    return { ok: false, message: "Invalid or inactive Lemon Squeezy license key." };
  }

  return { ok: false, message: `Unsupported LICENSE_PROVIDER: ${provider}` };
}

async function fetchYouTubeChannelId(accessToken) {
  if (!accessToken) return "";
  try {
    const resp = await fetch(YOUTUBE_CHANNEL_ID_URI, {
      headers: { Authorization: `Bearer ${accessToken}` },
    });
    if (!resp.ok) return "";
    const data = await resp.json();
    return data?.items?.[0]?.id || "";
  } catch {
    return "";
  }
}

async function bindChannelToLicense(env, key, record, channelId) {
  const bound = Array.isArray(record.boundChannels) ? record.boundChannels : [];
  const max = Math.max(1, Number(record.maxChannels || 1));

  if (!bound.includes(channelId)) {
    if (bound.length >= max) {
      return {
        ok: false,
        message: `This license key is already bound to ${bound.length}/${max} YouTube channel(s). Contact support to add or reset a channel.`,
      };
    }
    bound.push(channelId);
  }

  record.boundChannels = bound;
  record.lastUsedAt = new Date().toISOString();
  await env.LICENSES.put(`lic:${key}`, JSON.stringify(record));
  return { ok: true };
}

function generateLicenseKey() {
  const alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // excludes O/0/I/1 for easy reading
  const bytes = new Uint8Array(12);
  crypto.getRandomValues(bytes);
  const chars = Array.from(bytes, (b) => alphabet[b % alphabet.length]).join("");
  return `YTS-${chars.slice(0, 4)}-${chars.slice(4, 8)}-${chars.slice(8, 12)}`;
}

function normalizeKey(input) {
  return String(input || "").trim().toUpperCase();
}

function isLoopbackRedirect(uri) {
  try {
    const parsed = new URL(String(uri));
    return (
      parsed.protocol === "http:" &&
      (parsed.hostname === "127.0.0.1" || parsed.hostname === "localhost") &&
      parsed.pathname === "/"
    );
  } catch {
    return false;
  }
}

function timingSafeEqual(a, b) {
  if (a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) {
    diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  }
  return diff === 0;
}

async function readJson(request) {
  try {
    return await request.json();
  } catch {
    return null;
  }
}

function corsHeaders() {
  return {
    "Access-Control-Allow-Origin": "*",
    "Access-Control-Allow-Headers": "Content-Type, Authorization",
    "Access-Control-Allow-Methods": "GET, POST, OPTIONS",
  };
}

function json(payload, status = 200) {
  return new Response(JSON.stringify(payload), {
    status,
    headers: {
      "Content-Type": "application/json; charset=utf-8",
      ...corsHeaders(),
    },
  });
}
