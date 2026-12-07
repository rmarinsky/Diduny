# 12. P7 Calendar, List/Calendar views and library extras (v1.3)

Status: draft written by an agent from the Mac code; Roman to confirm.
Phase: P7 (`specs/00-plan.md`, "P7 Calendar, List/Calendar views and library extras"). Base: branch `claude/windows-p5` at `ff1db02`: P0-P4 implemented in `windows/`, P5 specified in spec 10 (not built yet), P6 not specified yet.
Source of truth: the Mac code at this commit. Mac paths are relative to `Diduny/`, Windows paths to `windows/src/`.
Binding: `../DECISIONS.md`, `windows/AGENTS.md`, `../OPEN-QUESTIONS.md` and the questions of spec 10 (defaults apply until Roman answers).

This spec covers only the gap. It names the Windows types that already exist and must be extended, not rewritten. Specs 03 (meeting), 05 (main window, tray, Recordings v1), 07 (API), 08 (data) and 10 (P5) stay valid. Where this spec changes one of them, it says so.

Conventions (as in specs 01 and 10):

- "Mac:" gives the Mac fact and the Swift source. "Win:" gives the Windows rule.
- [unverified] marks a fact this author could not confirm.
- [no UK string] marks a Mac string with no entry in `Resources/uk.lproj/Localizable.strings`. A proposed UK text follows; Roman approves it (Q66).
- [Win text] marks a string changed for Windows ("Mac" → "PC", "menu bar" → "tray", ⌘ → Ctrl). The Mac string is given next to it.
- [new for Windows] marks behaviour the Mac does not have (the Mac reads calendars through EventKit; Microsoft Graph and Google Calendar are new).

---

## 0. Scope and what already exists

### 0.1 Dependencies on earlier phases

P7 starts after P5 and P6 are merged. It uses:

| From | What P7 uses |
|---|---|
| P3 | `MeetingController`, `MeetingWorkQueue`, `RecordingsLibrary.BeginMeetingRecordingAsync` (join and record) |
| P4 | Recordings list and detail pane, `RecordingPlayer`, `Detail_SaveTxt`, `CompleteTranscription` (versions are already written) |
| P5 (spec 10) | `ITranscriptionEngines` and `sttJobDefault.*` routing (8.4), the Vocabulary page (6), `SpeechUserContext.Current()` (6.3), `ClipboardHistoryStore` and `ClipboardRowText` (15, 16.3), the palette "View All" button (Q23) |
| P6 (not specified yet) | Meeting join detection (closes reminders, 4.6), meeting silence auto-stop on (Q2), speaker labels Me/Others from the tracks file (retranscribe 9.3) |

If a P6 item is missing when P7 starts, the P7 code calls it through a port with a no-op default and the PR lists what is not wired.

### 0.2 Features and status in `windows/src` at the base commit

| Feature id | Status at base | Gap that P7 fills | Section |
|---|---|---|---|
| calendar-connect-ms-google | Missing. No OAuth loopback code: `Session/AuthService.cs` has a `TODO` for Google sign-in; `Native/Security/CredentialSecretStore.cs` stores blobs of at most 2,560 bytes | OAuth client config, MSAL for Microsoft, PKCE loopback for Google, token storage, Graph and Calendar API readers | 1, 2 |
| calendar-select-calendars | Missing | Calendar list, suggested calendars, the picker | 2.5, 3.2 |
| calendar-timeline, calendar-next-meeting-in-tray | Missing. `Native/Shell/TrayIcon.cs` builds a flat Win32 menu (`TrayMenuItem(Id, Text, Enabled)`), no submenus | Submenus, owner-drawn timeline and next-meeting card, agenda rows, tooltip | 5 |
| calendar-agendas-people | Missing | Agenda cleanup, attendee summary, "Show agendas and people" | 2.4, 3.3 |
| calendar-reminder | Missing | Heads-up window, start reminder (full screen or small window), meeting-ended prompt, snooze, lock handling | 4 |
| calendar-join, calendar-join-and-record, calendar-copy-link | Missing | Join decision, browser and app links, link at recording start | 4.4, 4.5 |
| calendar-recording-attach | Data only. `Library/Recording.cs` keeps `calendarMeeting`, `calendarCandidates` as raw `JsonElement` and `calendarLinkDeclined` | Typed `CalendarMeeting`, automatic linker, attach / detach / pick in the detail and the day view | 6 |
| calendar-transcribe-policy | Missing (P5 adds `sttJobDefault.meeting.*`) | Read-only "Transcribe calendar recordings" row, the per-meeting "Change" menu | 4.3, 3.4 |
| settings-meetings | Partly. `Main/Pages/MeetingsPage.cs` is the Recording tab only, with no tab bar | Tabs Calendar / Recording / Notes | 3 |
| recordings-calendar-day-view | Missing. `RecordingsPage.xaml` is a flat list ("the Calendar view is a later phase") | List/Calendar switch, week strip, day timeline, zoom, lanes, drag to attach | 7 |
| recordings-search-filter | Missing | Search field, segments, "More filters" menu | 8.1 |
| recording-organize / recordings-organize | Data only (`Title`, `Description`, `Project`, `Tags`, `People`, `SpeakerNames` round-trip; `UpdateDetails` exists). Title is read-only in the detail (v1 OPEN-QUESTION in `RecordingDetailView.cs`) | Editable title, description, Project and people section | 8.2 |
| recording-trim / recordings-trim | Data only (`AudioTrimRange`, `TrimRange`, `EffectiveDurationSeconds`, `SourceTrimRange` written by `CompleteTranscription`) | Trim editor, range playback, trimmed audio for transcription, stale-version note | 9.1 |
| transcript-versions | Data only (`TranscriptHistory`, `ResolvedTranscriptHistory`). The detail shows the current text only | Version caption, previous versions, older-version banner, language tabs, Translate menu (Q65) | 9.2 |
| recording-retranscribe / recordings-retranscribe | Partly. "Transcribe again" runs the default cloud path (`LiveSources.ProcessAsync`) | Engine chooser (`TranscribeChoice`), "Adds a new version" | 9.3 |
| recording-export-copy / recordings-export-copy | Mostly done. More → "Save transcript as TXT…", Copy, row copy with "Copied" | Save… in the result row, copy and save of the version on screen, row context menu "Copy Text" | 9.4 |
| clipboard-page | Missing (`MainSection.Clipboard` Hidden). P5 builds the store | Page with search, kind filter, day groups, Copy, Delete | 10.1 |
| clipboard-tray-list | Missing | Tray "Clipboard" submenu, `clipboard.menuVisibleRows` row in General (Q25) | 10.2 |
| notes-writers | Missing | Writers: Ollama, LM Studio, OpenAI-compatible server, own API key; CLI writers after a spike (Q61) | 11.2 |
| notes-page | Missing (`MainSection.Notes` Hidden) | Notes page, notes block in the detail, Markdown save | 11.4, 11.5 |
| notes-auto-and-backfill | Missing | Queue, automatic notes, backfill of earlier recordings | 11.6 |
| notes-test-run | Missing | Test run in the Notes tab | 11.7 |

### 0.3 Not in P7

- Overview (`overview-stats`): P8 (00-plan). Spec 09 lists Overview under P7; 00-plan wins.
- Files and links, YouTube, batches, groups: P9. Their segment and filters stay hidden (Q62).
- Calendar read from a browser page: dropped (DECISIONS 7). Skip `Core/Calendar/Browser/*`, `BrowserCalendarSettingsView.swift`, the "Browser" group of the Calendar tab, the string "Last read: %@ · %lld visible rows" and the browser rows of the tray menu.
- Selection mode and multi-delete in Recordings: later (spec 05 3.1).
- Local speaker diarization: deferred by the jury (00-plan). The retranscribe chooser offers speaker labels only where Windows has them (9.3).
- Notes "Diduny cloud" writer: the Mac shows it disabled ("Not available yet."); Windows does the same. There is no notes endpoint in the proxy (spec 07, `shared/api/`).

### 0.4 Release split (00-plan)

- **7a, calendar and views:** sections 1-8 (streams A, B, C).
- **7b, library tools, clipboard and notes:** sections 9-11 (streams D, E).

7a ships only when Roman has registered both OAuth clients (Q51). Before that, every build shows the "not configured" state of 1.3.

---

## 1. OAuth clients and configuration [new for Windows]

The Mac reads calendars through EventKit and has no OAuth client for calendars. Windows reads Microsoft 365 / Outlook.com through Microsoft Graph and Google Calendar through the Calendar API (spec 09). Both need an OAuth client that Roman registers (Q51).

### 1.1 Where the client IDs come from (Q50)

| Value | Build property | DEV override (environment variable, DEV builds only) |
|---|---|---|
| Microsoft application (client) ID | `DidunyMsCalendarClientId` | `DIDUNY_MS_CALENDAR_CLIENT_ID` |
| Google OAuth client ID (Desktop app) | `DidunyGoogleCalendarClientId` | `DIDUNY_GOOGLE_CALENDAR_CLIENT_ID` |
| Google client secret (Desktop app, not confidential, Q52) | `DidunyGoogleCalendarClientSecret` | `DIDUNY_GOOGLE_CALENDAR_CLIENT_SECRET` |

- `Diduny.Win.csproj` turns the three properties into `AssemblyMetadata` items (`Diduny.Calendar.MicrosoftClientId`, `Diduny.Calendar.GoogleClientId`, `Diduny.Calendar.GoogleClientSecret`). Empty when the property is unset.
- CI (`release-windows.yml`) passes them from repository variables `WIN_MS_CALENDAR_CLIENT_ID`, `WIN_GOOGLE_CALENDAR_CLIENT_ID` and the secret `WIN_GOOGLE_CALENDAR_CLIENT_SECRET` with `-p:`. A missing variable gives an empty value, not a failed build.
- Local builds: an optional, gitignored `windows/calendar.local.props` (imported by `Directory.Build.props` when it exists) sets the same properties. Add `calendar.local.props` to `windows/.gitignore`.
- At start, `Services/CalendarClientConfig.cs` (Diduny.Win) reads the metadata. In DEV builds a non-empty environment variable wins. It hands `CalendarOAuthConfig(string? MicrosoftClientId, string? GoogleClientId, string? GoogleClientSecret)` to Core.
- Never log the IDs or the secret. Diagnostics export says only `calendar.microsoft=configured|missing`, `calendar.google=configured|missing`.

### 1.2 Fixed OAuth values

| Provider | Authority / endpoints | Scopes | Redirect |
|---|---|---|---|
| Microsoft | MSAL.NET public client, authority `https://login.microsoftonline.com/common` (work, school and personal accounts) | `Calendars.Read`, `User.Read`, `offline_access` (MSAL adds `openid profile`) | `http://localhost` (MSAL system browser on a loopback port). Register it under "Mobile and desktop applications" |
| Google | `https://accounts.google.com/o/oauth2/v2/auth`, token `https://oauth2.googleapis.com/token`, revoke `https://oauth2.googleapis.com/revoke` | `openid email https://www.googleapis.com/auth/calendar.readonly` (Q68) | `http://127.0.0.1:<port>/` with the trailing slash, as sign-in (spec 07 4.3) |

### 1.3 Dev path without client IDs

- A provider with no client ID is **not configured**. Its Connect button is not shown. In its place the Calendars group shows one row: "Microsoft 365 is not set up in this build." / «Microsoft 365 не налаштовано в цій збірці.» (Google: "Google Calendar is not set up in this build." / «Google Календар не налаштовано в цій збірці.»). [new for Windows]
- Release builds with neither provider configured: the Meetings page has no Calendar tab (it opens on Recording, as today), the tray has no calendar block, reminders never run, the Vocabulary "Meetings" group (3.5) is hidden. The Recordings Calendar view still works with recordings only (7.1).
- Core tests never need real IDs: providers take an `HttpMessageHandler` and a fake authorizer (`ICalendarAuthorizer`, 12.1). The fixtures in `shared/api/calendar/` (2.6) drive them.
- Manual tests before Roman registers: a developer may register a private test app and use the DEV environment variables. Its IDs never go into the repo.

