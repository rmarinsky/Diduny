# User context for cloud speech providers

How Diduny gives a speech provider the person's words (vocabulary, domain, meeting names), and how to add
this for a new provider.

## One source: `SpeechUserContext`

`Diduny/Core/Services/SpeechUserContext.swift` builds the context once, when a session or request starts:

| Field | From | Limit |
|---|---|---|
| `domain` | Settings › Languages › Vocabulary and context | 200 chars |
| `text` | Meeting title (`Meeting: …`), when calendar context is on | 3000 chars |
| `terms` | 1. the person's vocabulary (`SpeechUserContext.vocabularyTerms`: the words in Vocabulary, also `diduny vocabulary accept word`, then the right side of each replacement, so "Сакара → Saqara" adds "Saqara"), 2. built-in names (`ProtectedLexiconService.vocabularyHints`), 3. meeting attendees | 300 terms, 80 chars each |
| `translationTerms` | Glossary, sent only with translation | 200 pairs |

Rules for every provider:

- **Personal data.** Terms, text and attendee names never go to a log. Log only counts and sizes
  (`SpeechUserContext.logSummary(of:)` on the client, `sonioxContextLogFields` on the backend).
- **No secrets leave the Mac.** `SecretFilter` drops every term or glossary pair that looks like an email, API key or
  token, private key, card number, password or random string, and removes such words from `domain` and `text`.
  It runs in `SpeechUserContext.current` and `vocabularyTerms`, so every engine gets the filtered list; vocabulary
  learning skips such words too. A new provider must take its context from these two functions only.
- **Order is priority.** When a provider limit cuts the list, keep the person's words and cut from the end.
- **Session start only.** A word added during a live session is used from the next session.
- **A bias, not a guarantee.** Every provider uses a term only when it fits what it hears. A word that sounds like
  a common word in the spoken language can still come out wrong.
- **Local Whisper** gets the same `vocabularyTerms` in its initial prompt (`WhisperTranscriptionService` →
  `ProtectedLexiconPromptBuilder`, newest first, 32 with the built-in names). It has no domain or meeting fields.

## Writing terms (Soniox and ElevenLabs docs agree)

- Write the term exactly as it must appear: casing is kept (`SIRET`, `Saqara`, `yoy`).
- A few words at most. One form of a word is enough.
- Write it in the script people say it in: an English brand in Latin, a Ukrainian word in Cyrillic.
- Leave out common words and names everyone knows (GitHub, Slack): they only take space.

## Providers

| | Diduny Cloud (Soniox) | ElevenLabs (the person's key) |
|---|---|---|
| Where the mapping lives | Backend: `packages/stt-core/src/soniox-context.ts` `buildSonioxContext`. The client sends `user_context` in the config. | Client: `Core/Providers/ElevenLabs/ElevenLabsBatchService.swift`, `ElevenLabsRealtimeService.swift` |
| Terms | `context.terms` (no count limit) | Batch: `keyterms`, max 1000, ≤50 chars, ≤5 words. Realtime: repeated `keyterms` query items, max 100 and 1000 chars in total |
| Free text | `context.text` | Batch: none. Realtime: `previous_text` with the first audio chunk only |
| Domain | `context.general` `domain` (2–8 short labels, no sentences) | none |
| Glossary | `context.translation_terms` | none |
| Size limit | 8000 tokens for the whole context; we stop at 9000 chars (`MAX_CONTEXT_CHARS`, `fitToLimit`) | as above; over the limit the request is refused |
| Cost | none | Batch keyterms: +20%. We send at most 100, because more bills at least 20 s per request |
| Today | Sent on every path: realtime, POST after Stop, jobs | `ElevenLabsProvider.keyterms`: batch and realtime, 100 terms (realtime also 1000 chars). `previous_text` not used yet |

Provider docs: [Soniox context](https://docs.soniox.com/stt/concepts/context),
[ElevenLabs keyterm prompting](https://elevenlabs.io/docs/eleven-api/guides/how-to/speech-to-text/batch/keyterm-prompting),
[ElevenLabs realtime API](https://elevenlabs.io/docs/api-reference/speech-to-text/v-1-speech-to-text-realtime).

## Adding a provider

1. **Read the provider docs** for: vocabulary or keyterm fields, free-text prompt, limits (count, length, total),
   price impact, how the request is refused when over a limit, and data retention. Add a column to the table above.
2. **Map in one pure function** next to the provider's request builder, for example
   `static func makeRequest(…, userContext: SpeechUserContext)`. Take the fields the provider supports, keep the
   order, cut to its limits from the end, and omit empty fields.
3. **Build the context at session start** with `SpeechUserContext.current(calendarMeeting:)`, as
   `CloudRealtimeService` does, and keep it for reconnects.
4. **Log only `logSummary`**, never the terms.
5. **Test the mapping**: terms reach the request, provider limits cut from the end, an empty context adds nothing,
   translation-only fields go only with translation. See `DidunyTests/SpeechUserContextTests.swift`.
6. **Check by hand**: dictate a sentence with two or three rare words from the vocabulary.
