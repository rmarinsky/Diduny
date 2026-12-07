# shared/api: golden fixtures for the proxy API

These files are the shared contract between the Mac app (`Diduny/`), the Windows app (`windows/`) and the proxy. The spec is `docs/windows-handoff/specs/07-backend-api-contract.md`.

All values are fake. There are no real tokens, emails or account ids. Keep it that way.

## File names

`<endpoint>.<request|response>[.<variant>].json`

- `*.request*.json`: a body that the app sends. For multipart calls, the `config` part.
- `*.response*.json`: a body that the proxy sends.
- `*.frames.json`: an ordered list of frames or events for one session (WebSocket or SSE).
- `common.headers.json`: identity headers for each platform.

A key that starts with `_` (for example `_unverified`) is a note. Tests ignore it.

## What each platform tests

### Requests (the app builds them)

The test builds the request with the real app code and compares it with the fixture as JSON (key order does not matter).

- Mac: `CloudTranscriptionService.makeTranscriptionConfig`, `makeOneWayTranslationConfig`, `makeTwoWayTranslationConfig`, `CloudRealtimeService.makeConnectionConfig`, `TextTranslationClient` body, `SpeechUserContext.payload`.
- Windows: the matching builders in `windows/` with the same inputs.

The inputs for each request fixture are in its values: the language hints, the translation pair and the terms. Use the same inputs on both platforms.

### Responses (the app reads them)

The test decodes each response fixture with the real app models. It checks that decoding succeeds and that the main fields have the expected values.

- Mac: decode with the `Decodable` types (`UsageResponse`, `BillingState`, `RealtimeResponse`, `JobStatusResponse` and others). Many of them are `private`; put the decode check in the same file, or add an `internal` test seam.
- Windows: decode with the `System.Text.Json` models.

### Sessions (`realtime.*.frames.json`, `jobs.events.frames.json`)

Use a fake socket or a fake SSE stream.

1. The test plays the `server` frames to the app's realtime client in order.
2. It records each frame the app sends and compares the `client` frames: the first frame is the config, `finalize` comes before the empty text frame, and the empty frame is text, not binary. Binary frames are compared by count, not by content.
3. It checks the `expected` block: the final text, the text to paste and the segment boundaries.

### Headers

`common.headers.json` lists the header names that each platform must send. The test checks the names and the value format, not the exact values. Windows must send `X-App-Platform: windows`.

## Where the tests run

| Platform | Runner | How it finds the files |
|---|---|---|
| Mac | `DidunyTests` (Swift Testing), `xcodebuild test -scheme "Diduny DEV"` | Add `shared/api` to the test target as a folder reference. Read the files from the test bundle. |
| Windows | `windows/` test project (xUnit) | Copy `shared/api/**` to the test output (`<Content Include="..\..\shared\api\**" CopyToOutputDirectory="PreserveNewest" />`). |
| Proxy (optional) | `bun test` in the backend repo | Validate that real handlers return bodies with the same keys. |

## Rules for changes

- A change to the API changes the fixture first, in the same PR as the code.
- If one platform's test fails after a fixture change, that platform needs the same change before release.
- Do not add a field to a fixture that the client does not read or send. Mark server-only fields with an `_unverified` note.

## Fixtures added in P6 (account extras, spec 11 section 10.5)

Status: pending review by Roman.

| File | Call | Windows test |
|---|---|---|
| `auth.email-link.send.request.json` | `POST /api/v1/auth/email/link/send` body (Bearer); the email trimmed and lower-cased | `AuthServiceTests` |
| `auth.email-link.verify.request.json` | `POST /api/v1/auth/email/link/verify` body (Bearer) | `AuthServiceTests` |
| `auth.email-link.error.response.json` | 409 `email_taken` from send or verify: the email belongs to another account | `AuthServiceTests` |
| `notifications.prefs.request.json` | `PUT /api/v1/notifications/prefs`: only the kind that changed | `NotificationPrefsServiceTests` |
| `notifications.prefs.response.json` | `GET` and `PUT /api/v1/notifications/prefs`: every kind, `{"<kind>": bool}` | `NotificationPrefsServiceTests` |

The Telegram fixtures (`telegram.link.response.json`, `telegram.link-code.response.json`) existed before; `AuthServiceTests` now decodes them too.

## Fixtures added for Windows Google and Telegram sign-in (spec 07 sections 4.3, 4.5)

Status: pending review by Roman. Copied from the Mac `AuthServiceTests` messenger and Google tests.

| File | Call | Windows test |
|---|---|---|
| `auth.messenger.start.request.json` | `POST /api/v1/auth/messenger/start` body | `SignInMethodsAuthServiceTests` |
| `auth.messenger.start.response.json` | its answer: the bot link (`https://t.me/...` only), the login id and its expiry (Unix ms) | `SignInMethodsAuthServiceTests` |
| `auth.messenger.verify.request.json` | `POST /api/v1/auth/messenger/verify` body: the login id and the 6 digits from the bot | `SignInMethodsAuthServiceTests` |
| `auth.messenger.verify.response.json` | its 2xx answer: the token response of an account made through Telegram (`email` null) | `SignInMethodsAuthServiceTests` |
| `auth.messenger.verify.error.response.json` | 401 from verify; `reason` is `wrong_code`, `not_started` or another value (expired) | `SignInMethodsAuthServiceTests` |
| `auth.google.link.response.json` | `POST /api/v1/auth/google/link` answer (Bearer): the user with the linked `googleEmail` | `SignInMethodsAuthServiceTests` |