---

## 2. Calendar providers and the connection (calendar-connect-ms-google, calendar-select-calendars, calendar-agendas-people)

Mac: `Core/Calendar/CalendarConnection.swift`, `CalendarMeeting.swift`, `SystemCalendarSource.swift`, `App/AppDelegate+Calendar.swift`. Tests: `CalendarConnectionTests` (15 XCTest), `CalendarMeetingTests` (29 XCTest).

### 2.1 Settings blob (port 1:1, plus accounts)

One JSON value under settings key `calendar.connection.v1` (Mac UserDefaults key). Load only when `version == 1`; otherwise show "The saved calendar connection could not be restored. Connect again." (UK in the Mac file).

| Field | Default | Rule |
|---|---|---|
| `connected` | false | |
| `selected` | [] | provider-prefixed calendar ids (2.3) |
| `displayMinutes` | 60 | snaps to 15 / 60 / 1440; clamp 0...1440 |
| `reminderMinutes` | 5 | snaps to 0 / 1 / 5 / 15 / 60; clamp 0...60 |
| `popup` | false | |
| `fullScreen` | true | `reminderStyle`: fullScreen → full screen, else popup → window, else off |
| `recordOnJoin` | true | |
| `localRecording` | true | retired on the Mac; read and kept, never used |
| `repeatDuringMeeting` | true | |
| `browserBundleID` | null | Win: the `StartMenuInternet` key name of the chosen browser (4.4); null = default browser |
| `openInApps` | false | |
| `hideNames` | false | |
| `showTomorrow` | true | |
| `showWithoutLink` | true | |
| `eventDetails` | true | "Show agendas and people" |
| `ledger` | | reminder history, 24 h |
| `migratedToEarlyReminder` | true on new installs | Mac migration (`reminderMinutes` 0 → 5, `recordOnJoin` = true once) runs only for blobs without it |
| `accounts` [new for Windows] | [] | `[{provider: "microsoft"|"google", accountKey, email, displayName?}]` |

Port `CalendarConfiguration` and its migration with the Mac tests that cover it ("old settings keep their values", "migration to heads-up and record-on-join").

### 2.2 Accounts and tokens

- **Accounts:** any number of Microsoft and Google accounts (Q55). Each account is a group in the picker. `connected` is true while at least one account exists.
- **Microsoft tokens:** MSAL token cache, serialized with `Microsoft.Identity.Client.Extensions.Msal` (`MsalCacheHelper`) to a DPAPI-protected file `<app data>\Calendar\msal.cache` (per channel). Not Credential Manager: an MSAL cache is larger than the 2,560-byte credential blob (Q53). `accountKey` = `IAccount.HomeAccountId.Identifier`.
- **Google tokens:** the refresh token only, in Credential Manager `Diduny/<channel>/calendar.google.<accountKey>.refreshToken`. Access tokens stay in memory. `accountKey` = the id token `sub`; `email` from the id token.
- **Connect (Microsoft):** `AcquireTokenInteractive(scopes).WithUseEmbeddedWebView(false).WithPrompt(Prompt.SelectAccount)`; the window handle of the main window is the parent. Then `GET https://graph.microsoft.com/v1.0/me?$select=displayName,mail,userPrincipalName`.
- **Connect (Google):** the PKCE loopback flow of spec 07 4.3, steps 2-5, with the client ID and scopes of 1.2, plus `access_type=offline` and `prompt=consent select_account` (Google returns a refresh token only with consent). Step 6 changes: the app posts `code`, `code_verifier`, `redirect_uri`, `client_id`, `client_secret`, `grant_type=authorization_code` to the token endpoint itself (Q52). Show the link so the user can paste it into any browser, and a Cancel button, as sign-in does.
- **Shared loopback code:** put the listener, PKCE and `state` check in `Diduny.Win.Core/OAuth/LoopbackAuthorization.cs` so the future Google sign-in (spec 07 4.3) reuses it. Listener: `HttpListener` on `http://127.0.0.1:<free port>/`. The success page text: "You can close this tab and go back to Diduny." / «Можна закрити цю вкладку й повернутися до Diduny.» [new for Windows]. Timeout 5 minutes.
- **Disconnect** (the Mac "Disconnect calendars" resets everything): remove every account (MSAL `RemoveAsync`, Google revoke + credential delete), reset the blob, clear meetings and calendars. A late read after disconnect is dropped (Mac test 15).
- **Remove one account** [new for Windows]: a "Remove" button in the account's picker group; its calendars leave `selected`.

### 2.3 Ids (Q54)

| Field | Microsoft Graph | Google Calendar |
|---|---|---|
| `calendarID` | `ms:<accountKey>:<calendar id>` | `google:<accountKey>:<calendar id>` |
| `id` | `<calendarID>/<seriesMasterId ?? id>/<occurrence>` | `<calendarID>/<recurringEventId ?? id>/<occurrence>` |
| occurrence | epoch seconds of `originalStart` for `type` occurrence or exception, else `single` | epoch seconds of `originalStartTime` when `recurringEventId` is set, else `single` |
| `eventIdentifier` | event `id` | event `id` |

`reminderKey` = `id|startEpoch` and the acknowledgement key `id|startEpoch|url` stay as on the Mac (`CalendarMeeting.swift:37, 64-66`).

### 2.4 Mapping to `CalendarMeeting`

Spec 08 3.1 gives the JSON shape. Add to it: `CalendarAttendee` also has `isOrganizer` and `isCurrentUser` (Mac `CalendarMeeting.swift:4-13`); always write both.

| `CalendarMeeting` | Graph (`/calendars/{id}/calendarView`) | Google (`/calendars/{id}/events`) |
|---|---|---|
| `title` | `subject`; empty → "Untitled event" | `summary`; empty → "Untitled event" |
| `start`, `end` | `start.dateTime`, `end.dateTime` with header `Prefer: outlook.timezone="UTC"` | `start.dateTime` (RFC 3339); all-day `start.date` at local midnight |
| `allDay` | `isAllDay` | `start.date` present |
| `cancelled` | `isCancelled` | `status == "cancelled"` |
| `myResponse` / `declined` | `responseStatus.response`: accepted, organizer → accepted; tentativelyAccepted → tentative; declined; notResponded → pending; none → unknown | the attendee with `self: true`: accepted, tentative, declined, needsAction → pending; no self attendee → accepted |
| `meetingURL` candidates, in order | `onlineMeeting.joinUrl`, `onlineMeetingUrl`, `location.displayName`, body text | `conferenceData.entryPoints[entryPointType=video].uri`, `hangoutLink`, `location`, `description` |
| `notes` | `body.content` with header `Prefer: outlook.body-content-type="text"` | `description` |
| `location` | `location.displayName` | `location` |
| `attendees` | `attendees[]`: `emailAddress.name/address`, `status.response` mapped as above; organizer from `organizer.emailAddress`, merged by email or inserted first | `attendees[]`: `displayName`, `email`, `responseStatus`, `organizer`, `self` |
| `calendarTitle`, `calendarColorRGB` | calendar `name`, `hexColor` (empty → no color) | `summaryOverride ?? summary`, `backgroundColor` |
| `lastModified` | `lastModifiedDateTime` | `updated` |
| skipped | `showAs == "free"` is kept (Mac keeps free events) | `eventType` `workingLocation` and `outOfOffice` are dropped [new for Windows] |

Then apply the Mac rules unchanged (port 1:1 from `CalendarMeeting.swift`, all 29 `CalendarMeetingTests` that are not EventKit-specific):

- `canRemind = !cancelled && !declined && !allDay && end > start`.
- `joinURL(in:)`: link detection (Win: a URL regex instead of `NSDataDetector`; candidates are http(s) tokens), Outlook SafeLinks suffix trim, `isJoinURL` (https only, no user or password, port 443 or none) and the host and path table (Meet, Teams, Zoom, Webex, Slack, FaceTime, Whereby, Chime, Jitsi).
- `cleanedNotes`: tag strip, 6 entities, boilerplate cut ("microsoft teams meeting", "join zoom meeting", "join with google meet", "join on your computer", "-::~:~::~", "click here to join the meeting", rules of 10+ `_ - ─ ━ =`), collapse 3+ newlines.
- "Show agendas and people" off (`eventDetails = false`): `notes`, `location`, `attendees`, `myResponse` set to null; automatic linking is skipped.
- Status line, schedule line, attendee summary, service names, the countdown label ("Now", "12m", "1h 20m"): strings in the Mac file, UK present.

### 2.5 Calendars and the suggested set

| `CalendarInfo` | Graph `GET /me/calendars?$select=id,name,hexColor,canEdit,owner,isDefaultCalendar` | Google `GET /users/me/calendarList` |
|---|---|---|
| title | `name` | `summaryOverride ?? summary` |
| can edit | `canEdit` | `accessRole` is `owner` or `writer` |
| birthday | `name` equals "Birthdays" / «Дні народження» and not `canEdit` [unverified names] | id ends with `#contacts@group.v.calendar.google.com` |
| subscribed | not `canEdit` and `owner.address` differs from the account | id ends with `@group.v.calendar.google.com` and `accessRole == "reader"`, or id contains `#holiday@` |

Suggested (selected after the first connect of an account): not birthday, not subscribed, can edit, title not in the Mac list (birthdays, holidays, дні народження, свята, свята (україна), свята в україні). Detail line per row: "Birthday calendar", "Subscribed calendar", "Read-only calendar", "Editable calendar" (UK in the Mac file). Account labels: "Microsoft 365" / "Google" + the email [new for Windows; Mac labels "iCloud", "Exchange" … are not used].

### 2.6 Reading

| Item | Mac | Win |
|---|---|---|
| Tick | every 15 s | same |
| Re-read | when the last read is ≥ 60 s old | when ≥ 120 s old (Q56), on wake, unlock, network return, a selection change and "Refresh" |
| Fresh snapshot | 0-300 s | same; a stale snapshot gives no current meetings, no reminders, no Join |
| Window | now − 1 day to now + 7 days | same |
| Ranged read (linking) | 365-day chunks | 31-day chunks [new for Windows] |
| Paging | n/a | Graph `$top=100` + `@odata.nextLink`; Google `maxResults=250`, `singleEvents=true`, `orderBy=startTime`, `pageToken` |
| Batching | n/a | Graph `$batch` with up to 20 calendars per request |
| Fields | n/a | Graph `$select=id,subject,start,end,isAllDay,isCancelled,responseStatus,onlineMeeting,onlineMeetingUrl,location,body,attendees,organizer,webLink,lastModifiedDateTime,seriesMasterId,originalStart,type`; Google `fields=` with the fields of 2.4 plus `htmlLink`, `nextPageToken` |

"Open in Calendar" opens `webLink` (Graph) or `htmlLink` (Google) in the default browser. Store it in memory only (not in `CalendarMeeting`, so the JSON shape stays the Mac one).

### 2.7 Errors

| Case | Signal | Text (EN / UK) [new for Windows] |
|---|---|---|
| Company blocks user consent | MSAL `MsalServiceException` with `AADSTS65001`, `AADSTS90094` or `consent_required` | "Your organization must approve Diduny before it can read this calendar. Ask your IT admin." / «Твоя організація має схвалити Diduny, перш ніж він зможе читати цей календар. Звернися до адміністратора.» |
| Token expired or revoked | Graph 401 after a silent refresh; Google `invalid_grant` | "Sign in to %@ again to keep reading this calendar." / «Увійди в %@ ще раз, щоб і далі читати цей календар.» + button "Sign in again" / «Увійти знову» |
| Throttled | Graph 429 / 503 with `Retry-After`; Google 403 `rateLimitExceeded`, 429 | no message; wait `Retry-After` (else 60 s) and keep the last snapshot |
| Network | any `HttpRequestException` | no message on ticks; "Refresh" shows "Calendar access could not be refreshed. Open Calendar settings and try again." (Mac string) |
| Cancelled in the browser | user closed the tab or timeout | no message; Connect button again |

