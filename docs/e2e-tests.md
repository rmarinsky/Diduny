# E2E Tests

Native e2e tests are opt-in. Default XCTest runs skip these network scenarios.

## Covered opt-in scenarios

- `CloudTranscriptionServiceE2ETests`:
  - native file translation through `/api/v1/transcriptions`
  - owned OTP sign-in through `/api/v1/auth/send-otp` and `/api/v1/auth/verify-otp` with Mailpit
  - rotating-token refresh (`AuthService.refreshTokens`) after OTP sign-in
  - HTTP access-token validation for `/api/v1/translations` (invalid token → 401, valid token → success)
  - realtime WebSocket access-token validation (`/api/v1/realtime`, valid token → proxy_ready, bad token → failure)

## Required environment

`xcodebuild` passes a variable to the test process only with the `TEST_RUNNER_` prefix; the test reads it without the prefix.

```bash
export TEST_RUNNER_DIDUNY_E2E_NATIVE=1
export TEST_RUNNER_DIDUNY_E2E_PROXY_BASE_URL=http://127.0.0.1:3910
export TEST_RUNNER_DIDUNY_E2E_ACCESS_TOKEN="<local Diduny access token>"
export TEST_RUNNER_DIDUNY_E2E_AUDIO_PATH="<path to a short uk speech WAV whose translation is DIDUNY_E2E_EXPECTED_TEXT>"
export TEST_RUNNER_DIDUNY_E2E_EXPECTED_TEXT="Translation test: will it translate?"
export TEST_RUNNER_DIDUNY_E2E_SOURCE_LANGUAGE=uk
export TEST_RUNNER_DIDUNY_E2E_TARGET_LANGUAGE=en
export TEST_RUNNER_DIDUNY_E2E_MAILPIT_URL=http://127.0.0.1:55324
```

Optional override for OTP seed account:

```bash
export TEST_RUNNER_DIDUNY_E2E_OTP_EMAIL="diduny-e2e-auto@example.com"
```

## Build and test commands

The tests save settings (proxy URL, languages) and sign in through `AuthService.shared`. Always pass
`DEV_APP_NAME` and `DEV_BUNDLE_ID`: the tests then run in a host app with its own preferences, Keychain
items and library, never in "Diduny DEV" or "Diduny". In "Diduny DEV" the E2E class skips itself.

Build test bundle:

```bash
xcodebuild \
  -project Diduny.xcodeproj \
  -scheme "Diduny DEV" \
  -configuration Debug \
  -derivedDataPath /tmp/diduny-e2e-derived \
  DEV_APP_NAME="Diduny E2E" \
  DEV_BUNDLE_ID=ua.com.rmarinsky.diduny.dev.e2e \
  CODE_SIGNING_ALLOWED=NO \
  build-for-testing
```

Run only this class:

```bash
xcodebuild \
  -project Diduny.xcodeproj \
  -scheme "Diduny DEV" \
  -configuration Debug \
  -derivedDataPath /tmp/diduny-e2e-derived \
  -destination "platform=macOS" \
  -only-testing:DidunyTests/CloudTranscriptionServiceE2ETests \
  DEV_APP_NAME="Diduny E2E" \
  DEV_BUNDLE_ID=ua.com.rmarinsky.diduny.dev.e2e \
  CODE_SIGNING_ALLOWED=NO \
  test
```
