# 07. Backend API contract (proxy calls for the Windows v1 app)

Source: the Swift client in `Diduny/` at the time of writing. The backend code was not checked at its current `main`. Anything the client does not read or write is marked [unverified].

Golden fixtures for each call are in `shared/api/`. See `shared/api/README.md`.

## 1. Base URL and environments

| Channel | Base URL | Source |
|---|---|---|
| release | `https://diduny-ears-proxy.fly.dev` | `SettingsStorage.defaultProxyBaseURL` |
| dev | `http://localhost:3000` | same, `#if DEV_BUILD` |
| test | release URL; the user can override it | `SettingsStorage.allowsEndpointOverride` |

- The client trims a trailing `/` from the base URL. All paths start with `/api/v1/`.
- Only dev and test builds accept an override of the base URL. Release builds ignore it.
- The WebSocket URL is the base URL with `https://` → `wss://` (or `http://` → `ws://`) plus `/api/v1/realtime`.

## 2. Headers on every request

`ClientIdentity` (`Core/Utilities/HTTPLogger.swift`) adds these headers. The WebSocket upgrade and the SSE stream get them too.

| Header | Mac value | Windows value |
|---|---|---|
| `X-App-Version` | `CFBundleShortVersionString`, for example `2.18.0` | the `win-v*` tag without `win-v`, for example `1.0.0` |
| `X-App-Build` | `CFBundleVersion` | the build number from CI |
| `X-App-Channel` | `dev`, `test` or `release` | same three values |
| `X-OS-Version` | `major.minor.patch`, for example `15.3.1` | `10.0.<build>`, for example `10.0.26100` |
| `X-App-Arch` | `arm64` or `x86_64` | `x86_64` or `arm64`. Keep the Mac alphabet. |
| `X-App-Platform` | not sent | `windows` (new, DECISIONS #4) |
| `X-Request-Id` | a lowercase UUID per request | same |
| `Authorization` | `Bearer <accessToken>` on calls that need a session | same |

Rules:

- `X-App-Platform` is new. The backend must read it and keep a minimum version per platform (DECISIONS #4). A request without the header means `macos` [unverified: backend work, not done yet].
- Send the identity headers on every call, also on public calls. The Mac does not send them on `GET /config`. Windows can send them there; they do no harm.
- Never put a token in a URL. The WebSocket token goes in the `Authorization` header of the upgrade request (`CloudRealtimeService.makeUpgradeRequest`).
- Example: `shared/api/common.headers.json`.

## 3. Status codes that every call handles

| Status | Meaning | Client action |
|---|---|---|
| 401 | Access token is not valid | Refresh the session once (`POST /auth/refresh`), then send the same request again once. A second 401, or a failed refresh, signs the user out. |
| 402 | Cloud quota is used up | Do not retry. Show "limit reached". Refresh `GET /usage/me`. `POST /transcriptions` sends a body with the numbers (see 6.1). |
| 426 | This app version is below the minimum | Show "Update Diduny to continue". Start one update check per launch (Velopack on Windows). Also on a refused WebSocket upgrade. |
| 404/410 on `/jobs/{id}` | The server no longer has the job | Stop waiting. Upload again. |
| 429 | Too many attempts (auth) | Show "Try again in a few minutes". |

Token refresh rules (`AuthService.getAccessToken`, `performWithAuth`):

- The client refreshes before a call when the access token expires in less than 60 seconds. `accessTokenExpiresAt` is Unix time in milliseconds.
- Only one refresh runs at a time. Other callers wait for it.
- The Mac retries after a 401 once for normal calls and for uploads. Windows does the same.
- `POST /transcriptions/clean` does not retry after a 401. It falls back to the raw text.

## 4. Auth

All auth bodies are JSON (`Content-Type: application/json`). Auth calls before sign-in carry no `Authorization` header.

### 4.1 Email code

| Call | Body | 2xx response | Errors |
|---|---|---|---|
| `POST /api/v1/auth/send-otp` | `{"email"}` | not read; any 2xx is success | non-2xx: "Failed to send OTP (<status>)" |
| `POST /api/v1/auth/verify-otp` | `{"email","otp"}` (6 ASCII digits) | token response | 401: wrong code |

Fixtures: `auth.send-otp.request.json`, `auth.verify-otp.request.json`, `auth.token.response.json`.

### 4.2 Token response

`verify-otp`, `google`, `refresh` and `messenger/verify` return the same shape:

```json
{ "accessToken": "...", "accessTokenExpiresAt": 1764755400000, "refreshToken": "...",
  "user": { "id": "...", "email": "...", "name": "...", "pictureUrl": "...", "googleEmail": "..." } }
```

- `user` and each of its fields can be missing or null. `email` is null for an account made through Telegram.
- Store `accessToken`, `refreshToken`, `accessTokenExpiresAt`, `user.email`, `user.id` in Credential Manager (see spec 08).

### 4.3 Google sign-in (PKCE, loopback)

Source: `Core/Services/GoogleSignIn.swift`, `AuthService.googleGrant`.

1. `GET /api/v1/auth/google/config` → `{"clientId": "..."}`. Any other answer: Google sign-in is not available.
2. Open a loopback listener on `127.0.0.1` on a free port. `redirect_uri` is `http://127.0.0.1:<port>/` (with the trailing slash).
3. Make a PKCE `code_verifier` and its S256 `code_challenge`. Make a random `state` (16 bytes).
4. Open the system browser at `https://accounts.google.com/o/oauth2/v2/auth` with `client_id`, `redirect_uri`, `response_type=code`, `scope=openid email profile`, `code_challenge`, `code_challenge_method=S256`, `state`, `prompt=select_account`. The verifier is 32 random bytes, base64url.
5. Answer only the request that has the correct `state`. Any other request (a favicon, for example) gets 404.
6. `POST /api/v1/auth/google` with `{"code","codeVerifier","redirectUri"}` → token response. 403: Google cannot confirm this address; offer the email code.

- The Mac also shows the link so the user can paste it into any browser, and can cancel the wait.
- Whether the same Google client ID accepts a loopback redirect from Windows is [unverified]. A "Desktop app" OAuth client accepts any loopback port.
- Linking Google to a signed-in account: `POST /api/v1/auth/google/link` (same body, with `Authorization`) → `{"user":{...}}`; 409 = Google account used by another account. `DELETE /api/v1/auth/google/link` unlinks. These are account settings; v1 needs them only if the Account page shows the Google row [unverified scope].

Fixtures: `auth.google.config.response.json`, `auth.google.request.json`.

### 4.4 Refresh, logout, me

| Call | Auth | Body | Response |
|---|---|---|---|
| `POST /api/v1/auth/refresh` | none | `{"refreshToken"}` | token response. 401: sign out and clear all tokens. |
| `POST /api/v1/auth/logout` | Bearer (the token read before local sign-out) | none | ignored. Timeout 10 s. The client clears tokens first, then calls. |
| `GET /api/v1/auth/me` | Bearer | none | `{"user":{...}}` (same user shape). At most once a minute. |

Fixtures: `auth.refresh.request.json`, `auth.me.response.json`.

### 4.5 Other sign-in calls on the Mac (not in v1 unless the Account page needs them)

- `POST /auth/messenger/start` `{"channel":"telegram"}` → `{"loginId","url","expiresAt"}`. The `url` must be `https://t.me/...`. 404: no bot.
- `POST /auth/messenger/verify` `{"loginId","code"}` → token response. 401 `{"reason": "wrong_code" | "not_started" | other}`.
- `POST /auth/email/link/send` `{"email"}` and `POST /auth/email/link/verify` `{"email","otp"}` with Bearer. 409 `email_taken` / `email_already_set`, 422 wrong code, 429.

## 5. Public calls

| Call | Auth | Response | Notes |
|---|---|---|---|
| `GET /api/v1/config` | none | `{"version":1,"messages":{"maintenanceMessage":"..."}}` | Cache 1 hour. Ignore a `version` other than 1. Timeout 10 s. |
| `GET /api/v1/health` | Bearer if signed in | 2xx = OK. Body has `status` and `version` [unverified: seen only in an old backend checkout]. | The Mac uses it for "Test connection" in dev settings. |

Fixtures: `config.response.json`, `health.response.json`.

## 6. Transcription

### 6.1 `POST /api/v1/transcriptions` (one file, one answer)

Source: `CloudTranscriptionService.proxyTranscribe`. Used for dictation and voice translation when the realtime socket is not used, and for short files.

Request: `multipart/form-data`, two parts.

| Part | Headers | Content |
|---|---|---|
| `audio` | `filename="recording.flac"`, `Content-Type: audio/flac` | The Mac converts to 16 kHz mono 16-bit, then FLAC. WAV, M4A, MP3, OGG are also accepted. |
| `config` | `Content-Type: text/plain` | a JSON string (below) |

Config fields:

| Field | Type | When |
|---|---|---|
| `mode` | `"transcribe"` or `"translate"` | always |
| `language_hints` | string[] (ISO 639-1) | when the user has languages |
| `language_hints_strict` | bool | always `true` when hints are present |
| `enable_speaker_diarization` | bool | meetings only |
| `fillerWords` | string[] | dictation with cleanup: the server removes fillers in the same call |
| `translation` | object | `mode: translate` only |
| `translation.type` | `"one_way"` or `"two_way"` | |
| `translation.target_language` | string | `one_way` |
| `translation.language_a`, `translation.language_b` | string | `two_way` |
| `user_context` | object | when the user set vocabulary or a domain |
| `user_context.domain` | string, max 200 chars | |
| `user_context.text` | string, max 3000 chars | for example `Meeting: <title>` |
| `user_context.terms` | string[], max 300 items, 80 chars each | |
| `user_context.translation_terms` | `[{"source","target"}]`, max 200 | only with `translation` |

- `user_context` holds personal words. Never write it to a log.
- For `one_way`, hints are the user hints plus the target language.
- The upload timeout is 20 minutes when the body is larger than 10 MB.
- The Mac skips the call when its speech detector finds no speech in the audio.

Response 200:

```json
{ "text": "...", "tokens": [ { "text", "start_ms", "end_ms", "confidence", "speaker", "language", "translation_status", "source_language" } ] }
```

`speaker`, `language`, `translation_status`, `source_language` can be null. An empty `text` is an error ("empty transcription").

Response 402: `{"error": "...", "usedHours": 2.0, "limitHours": 2.0}`.

Fixtures: `transcriptions.request.config.json` (dictation), `transcriptions.request.config.translate-two-way.json`, `transcriptions.request.config.translate-one-way.json`, `transcriptions.request.config.meeting.json`, `transcriptions.response.json`, `transcriptions.402.response.json`.

### 6.2 `POST /api/v1/transcriptions/clean`

Source: `TranscriptCleanupService`. Bearer. JSON body `{"text", "fillerWords"?}`. Response `{"text", "applied"}`.

- Timeout 3 s. On any failure (no session, offline, non-2xx, timeout, bad shape) use the raw text. Never show an error.
- No retry after 401.

Fixtures: `transcriptions.clean.request.json`, `transcriptions.clean.response.json`.

### 6.3 Async jobs (meetings and long recordings)

Source: `AsyncTranscriptionJobService`, `RecordingQueueService.transcribeViaJobs`. Meeting recording is in v1 (P3), so Windows needs this.

| Call | Body | Response |
|---|---|---|
| `POST /api/v1/jobs` | multipart: `audio` (file) + `config` (JSON text, same fields as 6.1, usually `mode`, hints, `enable_speaker_diarization`, `user_context`) | `{"jobId","status","createdAt"}` |
| `GET /api/v1/jobs/{jobId}/events` | `Accept: text/event-stream` | SSE events, see below |
| `GET /api/v1/jobs/{jobId}` | none | `{"jobId","status","progress","createdAt","updatedAt","result","error"}` |

- SSE events: `event: status` with `data: <status>` or `data: {"status","progress"}`; `event: completed` with the result JSON (or a status object that has `result`); `event: error` with a message. Lines that start with `:` are keep-alive.
- `status` is one of `queued`, `uploading`, `processing`, `finalizing`, `completed`, `error`.
- `result` has `text` and one of `segments`, `tokens` or `words`, plus `insertsSpacesBetweenTokens`. Token time can be `start_ms`/`startMs`/`start_seconds`/`start`.
- When the SSE stream drops, poll `GET /jobs/{id}`. Total wait is at most 2 hours.
- 404 or 410: the job is gone; upload again. A network error keeps the job id; the next try resumes the same job.
- The Mac saves the job id in `processing_queue.json` (spec 08), so a restart resumes it.

Fixtures: `jobs.submit.response.json`, `jobs.status.response.json`, `jobs.events.frames.json`.

## 7. Text translation

`POST /api/v1/translations`, Bearer, JSON, timeout 20 s. Source: `TextTranslationClient` in `Features/TextTranslation/TextTranslationView.swift`.

Request: `{"q": "<text>", "tl": "<target>", "sl": "<source or auto>"}`.

Response 200: `{"sentences": [{"trans": "..."}], "src": "<detected source>"}`. Join all `trans` values. An empty result is an error. 402: quota.

**Doc drift:** `CLAUDE.md` says `GET /api/v1/translations`. The code uses `POST` with a JSON body, so the text never goes into a URL. Follow the code. Fix `CLAUDE.md` in a separate change.

Fixtures: `translations.request.json`, `translations.response.json`.

## 8. Realtime WebSocket `/api/v1/realtime`

Source: `Core/Services/CloudRealtimeService.swift`, `Core/Models/RealtimeTranscription.swift`. Used for dictation, voice translation and live meetings.

### 8.1 Connect

1. Open the WebSocket with the identity headers and `Authorization: Bearer <token>`.
2. If the upgrade fails: 401 → refresh once and connect again; 402 → quota error, no reconnect; 426 → update required, no reconnect.
3. Send the config as the first **text** frame.
4. Wait for `{"type":"proxy_ready"}` for at most 10 s. A frame `{"error":"..."}` before it means the connect failed.
5. Audio captured before the socket is ready is kept in a buffer and sent in order after the config. The Mac sends it before `proxy_ready`; the proxy accepts that.

Config (first text frame):

| Field | Type | Notes |
|---|---|---|
| `audio_format` | `"s16le"` | |
| `sample_rate` | `16000` | |
| `num_channels` | `1` | |
| `enable_speaker_diarization` | bool | `true` for meetings |
| `language_hints`, `language_hints_strict` | as in 6.1 | |
| `translation` | as in 6.1 | voice translation and meeting translation |
| `cleanup.filler_words` | string[] | ask the proxy for a `cleaned` frame at the end |
| `user_context` | as in 6.1 | never logged |

### 8.2 Client frames

| Frame | Kind | Meaning |
|---|---|---|
| config | text | first frame only |
| audio | binary | raw PCM, signed 16-bit little-endian, 16 kHz, mono. No header. The chunk size is not fixed by the protocol [unverified: the Mac capture size per frame was not read; 100 ms = 3200 bytes is a safe choice]. |
| `{"type":"finalize"}` | text | Stop: ask the engine to finish all pending words |
| `""` | text | End of stream. It must be an **empty text** frame. An empty binary frame is audio. |

- Stop sequence: send `{"type":"finalize"}`, wait 350 ms (safe profile) or 0 ms (fast dictation profile), send `""`, then wait for `finished`. Timeout 5 s (safe) or 1.2 s (fast dictation).
- Ping every 30 s.

### 8.3 Server frames

| Frame | Meaning |
|---|---|
| `{"type":"proxy_ready"}` | The proxy connected to the engine. Mark the session as connected. |
| `{"tokens":[...]}` | New tokens. The key can also be `words`. |
| `{"type":"cleaned","text":"..."}` | Cleaned full text, sent just before `finished` when `cleanup` was in the config. After a reconnect it covers only the new socket's audio: do not use it then. |
| `{"finished":true}` | The stream is complete. The key can also be `is_finished`. Can come in the same frame as tokens. |
| `{"error":"..."}` (no `tokens`) | Proxy error. Before `proxy_ready`: connect failed. |
| `{"error_code","error_message"}` | Engine error. Camel-case and `message` are also accepted. |

Token fields (snake or camel case are both accepted by the client): `text`, `is_final`, `speaker`, `start_ms`, `end_ms`, `language`, `source_language`, `translation_status`. `text` can also be `token` or `word`; `speaker` can be `speaker_id` or `speaker_index`.

Special tokens (compare after trim, lowercase):

- `<end>`: the speaker stopped (endpoint). Flush the tokens before it, then mark a segment boundary.
- `<fin>`: the answer to `finalize`.

Translation tokens: `translation_status` is `original` for spoken words and `translation` for translated words. Translated tokens often have no `start_ms`/`end_ms`; take the time of the original tokens before them (`TranslationTimestampBackfill`). The client also treats `translated` and `target` as translation.

Non-final tokens can change. Show them as provisional. Keep only final tokens in the result.

### 8.4 Disconnects

- Close code 1001 (Going Away): the proxy ended the session (8-hour cap or a restart). Save what you have. Show no error. Do not reconnect.
- Other drops: reconnect up to 3 times, after 2 s, 4 s and 8 s. After a reconnect send the config again [unverified: inferred from `connectWebSocket` running the full connect].
- 402 or 426 on a reconnect: stop.

Fixtures: `realtime.dictation.frames.json`, `realtime.translation.frames.json`.

## 9. Usage and billing

### 9.1 `GET /api/v1/usage/me`

Bearer. Response: `{"isWhitelisted","isUnlimited","usedHours","limitHours","remainingHours","usedMs","limitMs","remainingMs"}`. `isUnlimited`, `limit*` and `remaining*` can be null. Unlimited = `isUnlimited == true || isWhitelisted`. Refetch at most once a minute, except after a transcription or a 402. Free limit fallback is 2 hours.

Fixture: `usage.me.response.json`.

### 9.2 Billing

Source: `Core/Services/BillingService.swift`. All Bearer, timeout 20 s.

| Call | Body | Response |
|---|---|---|
| `GET /api/v1/billing/me` | none | billing state |
| `POST /api/v1/billing/sync` | `{}` | billing state (after the user comes back from payment) |
| `POST /api/v1/billing/checkout` | `{"billingInterval":"monthly"|"yearly","language":"UA"|"EN","product"?:"support"|"cloud","paymentMode"?:"one_time"}` | `{"paymentUrl"}` |
| `POST /api/v1/billing/abandon`, `cancel`, `resume` | `{}` (resume adds `language`) | billing state, or `{"paymentUrl"}` for resume |

- Open `paymentUrl` only if it is on the same scheme, host and port as the base URL, has no user info, and its path starts with `/billing/checkout/`.
- Errors: `{"error":"..."}`. 503 with `"Billing is not enabled"`: hide checkout. `"email_required"`: ask the user to add an email (account made through Telegram).
- Billing state fields: `plan`, `status`, `billingInterval`, `activeUntil`, `renewsAt`, `cancelAtPeriodEnd`, `plans[]` (`billingInterval`, `amount`, `currency`, `productName`, `paymentMode`?, `product`?), `pendingOrderReference`, `pendingBillingInterval`, `checkoutAvailable`, `pendingPlan`, `paymentMode`, `oneTimeAnnualPlan`, `supportPlan`, `cloudPlan`, `community` (`eligible`, `url`).

Fixtures: `billing.me.response.json`, `billing.checkout.request.json`, `billing.checkout.response.json`, `billing.error.response.json`.

## 10. Telegram link (P6)

Source: `AuthService.refreshTelegramLink`, `telegramConnectURL`, `unlinkTelegram`. All Bearer.

| Call | Response |
|---|---|
| `GET /api/v1/telegram/link` | `{"linked": true, "username": "..."}`. 404: the server has no bot; hide the row. |
| `POST /api/v1/telegram/link-code` (body `{}`) | `{"url":"https://t.me/..."}`. Open it only if the host is `t.me` and the scheme is `https`. |
| `DELETE /api/v1/telegram/link` | `{"linked": false}` |

Fixtures: `telegram.link.response.json`, `telegram.link-code.response.json`.

## 11. Analytics (opt-in)

Source: `AnalyticsService` in `Core/Services/UsageService.swift`. All Bearer, JSON, timeout 10 s. Best effort: never queue offline, never block work.

| Call | Body | Response |
|---|---|---|
| `GET /api/v1/analytics/consent` | none | `{"enabled","revision","engineTimeVisible"}` |
| `PUT /api/v1/analytics/consent` | `{"enabled": bool}` | same as GET |
| `POST /api/v1/analytics/events` | `{"id","revision","durationMs","mode","scenario","engine"}` | ignored |
| `POST /api/v1/analytics/errors` | `{"id","revision","kind","engine","errorCode","requestId","appVersion"}` | ignored |
| `POST /api/v1/analytics/launches` | `{"id","revision","appSessionId","bootId","previousExit","previousSessionMs","rebootedSinceLast","appVersion","osVersion","arch"}` | ignored |

- Send events only when consent is `enabled` and you have a `revision`.
- `mode` is `local` or `cloud`. `scenario` is `dictation`, `meeting`, `file` or `translation`. `durationMs` is 1 to 86 400 000.
- `engine` uses lowercase `a-z0-9_.:-`, max 64 chars, for example `diduny-cloud`.
- `requestId` and `previousSessionMs` must be present as keys; `null` is allowed.
- `previousExit` is `first_run`, `clean` or `unclean`.
- A 403 on a POST turns analytics off until the next consent read.
- If the user turns sharing off while offline, keep a local "withdrawal" flag and send `PUT` later.

Fixtures: `analytics.consent.response.json`, `analytics.consent.request.json`, `analytics.events.request.json`.

## 12. Calls the Mac makes that v1 does not need

- `GET`/`PUT /api/v1/notifications/prefs` (`{"<kind>": bool}`).
- `POST /api/v1/feature-usage` (`{"appVersion","day","counts":[{"feature","trigger","count"}]}`), controlled by `shareFeatureUsage`.
- Bring-your-own-key provider calls (ElevenLabs) go to the provider, not to the proxy.

## 13. Backend work for Windows (from DECISIONS)

- Read `X-App-Platform`. Keep a minimum version per platform and answer 426 per platform.
- Version strings differ per platform (`v*` Mac, `win-v*` Windows). The backend compares only within one platform.
- Accept `X-OS-Version` values like `10.0.26100`.
- Nothing else in the contract changes for Windows [unverified until the backend team confirms].