A read failure of one account keeps the other accounts' meetings. Log provider, status code and error code only (no titles, emails, URLs).

### 2.8 Acceptance

- `dotnet test --filter FullyQualifiedName~Calendar` → ported `CalendarMeetingTests` (count in the PR, EventKit drops listed) and the `CalendarConfiguration` tests pass.
- Graph and Google fixture tests (`shared/api/calendar/*.json`: calendars, a recurring Teams event, an all-day event, a declined event, a cancelled occurrence, an event in another time zone, a page with `nextLink`) → the mapped `CalendarMeeting` list equals the expected JSON.
- 00-plan check: Microsoft 365 work account and a Google account → both connect in the system browser; the picker lists their calendars; the suggested set excludes Birthdays and holidays.
- Company tenant with user consent off → the admin message of 2.7; no crash, no retry loop.
- Build with no client IDs → the "not set up" rows of 1.3; with neither ID in Release → no Calendar tab.
- Kill Diduny, relaunch → accounts, selection and reminder history restore without a browser.

---

## 3. Meetings page: tabs and calendar settings (settings-meetings)

Mac: `Features/Settings/MeetingSettingsView.swift`, `Features/Calendar/CalendarSettingsSection.swift`, `Features/Notes/NotesSettingsView.swift`. Screenshot `settings.meetings` (calendar not connected, browser calendar; the Browser group is not ported).

### 3.1 Page

Title "Meetings", subtitle "Calendar, recording and notes for a meeting." Pinned segmented tabs: "Calendar" (default), "Recording", "Notes" (UK in the Mac file). Use `Main/Controls/SegmentedControl.cs`. The existing `MeetingsPage` content becomes the Recording tab unchanged. Without any configured provider (1.3) the Calendar tab is absent and Recording is the default.

### 3.2 Calendar tab, Calendars group

- Not connected: empty state "Connect your calendars" + [Win text] message "Read meetings from Microsoft 365, Outlook.com or Google. Choose which calendars appear in Diduny." / «Читати зустрічі з Microsoft 365, Outlook.com або Google. Вибери, які календарі показувати в Diduny.» (Mac: "Use calendars already connected to this Mac…") and one button per configured provider: "Connect Microsoft 365…" / «Підключити Microsoft 365…», "Connect Google Calendar…" / «Підключити Google Календар…» [new for Windows].
- Consent sheet before the first connect (Mac width 540): three paragraphs, the checkbox "I am allowed to access these calendars and approve ongoing local reading.", Connect (disabled until ticked) and Cancel. Primary button on the left (DECISIONS 11). Text [Win text], Q59:
  1. "Diduny reads your meetings so it can remind you, open the meeting link and name your recordings." / «Diduny читає твої зустрічі, щоб нагадувати, відкривати посилання й називати записи.»
  2. "It reads titles, times, links, places, agendas and people of the calendars you choose. It never changes your calendar." / «Він читає назви, час, посилання, місця, порядок денний і учасників вибраних календарів. Календар він ніколи не змінює.»
  3. "The data stays on this PC. A meeting's title and names go to Diduny Cloud only when that meeting is recorded with the cloud engine." / «Дані лишаються на цьому ПК. Назва зустрічі й імена йдуть у Diduny Cloud лише тоді, коли цю зустріч записують із хмарним рушієм.»
  The Mac sentence "Local transcription is the default for calendar recordings" is dropped: the Mac default is cloud (Q63).
- Connected rows: one row per account "Microsoft 365 · <email>" / "Google · <email>" with caption "%lld selected" and button "Manage calendars…"; "Refresh" with "Refreshing calendars…" or "Last read: %@"; "Add another account" link [new for Windows]; toggle "Show agendas and people".
- Picker (Mac 580×520): title "Choose calendars", subtitle "Only selected calendars appear in meetings and reminders.", groups per account (suggested first, then by title), checkbox + 9 epx color dot + title + detail line, footer "Diduny only reads calendar events.", "Remove account" per group [new], "Disconnect calendars" (destructive) and "Done". The Mac "Internet Accounts…" button is dropped.

### 3.3 Calendar tab, other groups (only when connected)

| Group | Row | Control and values | EN / UK |
|---|---|---|---|
| Reminders [no UK string: «Нагадування»] | Before a meeting | Off / 1 minute before / 5 minutes before (default) / 15 minutes before / 1 hour before | caption "A small window in the middle of the screen with the meeting's details." (UK in the Mac file) |
| | When a meeting starts | Full screen (default) / Small window / Off | |
| | Show again while the meeting is running | switch, on; disabled when the style is Off | [Win text] caption "Until you join or dismiss it, including after the PC wakes or is unlocked. Full-screen reminders can always be dismissed with Esc." (Mac: "…after the Mac wakes… with Escape.") |
| Joining | Open meeting links in | Default browser + installed browsers (4.4) | |
| | Open Zoom and Teams in their apps | switch, off | |
| | Record when I choose Join | switch, on | |
| | Transcribe calendar recordings | read-only value "Local" / "Cloud" / "Record only" + "Open Modes" | caption "Calendar meetings follow Settings › Modes › Meeting." |
| Tray [Win text] (Mac "Menu bar") | Show the next meeting in the tray (Mac "Show next meeting in menu bar") | 15 minutes before / 1 hour before (default) / All day | UK [Win text] «Показувати наступну зустріч у треї» |
| | Show tomorrow's meetings | switch, on | |
| | Show meetings without a link | switch, on | |
| | Hide meeting names | switch, off | [Win text] caption "Hides titles, people and agendas in the tray and reminders, for example while sharing your screen." (Mac "…menu bar…") |

Every change is written at once (the `MeetingsPage` rule).

### 3.4 Recording tab

Unchanged except: group "Engine" row "Meeting engine" [no UK string: «Рушій для зустрічей»], caption "Choose the engine and its details in Modes." [no UK string: «Вибери рушій і його параметри в розділі «Режими».»]. These rows exist in P4 code; add the UK texts.

### 3.5 Vocabulary page, "Meetings" group

Mac `Features/Settings/VocabularySettingsView.swift:157-166`. Toggle "Use meeting title and attendee names from the calendar", hint "The title and names go to Diduny Cloud only for that meeting's recording." Key `speechUsesCalendarContext`, default true (spec 08 9). Hidden when no provider is configured.

Effect (port `SpeechUserContext.current`, Mac `Core/Services/SpeechUserContext.swift:56-68`): when the recording has a linked `CalendarMeeting` and the key is on, `text` = "Meeting: <title>" (not localized) and attendee names (blank or containing "@" dropped) are added to `terms`, within the existing limits. Used by the cloud live session and by queued transcriptions of that recording.

### 3.6 Notes tab

Section 11.3.

### 3.7 Acceptance

- Meetings page → tabs Calendar / Recording / Notes; parity captures vs `settings.meetings` (minus the Browser group, listed as a Windows rule) in 4 captures × 2 scales.
- Change "Before a meeting" to 15 minutes → `calendar.connection.v1` has `reminderMinutes` 15 at once.
- Vocabulary → Meetings toggle off → a linked meeting's realtime `user_context` has no title and no names (contract test against the `realtime` fixture).

---

## 4. Reminders, join and record (calendar-reminder, calendar-join, calendar-join-and-record, calendar-copy-link, calendar-transcribe-policy)

Mac: `Features/Calendar/CalendarReminderController.swift`, `CalendarMeeting.swift:78-123, 201-244, 434-445`, `CalendarConnection.swift:282-370`, `App/AppDelegate+Calendar.swift`.

### 4.1 Two reminders (port 1:1)

- **Heads-up:** `reminderMinutes` before the start (0 = off), once per occurrence, shown from the lead time until 60 s before the start, not if the meeting was acknowledged.
- **Start reminder:** at the start, shown from 5 min before to the start, once per occurrence. With `repeatDuringMeeting`, a running meeting with a link or attendees shows again once per session until joined or dismissed.
- Both need a fresh snapshot and an unlocked session. History keeps 24 h. The start reminder replaces an open heads-up.
- Dismissing the start reminder acknowledges the meeting; dismissing the heads-up only closes it.
- Both redraw every 15 s. The heads-up closes when the meeting starts; the start reminder closes when every shown meeting has ended. Either closes when a fresh read no longer has the meeting, and when P6 join detection sees the user join (detected calls acknowledge meetings running now or starting within 5 min).
- Wake resets the reminder session. Lock pauses reminders; unlock offers them again. Win: `WTSRegisterSessionNotification` (`WTS_SESSION_LOCK` / `WTS_SESSION_UNLOCK`) in `Native/Shell/PowerEvents.cs`; wake from the existing `PowerEvents`.

### 4.2 Windows

| Window | Mac | Win |
|---|---|---|
| Heads-up | 420-wide titled floating panel, height fits, centred on the screen under the mouse, no keyboard focus | WinUI window, 420 epx, topmost, `WS_EX_NOACTIVATE` (reuse `Native/Overlay/NoActivateWindow.cs`), centred on the monitor under the cursor, title "Upcoming meeting", no taskbar button |
| Start, full screen | borderless, `.screenSaver` level, whole screen, follows display changes | borderless topmost window covering the monitor under the cursor (work area + taskbar), follows `WM_DISPLAYCHANGE`. It tries `SetForegroundWindow`; if Windows refuses focus, the keyboard hook treats one Esc as Dismiss while it is visible and swallows that Esc (Q58) |
| Start, small window | 560×620 floating | 560×620 epx topmost window, activates |
| Meeting-ended prompt | 380-wide card top-right, 20 pt from the edge | 380 epx no-activate card, top-right of the primary monitor's work area, 20 epx inset |

Content is the Mac content: color dot, status line, calendar name; title (19 / 22 / 34 epx by window); service icon (Fluent) and schedule line; location; "People" + summary (full view adds "Organized by %@", a grid of up to 16 people with response icons, "(you)", email, "and %lld more"); "Agenda" (2 lines in the heads-up); "Also starting" list. Hide names hides title, people and agenda.

Focus Assist (Do not disturb) does not hide these windows (they are not toasts). Full-screen apps: the full-screen start reminder still shows; that is the Mac behaviour (00-plan risk accepted).

### 4.3 Buttons

- With a link: "Join" (records when `recordOnJoin` is on), "Join and record" (only when `recordOnJoin` is off), "Copy link".
- Without a link: "Record meeting".
- Processing line when `recordOnJoin` is on or there is no link [Win text]: "Records with a live transcript in the cloud" / "Records on this PC · transcribed after the meeting" (Mac "…on this Mac…") / "Records audio only · download a model to transcribe".
- Start reminder only: "Change" menu "On this PC, after the meeting" [Win text] / "Live transcript in the cloud" (disabled when cloud is not possible: signed out or no quota), note "Applies to this meeting only", plus "Download model" (opens Engines → Local models). The choice is a one-meeting override of `sttJobDefault.meeting.calendar` (Mac `RunTimeRouting.swift:122-131`; P5 routing).
- Footer: start reminder "Snooze" (1 minute / 5 minutes) and "Dismiss" (Esc); heads-up "Dismiss" only. Dialog rule: primary on the left.

### 4.4 Join

Guard (port `CalendarConnection.join`): the meeting is in the fresh `currentMeetings` with the same start and URL, the URL passes `isJoinURL` (or record is set and there is no URL); then acknowledge. From the tray with a stale snapshot: refresh first; errors "Calendar access could not be refreshed. Open Calendar settings and try again." and "This meeting changed or is no longer available. Reopen the Diduny menu and select it again." [Win text: "…Reopen the Diduny tray menu…"].

