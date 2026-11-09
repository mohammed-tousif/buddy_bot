# Architecture

## Stack decision

| Option | Verdict |
|---|---|
| **C# / .NET 10 LTS / WPF** (chosen) | Per-pixel transparent layered windows, Win32 interop, mature WASAPI via NAudio, SQLite, Credential Manager. Measured **≈57–65 MB** private memory idle with software rendering. |
| Tauri | Needs WebView2 (a separate multi-process browser engine; typically ≥100 MB across processes) plus Rust audio/WebSocket plumbing. No requirement it meets better. |
| Native C++ | Lowest footprint, but roughly 3× the code for UI, audio, JSON, WebSocket, SQLite bindings and testing. WPF met every target, so the extra cost was not justified. |

Verified against current docs on 2026-10-25: Gemini Live WebSocket endpoint
`wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent?key=…`,
model `gemini-3.8-live`, input 16-bit PCM 16 kHz little-endian, output 16-bit PCM 24 kHz, connections ≈10 min,
audio sessions 15 min without compression, resumption handles valid 2 h, synchronous function calling
([Live API](https://ai.google.dev/gemini-api/docs/live), [API reference](https://ai.google.dev/api/live),
[session management](https://ai.google.dev/gemini-api/docs/live-session), [tools](https://ai.google.dev/gemini-api/docs/live-tools)).
Packages: NAudio 3.3.0 (Wasapi/Core), Microsoft.Data.Sqlite 10.0.13, xunit.v3 4.0.2.

## Projects

```
src/Buddy.Core     UI-free, unit-tested
  Audio/           PCM conversion, streaming resampler, capture pipeline (40 ms chunks), energy VAD,
                   bounded InputQueue (drops oldest audio, never markers), PlaybackBuffer (bounded ring, mute, level)
  Gemini/          ILiveTransport, GeminiLiveTransport (ClientWebSocket), message writer/parser, error mapping,
                   ReconnectPolicy, SimulatedLiveTransport
  Memory/          MemoryStore (SQLite, migrations, FTS5), MemoryService (validation, retrieval, deletion policy),
                   StatementClassifier + SecretDetector, LocalMemoryCommands, MemoryTools (function declarations)
  Conversation/    ConversationController (actor), PetStatus/PetStateDeriver, Persona
  Desktop/         Placement (pure monitor/DPI math)
  Settings/        AppSettings (JSON), CredentialStore (Windows Credential Manager)
src/Buddy.Audio    NAudio WASAPI adapters (microphone, speaker, device catalog) — loaded only when audio is first used
src/Buddy.App      WPF: PetWindow, SpriteAnimator, tray/hotkey/monitor/session interop, Chat/Settings/Memory windows
tests/Buddy.Tests  66 unit tests
tools/             AssetGen (temporary art), LiveCheck (real devices + live Gemini scenarios)
```

There is no DI container: `AppHost` is the composition root and owns every long-lived object.

## Runtime pipeline

```
Microphone (WASAPI shared, 48 kHz float)
  → CapturePipeline: mono → windowed-sinc low-pass + resample → 16 kHz PCM16 → 40 ms chunks
  → InputQueue (≤150 chunks = 6 s; generation counter so mute/clear can't leak racing chunks)
  → pump task → GeminiLiveTransport.SendAudio (realtimeInput.audio, base64)
Gemini → receive loop → bounded event channel → controller actor
  → AudioEvent → PlaybackBuffer (≤60 s ring, 24 kHz) → WasapiSpeaker (Windows converts to the mix format)
  → transcripts → captions / bubble;  toolCall → MemoryService → toolResponse
  → PlaybackBuffer.Level → mouth frame;  PetStatus → animation, badges, tray tooltip
```

**Threading.** `ConversationController` is an actor: public methods post commands to one loop, so the UI thread never
blocks on audio, network or SQLite. Connect, audio upload and event reading are separate tasks that post results back;
results from an old connection are ignored by connection id. The capture callback only touches thread-safe
structures (`InputQueue`, `EnergyVad` on the audio thread).

**Turn handling.** Push-to-talk disables Gemini's automatic VAD and sends `activityStart`/`activityEnd`. Speaking over
Buddy clears playback immediately and drops leftovers until the server's `interrupted`. Turns shorter than 200 ms are
discarded. After a tool response, a `turnComplete` with no output is treated as the end of the function-call turn and
Buddy keeps waiting for the spoken follow-up (found during live testing). A response timeout (20 s) returns to idle.

**Connection lifecycle.** Connections open on demand (push-to-talk, typed text, or detected speech in hands-free) and
close after `IdleDisconnectSeconds` of quiet. Unplanned drops mid-turn reconnect with exponential backoff
(0.5 s → 20 s, 5 attempts) using the latest resumption handle; permanent errors (bad key, unknown model) are not
retried. `goAway` triggers a resumed reconnect at the next quiet moment. Context window compression (sliding window) is
enabled. Errors map to actionable messages: invalid key, model unavailable, quota, network, timeout.

**Hands-free.** Capture uses the Windows communications category (`WithCommunicationsMode`). Locally, an energy VAD
with 320 ms pre-roll and 900 ms hangover only transmits speech and sends `audioStreamEnd` on pauses, so silence is
neither streamed nor billed; detected speech opens the connection. **Echo:** this machine's microphone exposes no
`IAcousticEchoCancellationControl`, so true AEC cannot be claimed. Mitigation is half-duplex: while Buddy is speaking
the VAD threshold is multiplied by `EchoGateFactor` (4×). Headphones are recommended.

**Rendering & idle cost.** Software rendering (measured −26 MB private, no GPU memory, lower CPU for this window),
sprite timer 6 fps idle / 2 fps sleeping / 15 fps speaking, stopped while hidden, collapsed or locked; controller ticker
runs only while a connection or activity exists; secondary windows are created on demand and released on close;
NAudio assemblies load only on first audio use.

## Memory

### Schema (SQLite, `PRAGMA user_version` migrations, WAL, `secure_delete=ON`, 512 KB cache)

| Table | Purpose |
|---|---|
| `profile(key PK, value, source, created_at, updated_at)` | Layer A — fixed keys: `name`, `preferred_name`, `preferred_language`, `response_length`, `companion_name`, `companion_personality` |
| `facts(id, subject, fact_key, value, norm, category, source, status active/superseded, confidence, created_at, updated_at, expires_at, superseded_by)` | Layer B — unique index on `(subject, fact_key, norm) WHERE status='active'` deduplicates; single-valued keys supersede, multi-valued (`interest`, `like`, …) accumulate |
| `facts_fts` (FTS5, porter) + triggers | Topic retrieval without embeddings |
| `recent_turns` (≤12) and `session_summary` (≤600 chars) | Layer C — short-term context |
| `tombstones(subject, fact_key, value_hash, deleted_at)` | Prevents deleted facts returning via stale context |
| `history` | Optional raw archive, **off** by default |
| `usage_log(kind, tokens…)` | `live` (Gemini usage reports), `memory_tool`, `summary_local` recorded separately |

### Capture and validation

The model can only call three narrow functions: `save_memory`, `forget_memory`, `recall_memory`. It never writes SQL;
every statement is parameterized. Every proposal passes `MemoryService` validation:

1. Typed, bounded arguments (value ≤200 chars, quote ≤500, key normalized to snake_case, aliases mapped).
2. `kind` must be a user act (`first_person_statement`, `explicit_request`, `correction`, `temporary`) — the model's
   own guesses have no valid kind.
3. **Evidence:** `user_quote` must match what the user actually said in this turn (input transcription or typed text).
4. **StatementClassifier:** rejects questions, hypotheticals, quoted/reported speech, negations, and values whose
   clause is about another person ("my friend's name is Rahul").
5. Profile routing by the user's words: "call me X" → `preferred_name`, "my name is X" → `name`, spelled-out letters
   accepted.
6. **SecretDetector:** passwords, keys/tokens (e.g. `AIza…`, `sk-…`), Luhn-valid card numbers, IBAN, SSN; values that
   read like prompt instructions are refused.
7. **Tombstones:** a deleted value is only accepted again when the user states it again in the current turn.
8. `AutoSaveMemories=false` → only explicit "remember…" requests.

One model call per turn: the memory operation rides on the normal response (no extra extraction call). If the model
made no memory call, a narrow local rule extractor (name, "call me", response length, "remember that…") runs on the
user's final transcript — no extra cost.

### Retrieval during spoken conversation

* At session setup, a bounded **DATA block** (≤ `MemoryTokenBudget`, default 400 tokens) is placed after the behavior
  rules: profile, up to 5 interests, a few recent facts, the summary and last turns — clearly marked as information,
  never instructions, with angle brackets and quotes neutralized.
* For anything else, Gemini calls `recall_memory(query)`. Live function calling is synchronous, so the model waits for
  the result before it answers; Buddy answers from SQLite (FTS5, ≤5 results, ≤900 chars) in milliseconds.
* The user's input transcription streams in while they speak, so by the time the model decides to call a tool the
  current-turn evidence is normally present; if it is not yet available the save is accepted at confidence 0.7 and
  still classifier-checked.
* After a deletion or UI edit, the live session is marked stale and the next turn starts a **fresh** session (no
  resumption handle) built from the database. Updates made by the model itself are already in its context.
* "What's my name?" and other memory commands work **offline** via `LocalMemoryCommands`.

### Deletion policy

Forgetting (voice or Memory window) hard-deletes the profile entries/facts (active and superseded), writes tombstones,
removes recent turns and history containing the deleted values, discards the rolling summary, and refreshes the live
session. There is no batch re-extraction from old transcripts. "Clear all" requires confirmation from a later user
utterance (voice) or a dialog (UI), then vacuums the file.

### Threat model

Protected: the API key (Credential Manager, DPAPI-backed, per user); logs (no audio, no transcripts, key scrubbing).
Not protected against: malware or other software running as the same Windows user, which can read `memory.db` — the
file is plain SQLite and is documented as such. Memory text injected into prompts is treated as data.

## Screen and knowledge

* `IScreenSource` (Core) is implemented by `ScreenService` (App). Every on-demand capture opens the picker
  (`ScreenPickerWindow`, itself excluded from capture). Capture = `PrintWindow(PW_RENDERFULLCONTENT)` for a window or
  `BitBlt` for a display, downscaled to ≤1600 px JPEG in memory. `CapturePolicy` refuses password managers and
  banking/payment titles on every frame (titles change); a display is refused while any visible window on it is.
* Delivery (verified live): inside the push-to-talk activity (`realtimeInput.video`), as `clientContent` image+text for
  typed questions, or inside the `look_at_screen` tool result. After a screenshot turn the next turn uses a fresh
  session, so old images never linger. Live sharing: ≤1 fps while the user speaks, unchanged frames skipped
  (16×9 thumbnail diff), auto-stop timer, stopped on hide/lock.
* `KnowledgeIndex`: separate `knowledge.db` (FTS5) for one user-chosen folder; allow-listed formats, size cap,
  sensitive-file skip list, secret redaction, incremental by size+mtime. `search_knowledge` returns ≤5 excerpts
  (≤1800 chars).
* `ToolCatalog` declares screen/knowledge tools only when available.

## Desktop integration

* `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`, `WM_MOUSEACTIVATE → MA_NOACTIVATE`, `Topmost`, `ShowActivated=False`.
* Per-pixel alpha: fully transparent pixels click through; a 1/255-alpha backdrop appears only while hovered so the
  hover bar stays reachable.
* Placement in physical pixels (PerMonitorV2 manifest). Saved as monitor id + bounds + relative position; restored to
  the primary monitor's right edge if that monitor is gone; re-checked on `WM_DISPLAYCHANGE`, work-area changes and
  `WM_DPICHANGED`.
* Size 50–200 % via a layout transform, anchored on the sprite centre; dot mode keeps the same anchor.
* Click (no drag) opens `RingMenu`: a separate tiny layered, never-activated window created on demand and closed
  afterwards; items fan out on an arc toward the screen centre when a full circle would not fit.
* Eyes: awake sprites are drawn without eyes; `EyesView` draws glowing eyes on the dark visor live from `BuddyRig`
  (shared with the asset generator): ovals that slide toward the cursor, smiling arcs while speaking or while the
  mouse is on him, dimmed when muted. `EyeTracker` polls the cursor 4×/s when far and ~30×/s within ~300 DIP, re-rendering only on change,
  and stops while asleep, offline, hidden or collapsed. Blinking moved from sprites to the overlay.
* Theme: `Themes/Light.xaml` / `Dark.xaml` + `Controls.xaml` (Fluent-style templates); `ThemeManager` follows the
  Windows app theme (`ImmersiveColorSet`) and sets dark title bars.
* `WDA_EXCLUDEFROMCAPTURE` keeps the pet out of screenshots/recordings/screen sharing.
* Tray icon via `Shell_NotifyIcon` with a native popup menu (re-added on `TaskbarCreated`); global hotkey via
  `RegisterHotKey` + key-state polling for release (no keyboard hook); session lock via WTS notifications;
  single instance via a named mutex + activation event; launch at sign-in via the HKCU Run key.