Opening the link (Win `Native/Shell/MeetingLinkLauncher.cs`) [new for Windows]:

1. `openInApps` on: Zoom `/j/<id>` → `zoommtg://zoom.us/join?action=join&confno=<id>[&pwd=]`; Teams → `msteams:` + the rest of the URL (Mac transform, `CalendarMeeting.swift:279-308`). Only when the scheme has a handler (`AssocQueryString(ASSOCSTR_COMMAND)` for `zoommtg` / `msteams` succeeds); else step 2.
2. `browserBundleID` set: run that browser's `shell\open\command` from `HKCU` then `HKLM` `SOFTWARE\Clients\StartMenuInternet\<key>` with the URL as one argument. Failure → step 3.
3. `ShellExecuteEx` on the URL (default browser).

The browser picker lists `StartMenuInternet` keys (display name = the key's default value), sorted by name, "Default browser" first.

Copy link: puts the URL on the clipboard (P5 clipboard history records it as a normal copy).

### 4.5 Join and record (`CalendarJoinDecision`, port 1:1)

| Decision | Behaviour (strings in the Mac file) |
|---|---|
| `openFailed` | "The meeting link could not be opened. Recording has not started." |
| `joinOnly` | link opened, no recording |
| `signInRequired` | no link → open Account; with a link → "The meeting is open. Sign in to Diduny in Account settings before starting a recording." |
| `linkExisting` | a meeting already records → link it; failure: "The current recording could not be linked. An existing meeting link was kept." |
| `recordingUnavailable` | dictation or another task is busy → "The meeting is open. Finish the current recording task before starting another." |
| `startRecording` | `MeetingController` starts with the calendar route (P5 `sttJobDefault.meeting.calendar`, or the reminder override) |

The link is written at recording start: `RecordingsLibrary.UpdateAsync` sets `calendarMeeting` (full copy with attendees). Failure: "Recording started, but the calendar link could not be saved." With no meeting link, a successful start or link also opens Recordings. Messages show as Windows toasts (spec 05 6.4).

Meeting-ended prompt: 60 s after the linked meeting's end, once per recording, not while P6 detection says the call is active. "%@ has ended" / "Diduny is still recording this meeting." with "Keep recording" (Esc) and "Stop recording".

Meeting silence auto-stop (Q2): while the linked event is running, silence never stops the meeting (Mac test "silence stop waits for the meeting"). Port the hold rule into the P3/P6 silence monitor through a `Func<bool> IsCalendarMeetingRunning` port.

### 4.6 Acceptance

- 00-plan check: Teams test event 5 minutes ahead → heads-up at 5 min; start reminder full screen at the start; Join and record opens Teams (app or browser) and starts a meeting row with `calendarMeeting` set.
- Esc on the full-screen reminder → dismissed, also when another app kept focus; the app behind does not receive that Esc.
- Lock the PC across the start, unlock → the start reminder shows once.
- "Open Zoom and Teams in their apps" on, Zoom not installed → the browser opens.
- Snooze 1 minute → shows again 60 s later.
- Dictation running, Join and record → toast "The meeting is open. Finish the current recording task…"; no meeting starts.

---

## 5. Tray: next meeting, timeline and agenda (calendar-timeline, calendar-next-meeting-in-tray)

Mac: `Features/MenuBar/MenuBarContentView.swift:102, 160-253` (`StatusMenuBuilder.calendarItems`), `CalendarSettingsSection.swift:280-400` (`CalendarTimeline`, `NextMeetingCard`, `CalendarMenuLabel`). The Mac menu is not captured (INDEX "tray.menu"); behaviour comes from the code.

### 5.1 Native menu changes (`Native/Shell/TrayIcon.cs`)

Extend `TrayMenuItem` without breaking existing callers: `IReadOnlyList<TrayMenuItem>? Children`, `bool Checked`, `bool Bold`, and `ITrayOwnerDraw? OwnerDraw` (`Measure(dpi) → size`, `Draw(HDC, RECT, dpi, isDarkMenu)`). Children → `CreatePopupMenu` + `MF_POPUP`. Owner draw → `MFT_OWNERDRAW` with `WM_MEASUREITEM` / `WM_DRAWITEM` on the tray's message window. Command ids of child items stay unique (a counter per build).

### 5.2 Menu block (top of the menu, only when connected)

Mac order, then a separator before the recording items:

1. **Timeline** (owner-drawn, Q57): 8-hour window starting 2 h before the current hour, 9 hour ticks; lanes for overlaps (first free lane); width 320 epx, inset 12, height 44 + (lanes − 1) × 17; capsules 14 epx tall, at least 6 wide; past = no fill, grey stroke; current = `BrandAccentDeep`; upcoming = `BrandTintSoft`; now line 2.5 epx. Click → main window, Meetings → Calendar tab (Mac opens the Meetings section). Accessible name "Today's meetings timeline" (`MSAA` name of the item).
2. **Next meeting** (owner-drawn, 320×66 epx): "Now · ends %@" or "Next · <status line>", title (or "Meeting" when names are hidden), schedule line. A Win32 menu item cannot hold a button, so the item itself is the action from 10 min before the start until the end: "Join" (records when `recordOnJoin`) or "Record meeting" without a link; outside that window a click opens the event's submenu actions through its row below.
3. **Day sections:** disabled header "Today (%@)" and, when `showTomorrow`, "Tomorrow (%@)" (abbreviated weekday, day, month). Today keeps ended meetings (disabled); tomorrow lists meetings starting tomorrow. No row limit. Filter by `showWithoutLink`.
4. Empty: disabled "No upcoming meetings".

Rows: "start – end\ttitle" (title cut to 39 + "…" over 40 chars; the tab aligns the titles). Current meeting bold. Tentative / pending: the Mac dotted underline is not possible in a Win32 menu; append " ?" [new for Windows, Q57]. Icons: Fluent glyphs as menu bitmaps (`MIIM_BITMAP`): live (current), video (link), people (no link).

Row submenu: with a link "Join", "Join and record" (only when `recordOnJoin` is off), "Copy meeting link"; without a link "Record meeting"; then "Open in Calendar" (4.4 web link); unless names are hidden, disabled info rows: schedule line, calendar title, location, "Organized by %@", attendee summary, up to 4 agenda lines cut at 60 chars.

### 5.3 Tray tooltip instead of the menu bar label

The Mac shows "title · 12m" next to the icon (`CalendarMenuLabel`). Windows tray icons cannot show text (spec 05 2.1). Win: when the first current meeting starts within `displayMinutes`, the tooltip is "Diduny · <title cut to 32> · <countdown>" ("Meeting" when names are hidden); else the state tooltip of spec 05 2.1. A recording state tooltip wins over the meeting text. Max 127 characters. Update on each 15 s tick.

### 5.4 Acceptance

- 00-plan check: Teams test event 5 minutes ahead → the tray menu shows the timeline, the next-meeting item and a "Today" row; the tooltip reads "Diduny · <title> · 5m".
- 00-plan check: "Hide names" on → tooltip, menu rows, info rows and reminders show no titles, people or agendas.
- Narrator on the tray menu → reads the timeline name and each row.
- 150% and 200% scale, light and dark taskbar → owner-drawn items are sharp and readable (screenshots in the PR).

---

## 6. Recording ↔ event link (calendar-recording-attach)

Mac: `AppDelegate+Calendar.swift:164-217` (`CalendarRecordingLinker`), `CalendarMeeting.swift:399-413` (`match`), `RecordingsLibraryStorage.swift:887-909` (`applyCalendarMatches`), `RecordingDetailView.swift:214-327`, `RecordingsLibraryView+Actions.swift:108-131`.

### 6.1 Typed model

Replace the raw `JsonElement? CalendarMeeting` / `CalendarCandidates` of `Library/Recording.cs` with the contract types (12.1). JSON keys stay the Mac ones; a round-trip test reads `shared/fixtures/recordings_metadata.example.json` (add a linked row and a row with candidates) and writes equal JSON. The display title falls back to the meeting title (Mac `Recording.swift:241`).

### 6.2 Automatic linking (port 1:1)

After each refresh: unlinked, finished, meeting-like recordings, not declined, without candidates; read ±1 h around each (recordings less than 24 h apart share a read). An event fits when overlap ≥ 50 % of the recording or of the event; two fits within 0.2 of each other → candidates. Skipped when "Show agendas and people" is off.

### 6.3 Detail pane, calendar line

| State | Text and actions (strings in the Mac file) |
|---|---|
| Linked | "Event: %@, %@." + "Detach", "Open meeting link" |
| Unlinked, start inside an event | "At the same time: %@." + "Attach" |
| Candidates | "Which meeting was this?" + one button per candidate |
| Connected, nothing | "No calendar event." + "Find one" (reads ±15 min): "No calendar event overlaps this recording." or [Win text] "Diduny couldn't read your calendar. Check calendar access in Settings › Meetings." (Mac "…in System Settings.") |

More menu gains "Detach from event" after "Save transcript as TXT…" (Mac order 9.5). Attach / detach show a banner "Attached to %@." / "Detached from %@." with "Undo"; errors "The calendar link could not be saved." / "The calendar link could not be removed." Detach sets `calendarLinkDeclined = true`. Voice notes can attach; imported files cannot.

### 6.4 Acceptance

- Port the linker and match tests ("recording match and ambiguity", "find-events read failure vs no overlap") → pass.
- 00-plan check: Recordings › Calendar → the join-and-record row sits inside its event; Detach → the row moves beside the event; Undo → back inside.
- A 40-minute recording made without Join during a 30-minute event → linked automatically after the next refresh.

---

## 7. Recordings: List / Calendar switch and day view (recordings-calendar-day-view)

Mac: `Features/RecordingsLibrary/RecordingsDay.swift`, `RecordingsDayView.swift`, `RecordingsLibraryView.swift:38-50, 146-161, 359-364, 439-447`. Tests: `RecordingsDayTests` (33 `@Test`).

### 7.1 Switch

`RecordingsPresentation` `calendar` (default, Q64) / `list`, key `recordingsPresentation`. Segmented control "Calendar or list" (accessible name) with "Calendar" / "List". Search text or a menu filter forces the flat list. Day events are read (midnight to midnight, `ICalendarConnection.ReadMeetingsAsync`) only for the All and Meetings segments; without a connection the day shows recordings only.

### 7.2 Day model (port 1:1 into `Diduny.Win.Core/Library/Day/`)

Port `RecordingsDay` (layout is pure logic) with the 33 tests (drop only the page-width snapshot cases that need SwiftUI; port their numbers as width tests):

- Wall-clock minutes (DST safe). Events = live events + copies stored in linked recordings, deduplicated by `reminderKey`; cancelled and all-day excluded. Linked recordings inside their event (same `reminderKey`, or same `id` with the start inside the event).
- Zoom levels: halfHour (default, 30 min buckets, hour 96 epx), quarterHour (15, 144), tenMinutes (10, 216), fiveMinutes (5, 384), single (none, 576).
- Minimum block 30 epx with a true-span bar; greedy lanes per cluster; min lane width 120 (64 inside an event), gap 4; extra lanes → "+N" menu "%lld more at this time".
- Range from the floor hour of the earliest item (or now) to the ceiling hour of the latest (or now), clamped 0-24; total height = last line + 8.

### 7.3 View (`Diduny.Win/Main/Pages/Recordings/DayView.cs`)

- Week strip: "Previous week" / "Next week" chevrons, seven day buttons (empty days dimmed; first day of week from the app culture [unverified Mac rule], Q69), "Now" with Ctrl+T [Win text] (Mac ⌘T; tooltip "Go to today, at the current time (Ctrl+T)").
- `ScrollViewer` with a `Canvas`. Today scrolls so now is a third down; other days to the first item − 10 min. Now line 2 epx accent with a time capsule, refresh 30 s. Hour labels "H:00".
- Zoom: −/+ buttons ("Zoom out: group notes by half hour" / "Zoom in: smaller groups, down to single notes") and Ctrl + mouse wheel / touchpad pinch (`ManipulationDelta` scale) [Win input].
- Event blocks: 3 epx calendar-color stripe; "not recorded" when nothing is attached; under 260 epx the title sits on top (34 epx), else the title takes 40 % and recordings sit right at their real times. Accessible name "Calendar event: %@".
- Unattached recording blocks: "Attach" (link icon under 170 epx), tooltip "Attach to %@". Drag a recording onto an event attaches; dragging out detaches with the hint "Release to detach from the event". Keyboard path: the block's context menu has "Attach to %@" / "Detach from event" [Win a11y].
- Notes groups "%lld dictations"; open: 8 rows when more than 12, then "%lld more, all of them are in the inspector". Status words: "Needs recovery", "Transcribing", "Failed", "Recording", "Transcript ready", "Not transcribed yet". Empty day: "No recordings or events on this day."
- Click a recording block → the detail pane opens as from the list.

### 7.4 Acceptance

- `dotnet test --filter FullyQualifiedName~RecordingsDay` → ported tests pass (count in the PR, drops listed).
- A day with a 10:00-10:30 event, a linked meeting row and 20 dictations 9:00-12:00 → event block with the row inside, dictations in half-hour groups; zoom in 4 times → single notes.
- DST day (last Sunday of October, Europe/Kyiv) → blocks after 03:00 at their wall-clock times.
- Parity: no Mac capture of the day view exists (INDEX "recordings.detail" not captured); the PR shows captures at 100 % and 150 % for Roman to review.

---

## 8. Search, filters and organize

### 8.1 Search and filters (recordings-search-filter)

Mac: `RecordingsLibraryView.swift:106-167, 417-513`, `Recording.swift:451-482` (`searchableText`), `RecordingsDay.swift:5-29`. Tests: `RecordingsLibraryFilterTests` (13; port the search, has-translation and calendar-filter cases; YouTube, batches and files cases wait for P9).

- Search field, 28 epx, placeholder "Search meetings, people and transcripts" / «Пошук зустрічей, людей і транскриптів», clear button when text is present.
- Match (port `searchableText`): display title, type name, description, source file name, the linked meeting's title, notes, location and calendar title, project, attendee names and emails, tags, people, speaker names, and the text of every transcript version (translations too). Lowercased, fields joined with NUL, plain `Contains` of the trimmed lowercased query. Cache per recording; invalidate on `RecordingsLibrary.Changed`.
- Segments: All / Meetings / Dictations (Усі / Зустрічі / Диктовки). Meetings = meeting + meetingTranslation; Dictations = voice + translation. "Files and links" hidden until P9 (Q62). Under 640 epx the segments collapse into one picker.
- "More filters" menu (filled icon when a filter is on): "Has translation"; when calendars exist, a separator, "All calendars", one toggle per calendar (by `calendarID` of the linked meeting). "YouTube" and "Batches" hidden until P9.
- Empty: "No Results" / «Немає результатів».
- Keyboard: Ctrl+F focuses the search field [Win input]; Esc in the field clears it, a second Esc leaves it.

Acceptance: 00-plan check → a recording found by a word that is only in an older transcript version; a meeting found by an attendee's email; "Has translation" shows voice translations and translated meetings only.

### 8.2 Organize (recording-organize)

Mac: `RecordingOrganizeSection.swift`, `RecordingDetailView.swift:142-174, 290-298`, `RecordingsLibraryStorage.swift:963-1005`.

- Title: editable in the detail header (removes the v1 OPEN-QUESTION in `RecordingDetailView.cs`). Clearing it stores null (the derived name returns). Suggested-name link under the title: "Event title:" or "Suggested from the transcript:" + the name; click applies it.
- Description field "Who was it with? Notes" / «З ким це було? Нотатки» when no event is linked; with an event: More → "Add description" / "Edit description".
- Section "Project and people": Project (placeholder "None"), Tags ("Comma-separated"), People ("Comma-separated"), one row per speaker label ("Name"). Save on Enter or focus loss, only when edited. Storage cleanup: trim, drop blanks, case-insensitive dedupe, empty → null; roll back in memory when the write fails, message "Diduny could not save the change."
- Hidden for read-only rows (rows from the other channel, spec 08).
- Add to `RecordingsLibraryStorage`: `UpdateOrganization(id, project, tags, people, speakerNames)` with the cleanup rules, and tests ported from the Mac storage behaviour.

Acceptance: type tags "a, B, a, ,b" → stored `["a","B"]`; rename then clear → the derived title returns; speaker name "Olena" for "Speaker 1" → transcript lines show "Olena".

---

## 9. Trim, versions, transcribe again, export

### 9.1 Trim (recording-trim)

Mac: `AudioTrimEditorState.swift`, `RecordingTrimEditorView.swift`, `Core/Services/AudioTrimService.swift`, `AudioPlaybackService.swift:26-92`, `RecordingTrimNavigation.swift`. Tests: `AudioTrimEditorTests` 7, `RecordingTrimTests` 5, `RecordingTrimNavigationTests` 3, `AudioPlaybackTrimTests` 1.

- **Non-destructive.** Only `trimRange` is saved; full range → null. The audio file is never written. "Restore original" sets the full range (saved as null), so the file stays byte-identical. Refused while recording, needing recovery or processing. Before the range changes, a legacy single transcript becomes a version (`ResolvedTranscriptHistory`).
- **Editor:** header "Trim recording" / "Select the part to keep"; Preview / Pause (selection only); Undo (Ctrl+Z) and Redo (Ctrl+Y and Ctrl+Shift+Z) [Win text]; "Original hh:mm:ss". No waveform: 68 epx timeline, 33 tick lines, tinted selection, 14 epx handles, labels at 0, ¼, ½, ¾, end. "Start" / "End" fields `hh:mm:ss` or `hh:mm:ss.fff`; invalid: "Enter a valid time within the original recording, with Start before End." "Selected duration"; note "The original is kept. Earlier transcripts remain in history."; buttons "Save" (primary, left; disabled unless changed and valid), "Restore original" (disabled for the full range), "Cancel". Minimum length `min(0.01 s, duration / 2)`. Handles: Left/Right ±1 s, Shift ±10 s [Win a11y; Mac ±1 s accessibility adjust].
- **Unsaved changes:** leaving the editor (list selection, Transcribe, Close) → dialog "Save changes?" / "You changed the recording range." with Save / Discard / Keep editing. Save failure: "The audio range could not be saved. The recording was left unchanged."
- **Entry:** "Trim…" next to the player, only when trimmable and playable.
- **Playback:** `MediaPlaybackItem(source, start, durationLimit)` for the range; the slider spans the selected duration; rows and detail show `EffectiveDurationSeconds`.
- **Transcription input:** Win `Native/Audio/AudioRangeExporter.cs` decodes the stored file (FLAC or WAV) with Media Foundation Source Reader to 16 kHz mono 16-bit PCM, writes `%TEMP%\diduny-trim-<UUID>.wav` for the range in 32,768-frame chunks; the queue deletes it after the job (also on failure). Logs duration only.
- **Stale version note:** when the version on screen has a `sourceTrimRange` different from the current range: "This transcript was created for a different audio range. Its timestamps refer to that version."

Acceptance: 00-plan check → trim, then Restore original → SHA-256 of the audio file equals the value before trim; trim to 0:10-0:20, Transcribe again → new version with `sourceTrimRange` {10, 20}; the old version shows the stale note; ported tests pass (count in the PR).

### 9.2 Transcript versions (transcript-versions)

Mac: `RecordingResultView.swift` (`RecordingVersions`), `Recording.swift:83-126, 273-298`, `RecordingsLibraryStorage.swift:1072-1108`. Tests: `TimedTranscriptRendererTests` 6 (already ported in P4 [unverified count]); version ordering tests to write from `RecordingVersions`.

- Current = newest non-translation version. Translations: only the newest per language, ordered by first creation.
- Caption: "Cloud transcript" / [Win text] "On this PC" / "On this PC, %@" (Mac "On this Mac…"; UK «На цьому ПК», «На цьому ПК, %@»), then the date.
- "Previous versions (%lld)" toggles with "Hide previous versions"; the list marks " (current)". Picking an older one shows the banner "You are reading an earlier version. Copy takes this version." with "Back to current".
- Language tabs when translations exist: "Original" + one per language.
- Translate menu (Q65): section "Text goes to Diduny.", favourite languages (`YourLanguages`), "All languages"; done languages get " (done, redo)". Calls `TranslationClient` (`POST /api/v1/translations`) and stores a `translation` version. Failure: "The transcript could not be translated. Very long transcripts can not be translated yet. The transcript was not changed." Caption "Translated from: %@. %@".

Acceptance: transcribe twice → "Previous versions (1)"; open the old one → banner; Copy copies the old text; Back to current. Translate to English → "English" tab; again → " (done, redo)" and the tab shows the newest.

### 9.3 Transcribe again (recording-retranscribe)

Mac: `TranscribeChoice.swift`, `TranscribeChooserView.swift`, `RecordingDetailView.swift:400-412`. Tests: `TranscribeChoiceTests` 6.

- Heading "Make a transcript" (none yet), "Try again" (after a failure), "Transcribe again" (with Cancel).
- "On this PC" [Win text]: the local models of P5 (Whisper Large v3 Turbo, Whisper Large v3; Parakeet V3 only if it shipped, Q20); each row: downloaded or "needs download". "In the cloud": Diduny Cloud; ElevenLabs only with a key (P5 8.5). Apple Speech is dropped.
- Speaker labels switch: shown for meetings only. Cloud → the `TranscribeDiarize` queue action (exists). Local → shown only when the recording has a tracks file and P6 Me/Others labels exist; otherwise hidden (no local diarization, 0.3). Port the `TranscribeChoice` rules that remain (default model, labels default) and their tests; drop Apple silicon and Apple Speech cases.
- Run button "Transcribe on this PC" / "Transcribe with %@"; in again mode "Adds a new version. Earlier transcripts stay."
- Routing: through `ITranscriptionEngines` (spec 10 17.3) and the existing queue; the result goes to `CompleteTranscription` (a new version).

Acceptance: 00-plan check → Transcribe again adds a version and the previous one reopens from "Previous versions"; offline with Whisper downloaded → a local version.

### 9.4 Export and copy (recording-export-copy)

Mac has TXT only: no md, srt, vtt, json, audio export or share menu. P4 already has More → "Save transcript as TXT…" and Copy. P7 adds:

- Result row "Save…" (save dialog "Save Transcript", file `<display title>.txt`, UTF-8) next to Copy: Mac order "Transcribe again · Translate | Copy · Save…".
- Copy and Save use the version on screen (9.2).
- Row context menu (Mac order): recovery items when needed, separator; "Transcribe" / "Transcribe Again…"; separator; "Copy Text" (only with a transcript); separator; "Delete…". Also Shift+F10 / the Menu key on a row [Win a11y].
- Save error: "Could not save the text file: %@" [no UK string: «Не вдалося зберегти текстовий файл: %@»]; `%@` is the error code only (privacy).
- Copy cleanup: voice, translation and file text cleaned; meeting text raw (Mac `clipboardCopyBehavior`, `Recording.swift:362-369`).

### 9.5 Detail layout after P7

Header: title field, More (Add/Edit description · Save transcript as TXT… · Detach from event · separator · Delete recording…), Close (Esc). Then suggestion line, meta line, calendar line, description. Player + "Trim…". Divider. Scroll: result (or chooser, recovery, progress), notes block (11.5), "Project and people", (P9: YouTube, captions). Inspector widths unchanged (400 / 480 / 560).

---

## 10. Clipboard page and tray list

### 10.1 Clipboard page (clipboard-page)

Mac: `Features/Clipboard/ClipboardView.swift`, `ClipboardPageModel.swift`. Screenshot `settings.clipboard`. Store, capture and row text are P5 (spec 10 15, 16.3).

- `MainSection.Clipboard` → Ready. Title "Clipboard", subtitle "Everything you copied and everything Diduny pasted, so you can bring an earlier one back." Top-right "Settings" opens General (Clipboard group).
- Search row: field "Search the clipboard", placeholder "Search text and apps"; segmented "Show": All / Text / Screenshots / From Diduny (`text`, `image`, `diduny`; `files` only under All).
- Search: trimmed lowercased substring over the full text (or the row title) + caption.
- Day groups, newest first: "Today" / "Yesterday" / short date; heading 18 epx above, 2 below.
- Row: image thumbnail 132×78 (the stored `.thumb.jpg`, never the full image); files: 20×20 shell icon (`SHGetFileInfo`); title one line, max 440 epx (text: first 400 chars, whitespace collapsed; image "Screenshot, W × H" / "Image, W × H"; files "a.pdf" or "%lld files: %@"); caption (16.3 of spec 10); short time on the right.
- Actions: "Copy" → back on the clipboard with capture suspended, label "Copied" 1,200 ms, fixed button width; Delete (trash, accessible name "Delete this item") at once, no confirm.
- Empty: "Nothing here yet. Copy something, or dictate."; filtered: "No results". Retention Never: "Clipboard history is off" + "Turn on in Settings".
- The palette "View All" button (spec 10 Q23) now shows and opens this page.

Acceptance: parity captures vs `settings.clipboard` with the sample fixture (port `ClipboardUITestSample.swift` as a DEV `--ui-testing-clipboard=sample` switch); filter Screenshots → images only; Copy on an older text → clipboard holds it and no new entry appears.

### 10.2 Tray list (clipboard-tray-list)

Mac: `MenuBarContentView.swift:144-149, 373-398`, `ClipboardMenuList.swift`.

- Tray menu item "Clipboard" / «Буфер обміну» with a submenu, placed after "Recordings" (Mac order: Open Diduny, Recordings, Notes, Clipboard).
- Submenu: retention Never → disabled "Clipboard history is off"; empty → disabled "Nothing copied yet"; else the newest `clipboard.menuVisibleRows` entries as rows, a separator, "Show All %lld Items" (opens the page).
- Row text: title (first non-blank line, collapsed, 50 chars + "…") + `\t` + "caption · time" (today short time; earlier "19.11 21:54"). Images: the 36×24 thumbnail as the item bitmap; files: the shell icon; missing files: disabled with "Moved or deleted". [Win: a Win32 menu does not scroll a hosted list; it shows `menuVisibleRows` rows instead of the Mac scrolling list of all entries, Q25.]
- Click: copy back without a new entry (capture suspended), menu closes; no paste.
- General → Clipboard group gains "Items shown in the tray list" [Win text] (Mac "Items shown in the menu bar list"; UK [Win text] «Кількість записів у списку трею»): 5 / 10 / 15 / 20, key `clipboard.menuVisibleRows` (exists from P5, Q25 resolved).

Acceptance: copy 12 items, rows = 10 → the submenu lists 10 + "Show All 12 Items"; click the 5th → it is on the clipboard and history still has 12.

Tray menu "Notes" item (after Recordings, before Clipboard) opens the Notes page (11.4).

---

## 11. Notes

Mac: `Core/Notes/NotesService.swift`, `NotesSettings.swift`, `NotesWriters.swift`, `RecordingNote.swift`, `Features/Notes/NotesSettingsView.swift`, `NotesViews.swift`. Tests: `NotesQueueTests` 10, `NotesStoreTests` 4, `NotesTests` 10. Screenshot `settings.notes` (empty state).

Notes are written on the user's side: a local model server, the user's own AI command-line tool, or the user's own API key. The proxy has no notes endpoint. Spec 08 lists `notes.json` as P6; 00-plan puts notes in P7 (Q67: 00-plan wins).

### 11.1 Store (port 1:1)

`<app data>\notes.json` (per channel): ISO-8601 JSON array, at most one note per recording, written atomically (write temp + `File.Replace`). Unreadable → renamed `notes.unreadable-<epoch>.json`; if the rename fails the store is read-only. Prune notes whose recording is gone, only when the library loaded completely (`RecordingsLibrary.LoadIsComplete`). Note fields: Mac `RecordingNote.swift:5-54` (`additions` survive a rewrite).

### 11.2 Writers (notes-writers)

| Writer | Windows | Call (port 1:1 from `NotesWriters.swift`) |
|---|---|---|
| Ollama | yes | POST `{addr}/api/chat`, `stream:false`, `format:<schema>`, `options:{num_ctx:16384, temperature:0.2}`; models GET `/api/tags`; default `127.0.0.1:11434` |
| LM Studio | yes | POST `{addr}/v1/chat/completions`, `response_format` json_schema strict; models GET `/v1/models`; default `:1234` |
| Other OpenAI-compatible server | yes | same, default `:8080` |
| Own API key: Anthropic / OpenAI / other address | yes (Q60) | Anthropic POST `https://api.anthropic.com/v1/messages`, `max_tokens 16000`, `output_config.format` json_schema, `x-api-key`, `anthropic-version: 2023-06-01`, refusal = error; OpenAI and other through chat completions. Model tiers as the Mac (`claude-sonnet-5-5` / `claude-haiku-5-5` / `claude-opus-5-5`) |
| Claude Code, Codex, Gemini CLI | after a spike (Q61) | Mac flags at `NotesWriters.swift:304-342`; Windows resolves the npm `.cmd` shim to its `node` entry script and runs `node.exe <script> …` with arguments as an argument list (never through `cmd /c`); prompt on stdin [unverified that each CLI reads stdin] |
| Diduny cloud | shown disabled | "Not available yet." |

- Embedding models ("embed" in the name) are dropped from model lists. Timeouts: HTTP POST 1,800 s, GET 5 s; CLI 900 s, then kill the process tree (`Process.Kill(entireProcessTree: true)`) [Win: no SIGTERM step]. Running tools are killed when Diduny exits.
- CLI approval: one-time "Allow %@ to write notes?" tied to the resolved path; keys `notes.approval.<kind>.path` / `.date`.
- API key in Credential Manager `Diduny/<channel>/notes.apiKey` (add to spec 08 10).
- Prompt, schema (`summary`, `points`, `topics`, `decisions`, `actionItems`, `openQuestions`, strict), templates (meeting, oneOnOne, interview, voiceNote, placeholders `{language}`, `{people}`, `{terms}`), the data notice, transcript lines (~30 s, `[mm:ss]` + speaker), 24,000-char parts for local servers with a merge call, the optional check pass (`removedItems`), `unknownNames`: port 1:1 with `NotesTests`.
- Privacy: log writer kind, status code, duration, part count. Never prompt, transcript, model answer or address.

### 11.3 Notes tab of the Meetings page

Mac `NotesSettingsView.swift`. Groups and keys (prefix `notes.`, defaults as the Mac): writer group (`group` off; local `localServer` ollama; subscription `subscriptionTool` claudeCode; cloud = API key `apiProvider` anthropic, `apiAddress`), `address.<kind>`, `model.<kind>`, `tier.<kind>` standard, timing (`meetingTiming2` afterRecording; `voiceTiming2` onRequest; idle = 120 s without input, Win `GetLastInputInfo`), `waitForPower` true (Win `GetSystemPowerStatus.ACLineStatus`), `notify` false (Win: a toast "Notes are ready" + recording title), `meetingTemplate` meeting, `sections` (summary, decisions, actionItems, openQuestions), `language2` same, `length` standard, `terms`, `calendarNames` true, `prompt.<template>`, `check` false, `showTimes` true, `noOwner` writeNoOwner, `markUnknownNames` true, `path.<kind>`. "Earlier recordings" (backfill, 11.6) and "Test run" (11.7) groups.

[Win text]: every "Mac" in Notes strings becomes "PC" ("When the PC is idle", "%@ was not found on this PC.", "%@ is not running on this PC"). The Mac has many Notes strings with no UK entry (queue states, errors, picker labels, template and length names, backfill and test-run lines, the approval dialog). The stream proposes UK for each in the PR as one table (Q66). Examples: "Summary" «Підсумок», "One-on-one" «Розмова віч-на-віч», "Interview" «Інтерв'ю», "Voice note" «Голосова нотатка», "Short" «Коротко», "Standard" «Стандартно», "Detailed" «Детально», "Waiting" «Чекає», "Writing notes" «Пише нотатки», "Notes are ready" «Нотатки готові».

### 11.4 Notes page (notes-page)

`MainSection.Notes` → Ready. Title "Notes"; Settings button → Meetings › Notes. Work strip (running jobs + "Open recording"); backfill bar while it runs. Segmented "Notes | Action items"; search "Search notes" (note text and recording title). Notes tab: 280 epx list (newest recording first; title, date, 2-line summary; waiting or failed backfill rows first) and a detail (title, "Open recording", "Copy", More: Write again, Write again as ▸, Save as Markdown…, Delete the notes; delete without confirm, as the Mac). Action items tab: all action items, open first, checkbox saved to `notes.json`, recording title. Empty states: "No notes yet" + "Choose who writes notes"; "Write notes for %lld meetings" (alert, then Start); "Notes appear here after…". Times are links that play the recording from that point.

Markdown: save dialog, default `<title with "/" → "-">.md` [Win: also replace `\ : * ? " < > |` with "-"], no front matter, Mac section layout (`RecordingNote.swift:74-108`). Copy = the same Markdown without the `#` title.

### 11.5 Notes block in the detail

States Waiting / Writing (part X of Y) / Checking / error + "Try again"; with no note "Write notes" + Template menu. Inserted per 9.5.

### 11.6 Automatic notes and backfill (notes-auto-and-backfill)

Port 1:1 (`NotesService.swift:199-457, 700-750`, `NotesQueueTests` 10): start at launch; check every 60 s and on each completed transcript; qualifying = transcribed or translated, non-empty transcript, no note; automatic only for recordings processed after the kind was turned on (`notes.meetingAutoSince` / `notes.voiceAutoSince`); one job at a time, no duplicates; every job waits while a meeting records; automatic jobs wait for AC power and idle when set; a user job jumps ahead; blocked queue retries every 30 s; changed transcript → run again; automatic failures retry after 5, 10, 20 min, stop after 4 (`notes.automaticFailures`). Backfill: Meetings / Meetings and voice notes; Last 30 days / Last 90 days / All time; Newest / Oldest first; estimate from the last test run; confirm alert; one at a time; pause after 3 failures in a row or a writer change; Pause / Continue / Stop / "Try the failed ones again" / Done; "About X left".

### 11.7 Test run (notes-test-run)

Only for a local or subscription writer. Pick one of the 30 newest transcribed recordings, "Write test notes" (runs the real writer and saves the note to that recording), Cancel while running; "Written in X with Y for a N min recording." + "Open the notes"; stored as `notes.lastRun.<kind>` `{seconds, recordingMinutes, writer, recordingID}`.

### 11.8 Acceptance

- `dotnet test --filter FullyQualifiedName~Notes` → ported 24 tests pass (drops listed: Gemini settings-file case if the CLI is not shipped).
- 00-plan check: one writer (Ollama with a small model, or LM Studio) → "Write notes" on a meeting → a note; Save as Markdown → the `.md` file has the Mac sections.
- Automatic: meeting timing "Right after the recording", record a 2-minute meeting → a note appears without a click; on battery with "wait for power" → it waits.
- Logs after a run → no transcript, prompt or answer text (diagnostics privacy test extended).

---

## 12. Shared contracts and data

### 12.1 Calendar contract (file shared by streams A, B and C)

All three streams add this file **byte-identical**, so the merge is clean. None edits it; a later change is its own PR. Path: `windows/src/Diduny.Win.Core/Calendar/CalendarContracts.cs`.

```csharp
using System.Text.Json.Serialization;

namespace Diduny.Win.Core.Calendar;

// Port of: CalendarAttendee.Response (Diduny/Core/Calendar/CalendarMeeting.swift)
[JsonConverter(typeof(JsonStringEnumConverter<CalendarResponse>))]
public enum CalendarResponse
{
    [JsonStringEnumMemberName("accepted")] Accepted,
    [JsonStringEnumMemberName("declined")] Declined,
    [JsonStringEnumMemberName("tentative")] Tentative,
    [JsonStringEnumMemberName("pending")] Pending,
    [JsonStringEnumMemberName("unknown")] Unknown,
}

// Port of: CalendarAttendee (Diduny/Core/Calendar/CalendarMeeting.swift)
public sealed record CalendarAttendee
{
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("email")] public string? Email { get; init; }
    [JsonPropertyName("response")] public CalendarResponse Response { get; init; } = CalendarResponse.Unknown;
    [JsonPropertyName("isOrganizer")] public bool IsOrganizer { get; init; }
    [JsonPropertyName("isCurrentUser")] public bool IsCurrentUser { get; init; }
}

// Port of: CalendarMeeting (Diduny/Core/Calendar/CalendarMeeting.swift). JSON keys are the Mac Codable keys;
// dates use the recordings_metadata date format (LibraryJson). Always write cancelled, declined and allDay.
public sealed record CalendarMeeting
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("calendarID")] public required string CalendarId { get; init; }
    [JsonPropertyName("title")] public required string Title { get; init; }
    [JsonPropertyName("start")] public required DateTimeOffset Start { get; init; }
    [JsonPropertyName("end")] public required DateTimeOffset End { get; init; }
    [JsonPropertyName("meetingURL")] public string? MeetingUrl { get; init; }
    [JsonPropertyName("cancelled")] public bool Cancelled { get; init; }
    [JsonPropertyName("declined")] public bool Declined { get; init; }
    [JsonPropertyName("allDay")] public bool AllDay { get; init; }
    [JsonPropertyName("notes")] public string? Notes { get; init; }
    [JsonPropertyName("location")] public string? Location { get; init; }
    [JsonPropertyName("attendees")] public IReadOnlyList<CalendarAttendee>? Attendees { get; init; }
    [JsonPropertyName("calendarTitle")] public string? CalendarTitle { get; init; }
    [JsonPropertyName("calendarColorRGB")] public uint? CalendarColorRgb { get; init; }
    [JsonPropertyName("eventIdentifier")] public string? EventIdentifier { get; init; }
    [JsonPropertyName("lastModified")] public DateTimeOffset? LastModified { get; init; }
    [JsonPropertyName("myResponse")] public CalendarResponse? MyResponse { get; init; }
}

public enum CalendarProvider { Microsoft, Google }

public sealed record CalendarAccount(CalendarProvider Provider, string AccountKey, string Email, string? DisplayName);

public sealed record CalendarInfo(string CalendarId, string Title, CalendarAccount Account, uint? ColorRgb, bool CanEdit, bool IsBirthdays, bool IsSubscribed);

public enum CalendarReadError { NotConfigured, Cancelled, SignInAgain, AdminConsentRequired, Throttled, Network, Other }

public sealed class CalendarReadException(CalendarReadError error, TimeSpan? retryAfter = null) : Exception(error.ToString())
{
    public CalendarReadError Error { get; } = error;

    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>One provider (Microsoft Graph or Google Calendar). Throws <see cref="CalendarReadException"/>.</summary>
public interface ICalendarProvider
{
    CalendarProvider Provider { get; }

    bool IsConfigured { get; }

    Task<CalendarAccount> ConnectAsync(CancellationToken cancellationToken);

    Task RemoveAsync(CalendarAccount account, CancellationToken cancellationToken);

    Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CalendarAccount account, CancellationToken cancellationToken);

    Task<IReadOnlyList<CalendarMeeting>> ReadMeetingsAsync(CalendarAccount account, IReadOnlyCollection<string> calendarIds, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);
}

/// <summary>Port of the reading side of CalendarConnection (Diduny/Core/Calendar/CalendarConnection.swift).</summary>
public interface ICalendarConnection
{
    bool IsConnected { get; }

    /// <summary>Meetings of the fresh snapshot (empty when stale), filtered by the selected calendars.</summary>
    IReadOnlyList<CalendarMeeting> CurrentMeetings { get; }

    DateTimeOffset? LastRead { get; }

    event Action? Changed;

    Task<IReadOnlyList<CalendarMeeting>> ReadMeetingsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);
}
```

### 12.2 New settings keys (add to spec 08 9 when this spec is accepted)

`calendar.connection.v1` (with `accounts`), `speechUsesCalendarContext` (exists in spec 08), `recordingsPresentation`, `clipboard.menuVisibleRows` (UI now), all `notes.*` keys of 11.3 and 11.6-11.7.

### 12.3 Files and secrets

| Path | Owner | Notes |
|---|---|---|
| `<app data>\Calendar\msal.cache` | Microsoft provider | DPAPI (current user), per channel (Q53) |
| Credential `Diduny/<channel>/calendar.google.<accountKey>.refreshToken` | Google provider | add to spec 08 10 |
| Credential `Diduny/<channel>/notes.apiKey` | notes | add to spec 08 10 |
| `<app data>\notes.json` | `NotesStore` | per channel |
| `%TEMP%\diduny-trim-<UUID>.wav` | `AudioRangeExporter` | deleted after the job |
| `recordings_metadata.json` | existing | typed `calendarMeeting`, `calendarCandidates`; `calendarLinkDeclined`, `project`, `tags`, `people`, `speakerNames`, `trimRange` now written by the UI; no new field |
| `shared/api/calendar/*.json` | new fixtures | Graph and Google responses (2.8); fake data only |

---

## 13. Open questions (new, with proposed defaults)

Agents build with the default and mark code `// OPEN-QUESTION Qn`. Add these to `OPEN-QUESTIONS.md` when Roman reviews this spec. Q32-Q49 are left for the P6 spec.

| # | Question | Proposed default | Section |
|---|---|---|---|
| Q50 | Where do the calendar OAuth client IDs come from? | Build-time MSBuild properties filled by CI from repository variables/secrets; DEV builds also read environment variables; a provider without an ID is "not set up" and hidden in Release. Alternative: the proxy hands them out like `GET /api/v1/auth/google/config` (no rebuild to rotate; needs a backend PR). | 1.1, 1.3 |
| Q51 | Registration of the OAuth clients (Roman). | **Microsoft:** Microsoft Entra admin center → App registrations → New: name "Diduny", "Accounts in any organizational directory and personal Microsoft accounts", platform "Mobile and desktop applications" with redirect `http://localhost`, "Allow public client flows" = Yes; API permissions (delegated) `Calendars.Read`, `User.Read`, `offline_access`; branding (logo, privacy and terms URLs); Publisher verification with a Microsoft AI Cloud Partner Program ID, so tenants do not show "unverified". **Google:** Google Cloud project → enable Google Calendar API → OAuth consent screen (External, app name, logo, support email, home, privacy and terms pages on a verified domain, scopes `openid`, `email`, `calendar.readonly`, test users while in Testing) → Credentials → OAuth client ID type "Desktop app" → submit for verification (sensitive scope: demo video of the consent and use, privacy policy that names calendar data; weeks). Put the IDs in the CI variables of Q50. Testers use Testing mode (100 test users) until verification ends. | 1, 0.4 |
| Q52 | Google Desktop clients need a client secret at the token call. Embed it, or exchange the code through the backend? | Embed it (Google treats installed-app secrets as non-confidential); PKCE stays on. | 2.2 |
| Q53 | Spec 09 says calendar tokens go to Credential Manager, but an MSAL cache is larger than the 2,560-byte credential blob. | Microsoft: MSAL cache in a DPAPI-protected file per channel. Google: refresh token in Credential Manager. | 2.2 |
| Q54 | Format of the provider-prefixed `calendarID` (spec 09 left it open). | `ms:<accountKey>:<id>` and `google:<accountKey>:<id>`; `accountKey` = MSAL home account id / Google `sub`. | 2.3 |
| Q55 | How many calendar accounts? | Any number of Microsoft and Google accounts at once. | 2.2 |
| Q56 | Read interval. The Mac reads EventKit every 60 s; Graph and Google count requests (Google's default project quota is per day). | Re-read every 120 s plus on wake, unlock, network return and Refresh; freshness 300 s as the Mac; Graph `$batch`. Ask Google for more quota before the 7a release. | 2.6 |
| Q57 | Tray calendar UI: Windows shows no text next to the tray icon, and a Win32 menu cannot host the Mac views. | Tooltip with the next meeting; the timeline and next-meeting card as owner-drawn menu items; agenda rows as text with submenus; " ?" marks tentative meetings. If owner-draw fails parity review, drop the timeline and keep text rows. | 5 |
| Q58 | Windows may refuse focus to the full-screen reminder, so Esc would go to the app behind. | While it is visible, the hook swallows one Esc and dismisses it (it does not count toward Esc ×3). | 4.2 |
| Q59 | Windows consent text (the Mac text names EventKit and "this Mac"). | The three paragraphs of 3.2. | 3.2 |
| Q60 | Notes with the user's own Anthropic / OpenAI key call those vendors directly, against the AGENTS "all cloud calls go through the proxy" rule. | Allowed for the user's own key, as Q19 for ElevenLabs. | 11.2 |
| Q61 | Notes CLI writers (Claude Code, Codex, Gemini) on Windows: npm `.cmd` shims, quoting, and whether the Mac lockdown flags (no tools, read-only sandbox, no MCP) hold on Windows. | Spike in stream E. Ship 7b with local servers and API keys; add each CLI only when the spike shows its lockdown works on Windows; else the row shows "Not available on Windows yet." | 11.2 |
| Q62 | "Files and links" segment, "YouTube" and "Batches" filters before P9. | Hidden until P9. | 8.1 |
| Q63 | The Mac consent text says local transcription is the default for calendar recordings, but the new-install default is cloud. | Windows text drops the sentence; the Mac text gets a separate fix. | 3.2 |
| Q64 | Default Recordings presentation after the update from the P4 list (also without a calendar). | Calendar, as the Mac; the choice is remembered. | 7.1 |
| Q65 | The Translate menu of the result is not named in the 00-plan P7 list. | Ship it with transcript versions (translations are versions). | 9.2 |
| Q66 | Mac strings with no UK entry ("Reminders", "Meeting engine", its caption, "Could not save the text file", most Notes strings). | Use the proposed UK texts in this spec and the stream E table; Roman approves in the PR. | 3, 9.4, 11.3 |
| Q67 | Spec 08 puts `notes.json` in P6; 00-plan puts notes in P7. | P7. | 11 |
| Q68 | Google scope: `calendar.readonly` (spec 09) or the narrower `calendar.events.readonly` + `calendar.calendarlist.readonly`. | `calendar.readonly`: one scope, same verification tier. | 1.2 |
| Q69 | First day of the week in the day view's week strip, and the "Now" key. | First day from the app language's culture (uk: Monday, en-US: Sunday); Ctrl+T. | 7.3 |

---

## 14. Work split for parallel agents

Five streams start from the same base (the P6 integration branch with this spec), each in its own worktree and PR. Agents (spec 10 19): `core-port`, `windows-native-input`, `windows-audio`, `winui-dev`, `parity-reviewer`.

### 14.1 Shared files: touch minimally

| File | Rule |
|---|---|
| `Strings/en-US/Resources.resw`, `Strings/uk-UA/Resources.resw` | Each stream adds keys with its own prefix (`Calendar_`, `Reminder_`, `TrayCal_`, `Recordings_`, `Day_`, `Organize_`, `Trim_`, `Versions_`, `Transcribe_`, `Clipboard_`, `Notes_`), after the last key of the same prefix or at the end. Conflicts: keep both sides. `LocalizationParityTests` pass. |
| `SettingsStore.cs` | Do not edit. Partials: `SettingsStore.Calendar.cs` (A), `SettingsStore.Recordings.cs` (C), `SettingsStore.Notes.cs` (E). |
| `Core/Calendar/CalendarContracts.cs` | Byte-identical in A, B, C (12.1). |
| `Library/Recording.cs` | A only (typed calendar fields, 6.1). Others read through the contract types. |
| `Library/RecordingsLibraryStorage.cs`, `RecordingsLibrary.cs` | Each stream adds its methods in one block marked `// P7 <stream>`: A `ApplyCalendarMatches`, B `LinkCalendarMeeting`, C `UpdateOrganization`, D `UpdateTrimRange`. No reformatting. |
| `Main/Pages/RecordingDetailView.cs` | Each stream adds its block as its own control file under `Main/Pages/Detail/` and one call in `Build`, marked `// P7 <stream>`. D owns the header and result row; C the title field. |
| `Main/Pages/RecordingsPage.xaml(.cs)` | C owns it. D adds only the row context menu items through one method `AddRowMenuItems` C provides. |
| `Native/Shell/TrayIcon.cs` | B owns it (5.1). E uses the new `Children` after B's first commit (cherry-pick). |
| `Services/AppHost.cs` | One wiring block per stream, marked `// P7 <stream>`. `BuildTrayMenu`: B adds the calendar block at the top, E the Notes and Clipboard items after Recordings. |
| `Main/MainSection.cs` | E changes Notes and Clipboard to Ready; nobody else. |
| `Main/Pages/MeetingsPage.cs` | A adds the tab bar and the Calendars group; B the Reminders, Joining and Tray groups; E the Notes tab content (its own file `Main/Pages/NotesSettingsPage.cs`). |
| `Diduny.Win.Native/NativeMethods.txt` | Append lines; union on conflict. |

Merge order into the integration branch: **A → C → D → B → E**. Each later stream merges the earlier ones before its last check. 7a = A + C + B; 7b = D + E.

### 14.2 Stream A: Calendar providers and connection (`core-port` + `winui-dev`)

Owns: `Diduny.Win.Core/OAuth/`, `Diduny.Win.Core/Calendar/` (except the files B and C own below), `Services/CalendarClientConfig.cs`, the csproj metadata items, `calendar.local.props` support, `SettingsStore.Calendar.cs`, typed fields in `Recording.cs`, the Calendar tab bar and Calendars group, consent sheet, picker, `shared/api/calendar/`. Sections 1, 2, 3.1, 3.2, 6.1, 6.2, 12.1.

```
Add CalendarContracts.cs exactly as 12.1 → verify: file byte-identical to the spec block (diff); build passes
Client config (csproj metadata, calendar.local.props, DEV env vars) → verify: Core test: empty values → both providers IsConfigured false; DEV build with env vars → configured; diagnostics shows only configured|missing
Port CalendarMeeting logic (joinURL, isJoinURL, cleanedNotes, status lines, timeline lanes, CalendarJoinDecision, match) → verify: ported CalendarMeetingTests pass (count and EventKit drops in the PR)
Port CalendarConfiguration + migration + connection snapshot/freshness/ledger → verify: ported CalendarConnectionTests that are not EventKit/UI pass
LoopbackAuthorization (PKCE, state, 404 for other requests, timeout) → verify: Core test with a fake browser posting the redirect; wrong state → 404 and still waiting
Google provider (token exchange, refresh, revoke, calendarList, events, paging) → verify: fixture tests map shared/api/calendar/google.* to the expected CalendarMeeting JSON
Microsoft provider (MSAL interactive + silent, DPAPI cache, $batch, paging, consent errors) → verify: fixture tests for graph.*; AADSTS65001 fixture → AdminConsentRequired
Recording.cs typed calendar fields → verify: round-trip test on the extended recordings_metadata.example.json writes equal JSON
Automatic linker → verify: ported match tests; linker test with a fake connection links one row and stores candidates for an ambiguous one
Calendar tab bar, Calendars group, consent, picker → verify: parity captures vs settings.meetings (Browser group listed as Windows rule); manual connect of a Microsoft 365 and a Google test account on Windows 11
```

Depends on: nothing. Publish the contract file and the provider fakes (`FakeCalendarConnection`) early so B and C can use them.

### 14.3 Stream B: Reminders, join, tray and calendar context (`windows-native-input` + `winui-dev` + `core-port`)

Owns: `Diduny.Win.Core/Calendar/Reminders/` (reminder scheduling over `ICalendarConnection`), `Diduny.Win/Calendar/` (heads-up, start reminder, meeting-ended windows), `Native/Shell/MeetingLinkLauncher.cs`, `Native/Shell/TrayIcon.cs`, lock notifications in `PowerEvents.cs`, the Reminders / Joining / Tray groups, the Vocabulary "Meetings" group, `SpeechUserContext` calendar terms, the calendar line in the detail (`Detail/CalendarLineView.cs`), the meeting silence hold port. Sections 3.3-3.5, 4, 5, 6.3.

```
Add CalendarContracts.cs exactly as 12.1 → verify: byte-identical to A's file
Reminder engine (heads-up, start, repeat, snooze, ledger, lock/wake) over a fake connection and clock → verify: ported reminder tests ("heads-up comes once…", "repeat while running, plus snooze", "dismissed meeting not re-offered after wake") pass
Reminder windows (no-activate heads-up, full-screen, small, meeting-ended) + Esc rule (Q58) → verify: 4.6 checks on Windows 11 at 100% and 150%, two monitors
Join flow (decision, MeetingLinkLauncher, link at start, toasts) → verify: controller tests for the six decisions; manual Teams and Zoom joins with apps on and off
TrayIcon submenus + owner draw (first commit, E cherry-picks it) → verify: Native test builds a 3-level menu; screenshot of the menu at 100/150/200% light and dark
Tray calendar block + tooltip + hide names → verify: 5.4 checks
Settings groups + Vocabulary Meetings group + SpeechUserContext terms → verify: contract test: linked meeting → user_context.text "Meeting: <title>" and names in terms; key off → none
Detail calendar line, attach/detach/undo, Find one → verify: 6.4 checks (after A and C merge)
```

Depends on: A for the real connection (fakes before), C for the day-view drag (only the last check).

### 14.4 Stream C: Library views, search and organize (`core-port` + `winui-dev`)

Owns: `Diduny.Win.Core/Library/Day/`, `Diduny.Win.Core/Library/Search/`, `SettingsStore.Recordings.cs`, `Main/Pages/RecordingsPage.xaml(.cs)`, `Main/Pages/Recordings/DayView.cs`, `Detail/OrganizeSection.cs`, the editable title and description, `UpdateOrganization`. Sections 7, 8.

```
Add CalendarContracts.cs exactly as 12.1 → verify: byte-identical to A's file
Port RecordingsDay layout → verify: ported RecordingsDayTests pass (count and drops in the PR)
Port searchableText, segments, filters → verify: ported RecordingsLibraryFilterTests cases (search, has translation, calendar filter) pass
List/Calendar switch, search row, segments, More filters → verify: 8.1 checks; screenshots at 640 and 1280 epx wide
Day view (week strip, canvas, zoom, lanes, now line, drag to attach via fake connection) → verify: 7.4 checks
Editable title, suggestion link, description, Project and people + storage cleanup → verify: 8.2 checks; storage tests pass
```

Depends on: A for real events (fakes before).

### 14.5 Stream D: Trim, versions, transcribe again, export (`windows-audio` + `core-port` + `winui-dev`)

Owns: `Diduny.Win.Core/Library/Trim/` (editor state, range rules), `Native/Audio/AudioRangeExporter.cs`, the queue hook that uses it, `RecordingPlayer` range playback, `Detail/TrimEditorView.cs`, `Detail/ResultView.cs` (versions, tabs, Translate, Copy, Save…), `Detail/TranscribeChooserView.cs`, the header and More menu of the detail, row context menu items, `UpdateTrimRange`. Section 9.

```
Port AudioTrimEditorState + AudioTrimRange rules + RecordingTrimNavigation → verify: AudioTrimEditorTests 7, RecordingTrimNavigationTests 3 and the pure RecordingTrimTests cases pass
UpdateTrimRange in storage (refusals, legacy version) → verify: storage tests; trim + restore leaves the file SHA-256 unchanged
AudioRangeExporter (Media Foundation, FLAC and WAV in, 16 kHz mono WAV out) → verify: Native test: 60 s FLAC, range 10-20 s → 10.00 s ±10 ms WAV; temp file gone after the job
Range playback + trim editor UI + unsaved-changes dialog → verify: 9.1 checks
RecordingVersions + result view (caption, previous versions, banner, tabs, Translate) → verify: version ordering tests; 9.2 checks
Transcribe chooser over ITranscriptionEngines → verify: ported TranscribeChoiceTests that remain; 9.3 checks (cloud and Whisper)
Save…, Copy of the version on screen, row context menu, copy cleanup → verify: 9.4 checks
```

Depends on: P5 engines (`ITranscriptionEngines`). Merges after C (shares the detail and the page).

### 14.6 Stream E: Clipboard page, tray list and notes (`core-port` + `winui-dev`)

Owns: `Main/Pages/ClipboardPage.cs`, `Diduny.Win.Core/Notes/`, `SettingsStore.Notes.cs`, `Main/Pages/NotesPage.cs`, `Main/Pages/NotesSettingsPage.cs`, `Detail/NotesSection.cs`, the Notes and Clipboard tray items, `MainSection` Notes and Clipboard rows, the General "Items shown in the tray list" row. Sections 10, 11.

```
Clipboard page over the P5 store (+ DEV sample fixture) → verify: 10.1 checks; parity captures vs settings.clipboard
Tray Clipboard submenu (after cherry-picking B's TrayIcon commit) + General row → verify: 10.2 checks
Port NotesStore, RecordingNote, Markdown → verify: NotesStoreTests 4 pass; Markdown output equals the Mac fixture
Port prompt, schema, parsing, chunking, check pass → verify: NotesTests pass (CLI parsing cases kept as pure tests)
HTTP writers (Ollama, LM Studio, OpenAI-compatible, Anthropic, OpenAI) → verify: fixture tests with a fake handler; manual run with Ollama on Windows 11
Queue, automatic notes, backfill, test run → verify: NotesQueueTests 10 pass; 11.8 automatic checks
CLI writer spike (Q61) → verify: spike report in the PR: for each CLI, whether the lockdown flags hold on Windows; rows shown or "Not available on Windows yet."
Notes tab, Notes page, detail block, UK table (Q66) → verify: parity captures vs settings.notes; LocalizationParityTests pass
```

Depends on: P5 clipboard store; B's `TrayIcon` commit (tray list only).

### 14.7 Integration and P7 exit

```
Merge A, C, D, B, E in that order → verify: dotnet build and dotnet test of Diduny.Win.sln pass; dotnet format --verify-no-changes passes
Run the 00-plan P7 exit checks on Windows 11 → verify: each check passes; Windows 10 22H2 differences written down
parity-reviewer on Meetings (three tabs), Recordings (list, day view, detail), Clipboard, Notes, tray menu → verify: no blocker or high finding left open
Update spec 08 (sections 3.1 attendee fields, 9 settings, 10 secrets) and OPEN-QUESTIONS.md with sections 12-13 → verify: Roman reviews the doc PR
```
