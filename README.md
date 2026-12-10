# BuddyBot

BuddyBot is a Windows desktop companion with Gemini Live voice and chat, local memory, searchable notes, and a
mock interview workspace. It runs on your PC and connects directly to Google’s Gemini Live service when you use
live AI. SQLite keeps your profile, memories, and knowledge index on your PC.

![Buddy’s idle, listening, thinking, speaking, sleeping, muted, and offline states](docs/img/states.png)

- [Install on Windows](#install-on-windows)
- [Use BuddyBot](#use-buddybot)
- [Architecture and technology](#architecture-and-technology)
- [Gemini models and APIs](#gemini-models-and-apis)
- [Local storage and database schema](#local-storage-and-database-schema)
- [Configuration and privacy](#configuration-and-privacy)
- [Build, test, and package](#build-test-and-package)
- [Troubleshooting](#troubleshooting)

## Install on Windows

Use **Windows 11 x64** for the documented desktop workflow. Presenter Privacy Mode requires
**Windows 10 version 2004 (build 19041) or later** for full capture exclusion. For Windows 10 installations, also
check [Microsoft's supported Windows versions for .NET 10](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions). Voice use requires a microphone and speakers or
headphones. Live AI requires an internet connection and a Gemini API key. **Simulated mode** works without a key.

### Build and install the version in the repository

1. Clone the repository with Git, or choose **Code → Download ZIP** on
   [GitHub](https://github.com/mohammed-tousif/buddy_bot) and extract the full archive.
2. Open PowerShell in the repository root. For a clone, use the following commands.

   ```powershell
   git clone https://github.com/mohammed-tousif/buddy_bot.git
   Set-Location buddy_bot
   .\Install-Buddy.cmd -FromSource
   ```

   For an extracted repository ZIP, open its root and run just the last command. Use `-FromSource` to build the
   checked-out code, including changes that have reached GitHub's branch but have yet to be packaged as a release.
3. If needed, the installer offers to download the **.NET 10 SDK** for your Windows user. It then restores NuGet
   packages, builds a self-contained Windows x64 package, copies it to
   `%LOCALAPPDATA%\Programs\BuddyBot`, adds a **Buddy** Start menu shortcut, and launches the app.
   The per-user install needs no administrator account. Add `-NoLaunch` to install without opening Buddy.

Running `Install-Buddy.cmd` without `-FromSource` tries the latest matching self-contained GitHub Release first and
falls back to building the checked-out source if the release install fails. See
[bootstrap-install.ps1](scripts/bootstrap-install.ps1) for the exact selection and fallback logic.

### Use a prebuilt package

If [GitHub Releases](https://github.com/mohammed-tousif/buddy_bot/releases) offers a
`BuddyBot-…-win-x64-selfcontained.zip`, extract the entire ZIP. Run `Buddy.exe` from the extracted folder for
portable use, or run the provided `install.ps1` to keep a per-user install and Start menu shortcut. Keep the entire
published folder together. A framework-dependent package needs the **.NET 10 Desktop Runtime** for Windows x64.
Self-contained packages include that runtime.

### First launch

1. Right-click Buddy or its notification-area icon, then select **Settings**.
2. For an offline check, enable **Simulated mode**. For live use, obtain a key in
   [Google AI Studio](https://aistudio.google.com/apikey), enter it in Settings, choose **Save key**, then
   **Test connection**. The test opens a short Live session with the selected model and voice.
3. Hold **Ctrl+Alt+B**, speak, and release to send. Double-click Buddy to type. Use **Mock interview** in the tray
   menu to open the practice workspace.

## Use BuddyBot

| Feature | How to use it |
| --- | --- |
| Desktop companion | Drag Buddy to move it. The app remembers per-monitor placement, adjusts for DPI and monitor changes, and offers size presets and a collapsed dot. The visor follows nearby pointer movement and the animation reflects listening, thinking, speaking, and offline states. |
| Quick controls | Click the pet for the ring menu. Right-click the pet or tray icon for chat, microphone and speaker mute, hands-free, stop response, memory, settings, and quit. Left-click the tray icon to show or hide the pet. |
| Voice and captions | Hold the configurable hotkey or the talk button to capture one turn. Hands-free mode uses local voice-activity detection and an echo gate. A headset helps when using hands-free mode. |
| Typed chat | Double-click Buddy or choose **Type / captions** from the menu. Captions and chat text are selectable. Muting the speaker keeps captions available. |
| Memory | Open **Memory** to inspect, edit, forget, or export saved entries. Ask “What do you remember about me?” to see the local memory behavior. |
| Knowledge folder | Choose a folder in **Settings → Knowledge** and index it. Ask a question about those files. For mock interviews, opt in under **Add context**. |
| Screen context | In the companion, choose a window or display explicitly. **Look at my screen** attaches one frame to the next question. Live sharing sends a changed frame at most once per second while talking and shows a live indicator. The picker is also used when Gemini requests a view. |
| Desktop behavior | Hiding the pet or locking Windows stops companion capture and closes the live session. Idle sessions close after the configured quiet interval. Launch at sign-in is optional and off by default. |

### Mock interviews

Open **Mock interview** from the pet or tray menu. Enter a target role and choose **Mixed**, **Technical**, or
**Behavioral**. **Add context** expands the optional job description and opt-in for the indexed résumé and notes.
The interview teaches and assesses through one question at a time, with follow-ups grounded in the answers.

- **Start speaking** opens the microphone for one answer. The app detects speech locally, starts streaming on
  speech onset, and submits after five seconds of detected silence. Thirty seconds without speech closes the mic.
- **Finish answer now** submits sooner. Choose **Type answer** to open the text field and **Use microphone** to
  return to voice. A muted microphone starts practice in typed mode.
- **Finish and get feedback** returns a strength, an improvement, and a question to retry. After 15 minutes the app
  finishes the current turn and requests feedback. **New practice** starts a fresh session.
- **Window options** contains **Keep on top** and 60–100% opacity. The glass-style interface follows Windows light
  and dark themes and uses normal minimize, maximize, and resize controls. Minimizing or locking Windows cancels an
  active recording.
- Practice uses a separate conversation controller. The companion pauses while practice is active. Practice
  transcripts stay in RAM in BuddyBot, screen sharing is disabled for practice, and memory tools are unavailable.
  In live mode Google receives the answers and selected context. Simulated practice uses scripted captions.

The setup, controls, and session prompts are in
[InterviewWindow.xaml](src/Buddy.App/Windows/InterviewWindow.xaml),
[InterviewWindow.xaml.cs](src/Buddy.App/Windows/InterviewWindow.xaml.cs), and
[MockInterview.cs](src/Buddy.Core/Conversation/MockInterview.cs).

## Architecture and technology

| Project or layer | Technologies | Responsibility |
| --- | --- | --- |
| [Buddy.App](src/Buddy.App/Buddy.App.csproj) | C#, .NET 10, WPF, XAML, Windows APIs | The pet HUD, controls, tray, and companion windows. [AppHost](src/Buddy.App/AppHost.cs) wires them together. [HudWindowBehavior](src/Buddy.App/Interop/HudWindowBehavior.cs) manages native window styles and affinity. [HudMenu](src/Buddy.App/HudMenu.cs) opens HUD commands without activating the window. |
| [Buddy.Core](src/Buddy.Core/Buddy.Core.csproj) | C#, .NET, `System.Text.Json`, WebSockets, Microsoft.Data.Sqlite 10.0.13 | Conversation state, PCM conversion, transport and protocol, tools, memory, indexing, settings, and placement math. |
| [Buddy.Audio](src/Buddy.Audio/Buddy.Audio.csproj) | NAudio Core and Wasapi 3.3.0 | WASAPI microphone, speaker, and endpoint selection. [AudioLoopback](src/Buddy.Audio/AudioLoopback.cs) captures the render endpoint and responds to device changes. |
| Local persistence | SQLite, FTS5, JSON, Windows Credential Manager | Per-user data, full-text search, settings, and credential storage. |
| [Buddy.Tests](tests/Buddy.Tests/Buddy.Tests.csproj) | xUnit v3, Microsoft Testing Platform, fake audio, transport, and time | Protocol, audio, memory, knowledge, placement, controller lifecycle, and mock interview regressions. |
| [Tools](tools) and [scripts](scripts) | .NET console tools, PowerShell, optional Inno Setup | Sprite generation, real-device diagnostics, Gemini probes, publish, installation, and uninstall. |

**Client.** `App.xaml.cs` starts a single per-user desktop instance. `AppHost` loads settings, opens the local
stores, wires services, and translates controller events into WPF updates. The UI sends commands to
[ConversationController](src/Buddy.Core/Conversation/ConversationController.cs), which serializes state changes
through one command loop. Audio callbacks and WebSocket workers operate off the UI thread. The controller opens
connections on demand, bounds buffers, tracks turns, routes tools, reports errors, and closes idle sessions.

**Server.** Google's Gemini Live service is the remote inference server. It accepts configuration and user input
over a TLS WebSocket, performs live transcription and model inference, and streams audio, text transcripts,
tool requests, usage counters, and session lifecycle events. BuddyBot is a desktop executable. Installation
requires no BuddyBot web server, locally hosted REST API, database service, or server port.

```mermaid
sequenceDiagram
    participant UI as Windows UI and audio
    participant Core as Conversation controller
    participant Live as Google Gemini Live
    participant Store as Local SQLite stores
    UI->>Core: Start session and send a turn
    Core->>Live: Open WebSocket and stream input
    opt Session offers a relevant local tool
        Live->>Core: Request a named function
        Core->>Store: Validate and run the permitted operation
        Store-->>Core: Return data
        Core->>Live: Send the bounded tool result
    end
    Live-->>Core: Stream audio, captions, and turn events
    Core-->>UI: Play audio and update the window
```

**Audio pipeline.** WASAPI input is mixed to mono and resampled to 16 kHz signed 16-bit PCM. The
[capture pipeline](src/Buddy.Core/Audio/CapturePipeline.cs) emits 40 ms chunks. The bounded input queue drops old
audio under pressure while retaining turn markers. Returned 24 kHz PCM is queued for playback. Microphone mute
stops capture and discards pending input. Handled connection failures appear as status messages. Reconnect,
session resumption, and server `goAway` handling live in the controller. An incomplete practice turn is cancelled
on connection loss so the candidate can retry.

## Gemini models and APIs

| Model or mode | How BuddyBot uses it |
| --- | --- |
| `gemini-3.8-live` | Default configured model in [AppSettings.cs](src/Buddy.Core/Settings/AppSettings.cs). Handles voice, typed input, speech output, transcripts, and available function calls. The same selected model runs mock interviews with a separate interviewer instruction. |
| `Kore` | Default prebuilt output voice configured in the Live setup message. |
| A different Gemini **Live** model | Set the exact model ID under **Settings**, save, and test the connection. Available models and quotas depend on your Google account and project. Verify a voice turn and any tools you need after changing models. |
| Simulated mode | [SimulatedLiveTransport](src/Buddy.Core/Gemini/SimulatedLiveTransport.cs) returns scripted replies and test events locally. There is no model download or Gemini API call in this mode. |

The client opens
`wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent`.
The per-user API key is read from Windows Credential Manager and sent as a query parameter to Google over TLS.
[GeminiLiveTransport.cs](src/Buddy.Core/Gemini/GeminiLiveTransport.cs) handles the connection, serialized sends,
setup acknowledgement, receive loop, and close. [LiveProtocol.cs](src/Buddy.Core/Gemini/LiveProtocol.cs) writes and
parses the JSON message shapes. [Persona.cs](src/Buddy.Core/Conversation/Persona.cs) composes the companion's
instructions and bounded memory context. [MockInterview.cs](src/Buddy.Core/Conversation/MockInterview.cs) composes
the interview prompt, optional context, and recent in-memory practice turns used after a fresh connection.

| Message | Direction | Role |
| --- | --- | --- |
| `setup`, `setupComplete` | Client → server, then server → client | Selects model and voice, requests audio and transcriptions, sends system instructions and permitted function declarations, configures activity detection, context compression, and optional session resumption. |
| `realtimeInput.text` | Client → server | Sends ordinary typed chat or interview text, including the app's opening and debrief requests. |
| `realtimeInput.audio` | Client → server | Sends base64 16 kHz mono PCM. Explicit turn modes use `activityStart` and `activityEnd`. Hands-free uses automatic activity detection and signals `audioStreamEnd` when appropriate. |
| `realtimeInput.video`, `clientContent` | Client → server | Sends authorized companion screen frames. Typed questions with a frame use a single completed `clientContent` turn containing text and an inline image. |
| `serverContent` | Server → client | Delivers generated audio, input and output transcripts, interruption, generation, and turn-complete events. |
| `toolCall`, `toolResponse`, `toolCallCancellation` | Both directions | Requests a named local function, correlates its result by call ID, and signals cancellation. |
| `sessionResumptionUpdate`, `goAway`, `usageMetadata` | Server → client | Delivers resumption handles, connection shutdown notices, and token usage. Local usage totals are diagnostic information. |

### Model-callable functions

The model requests a function by name. The app validates the request, runs the permitted operation locally, and
returns a bounded result. Function code and SQL stay in the desktop process.
[ToolCatalog.cs](src/Buddy.Core/Gemini/ToolCatalog.cs) selects the session tools and
[MemoryTools.cs](src/Buddy.Core/Memory/MemoryTools.cs) defines the memory arguments.

| Function | Inputs and behavior | Available in |
| --- | --- | --- |
| `save_memory` | `subject`, `key`, `value`, `kind`, and `user_quote`, with optional identity or expiry details. Verifies transcript evidence and applies memory and secret filters. | Companion |
| `recall_memory` | `query`. Looks up matching profile values and stored facts and returns bounded results. | Companion |
| `forget_memory` | `target` and `user_quote`, with key or topic as needed. Clearing all memory requires a separate confirmation. | Companion |
| `search_knowledge` | `query`. Searches local FTS5 and returns short excerpts and relative source paths. | Companion with an index and opted-in practice with an index |
| `look_at_screen` | Optional `reason` for the picker. Returns an image only when the user selects an allowed target, or reports cancellation, failure, or a blocked target. | Companion when screen tools are enabled |

### Other APIs and integrations

| Service or API | Use in the project |
| --- | --- |
| Windows Credential Manager (`CredReadW`, `CredWriteW`, `CredDeleteW`) | Reads, saves, or removes the user's Gemini key. [CredentialStore.cs](src/Buddy.Core/Settings/CredentialStore.cs) |
| Windows Shell, hotkeys, and session notifications | Notification-area icon, global HUD and push-to-talk hotkeys, window placement, sign-in startup, and stopping capture on session lock. [Desktop interop](src/Buddy.App/Interop) |
| NAudio and WASAPI | Captures the selected microphone and plays audio on the selected output device. [WasapiDevices.cs](src/Buddy.Audio/WasapiDevices.cs) |
| Windows graphics and capture APIs | Produce user-approved companion frames in memory. Target filtering checks known sensitive windows. The practice window uses XAML theming and standard Windows opacity controls. [ScreenService.cs](src/Buddy.App/ScreenService.cs) |
| GitHub Releases API | The installer reads `GET /repos/{owner}/{repo}/releases/latest`, downloads the matching release ZIP, and verifies SHA-256 when the release supplies `SHA256SUMS.txt`. |
| Microsoft .NET download and NuGet | The source bootstrap can download the SDK and restore build dependencies. These requests are part of install/build. |

Google's references describe the current provider contract. [Gemini Live WebSocket reference](https://ai.google.dev/api/live) ·
[Gemini Live overview](https://ai.google.dev/gemini-api/docs/live) · [Gemini model catalog](https://ai.google.dev/gemini-api/docs/models)

## Local storage and database schema

The default user data folder is `%LOCALAPPDATA%\BuddyBot`. Set `BUDDY_DATA_DIR` before launching to use a
separate data folder for development or testing. [AppPaths.cs](src/Buddy.Core/Common/AppPaths.cs) defines the
paths, and AppHost opens the databases. BuddyBot creates SQLite files on startup from schema definitions in C#.

| Item | Default location or identifier | Contains |
| --- | --- | --- |
| Memory database | `%LOCALAPPDATA%\BuddyBot\memory.db` | Profile, long-term facts, recent context, optional history, deletion markers, and usage counters. |
| Knowledge database | `%LOCALAPPDATA%\BuddyBot\knowledge.db` | File metadata and locally extracted, searchable excerpts. |
| App settings | `%LOCALAPPDATA%\BuddyBot\settings.json` | Model, voice, audio, behavior, appearance, and selected folder. |
| Diagnostics | `%LOCALAPPDATA%\BuddyBot\logs\buddy.log` and its rotated copy | App events, lifecycle messages, and errors. |
| Gemini API key | Windows Credential Manager entry `BuddyBot:GeminiApiKey` | The key for the current Windows account. |
| Installed executable | `%LOCALAPPDATA%\Programs\BuddyBot\Buddy.exe` | Executable and runtime files installed by the per-user scripts. |

### Memory database

The schema is in the `Migrations` SQL array in [MemoryStore.cs](src/Buddy.Core/Memory/MemoryStore.cs).
Version 1 is applied in a transaction and recorded in `PRAGMA user_version`. Each subsequent migration belongs in
that array. An app version refuses to open a memory schema newer than it understands. Time fields in the memory
schema hold Unix milliseconds.

| Table | Columns and role |
| --- | --- |
| `profile` | `key` (PK), `value`, `source`, `created_at`, `updated_at`. Stores keys such as name, preferred name, language, response length, and companion preferences. |
| `facts` | `id` (PK), `subject`, `fact_key`, `value`, `norm`, `category`, `source`, `status`, `confidence`, `created_at`, `updated_at`, `expires_at`, `superseded_by`. Tracks active, superseded, and expiring facts. A partial unique index deduplicates active facts by subject, key, and normalized value. |
| `facts_fts` | FTS5 over `subject`, `fact_key`, and `value`, backed by `facts.id`. Insert, update, and delete triggers keep it synchronized. |
| `tombstones` | `id` (PK), `subject`, `fact_key`, `value_hash`, `deleted_at`. Indexed lookup helps prevent forgotten values from reappearing through old context. |
| `recent_turns` | `id` (PK), `role`, `text`, `created_at`. Bounded to the latest 12 stored entries when recent context is enabled. |
| `session_summary` | Singleton `id` (PK, always 1), `text`, `updated_at`. Stores a locally assembled summary up to 600 characters. |
| `history` | `id` (PK), `role`, `text`, `created_at`. Optional history retains up to 5,000 entries. |
| `usage_log` | `id` (PK), `kind`, `prompt_tokens`, `response_tokens`, `total_tokens`, `created_at`. Stores usage counters and local tool events. |

[MemoryService.cs](src/Buddy.Core/Memory/MemoryService.cs) validates writes, handles corrections and expiry,
retrieves facts by topic, and builds the companion's memory block within an approximate token budget. Ordinary
history and recent entries are bounded text snippets. Corrections supersede single-valued facts, and forgetting
a value removes relevant recent and historical context. Deletion and export are available in the Memory window.

### Knowledge database

The constructor SQL and indexing code are in [KnowledgeIndex.cs](src/Buddy.Core/Knowledge/KnowledgeIndex.cs).
BuddyBot indexes one user-selected folder. Reindexing compares path, size, and modification time and updates changed
files. Switching folders replaces the index. Supported files include text, Markdown, code, HTML, and DOCX. PDF and
image files are outside the current allowlist. The default indexed-text budget is 50 MiB with a 5 MiB source file cap.
Secret-like filenames, hidden files, and common build directories are skipped. Text is redacted before storage.

| Table | Columns and role |
| --- | --- |
| `meta` | `key` (PK), `value`. Records the folder and indexing status, limits, and timestamps. |
| `files` | `path` (PK), `size`, `mtime`, `bytes`, `indexed_at`. Tracks source metadata and extracted byte counts. |
| `chunks` | FTS5 rows containing an unindexed `path`, unindexed chunk `ordinal`, and searchable `text`. |

Search uses FTS5 tokenization and BM25, with up to five snippets and a default 1,800-character excerpt budget.
This is local full-text retrieval. An opted-in Live session receives matched snippets when Gemini calls the tool.

### Inspect or back up the databases

Close Buddy before copying a database backup. Both stores use SQLite write-ahead logging and secure deletion.
Use the **Memory → Export** action for a readable memory export. To inspect the schema without writing to the
files, use the optional `sqlite3` CLI with the actual data folder.

```powershell
sqlite3 -readonly "$env:LOCALAPPDATA\BuddyBot\memory.db" ".schema"
sqlite3 -readonly "$env:LOCALAPPDATA\BuddyBot\memory.db" "PRAGMA user_version; PRAGMA integrity_check;"
sqlite3 -readonly "$env:LOCALAPPDATA\BuddyBot\knowledge.db" ".schema"
```

## Configuration and privacy

Settings are read at startup and saved to JSON. Use the Settings window for ordinary changes. The defaults are in
[AppSettings.cs](src/Buddy.Core/Settings/AppSettings.cs).

| Settings | Defaults |
| --- | --- |
| Gemini | `Model=gemini-3.8-live`, `Voice=Kore`, `SimulatedMode=false` |
| Voice | `Mode=PushToTalk`, `PushToTalkHotkey=Ctrl+Alt+B`, mic and speaker unmuted, default Windows devices, `CaptureSystemAudio=false` |
| Session | Input and output captions enabled, idle disconnect after 60 seconds, response timeout 20 seconds |
| Screen and knowledge | Screen tool allowed in companion, 10-minute live-share limit, sensitive-window filters enabled, knowledge folder unset, 50 MiB index limit |
| Memory | Automatic memory and recent context enabled, history disabled, approximate 400-token memory context budget |
| Desktop | Launch at sign-in off, software rendering, 100% pet size, pet expanded, saved placement per display, `contentProtection=true` |

**Floating HUD.** Press **Ctrl+Shift+H** to show or hide Buddy and **Ctrl+Shift+L** to toggle the click-through
lock. The tray menu marks any shortcut Windows could not register and still offers both actions.
**Settings → Screen → Presenter Privacy Mode** controls the HUD's Windows display affinity. It defaults to enabled
and applies to Windows capture APIs that honor display affinity. The HUD uses color-keyed translucency on older
Windows builds where per-pixel WPF layering can interfere with display affinity.

**System audio.** In **Settings → Voice & conversation**, turn on **Capture system audio alongside the microphone** to enable
the local loopback feed while the companion is listening. With **Default device** selected, it follows Windows
output changes. If you select a specific output, loopback waits for that device when it is unavailable. The
microphone and typed chat can continue when loopback is unavailable. The output stream may be idle when nothing
is playing. No virtual cable is required. For STT integrations, subscribe to
`ConversationController.AudioChunkAvailable` for separate microphone and system-output chunks in
16 kHz mono PCM16LE. The existing Gemini conversation uses the microphone stream.

The local databases rely on your Windows account's file permissions. They are unencrypted. Live requests transmit
audio or typed text and the session context needed to answer, including opted-in screen frames or knowledge excerpts
where relevant. Simulated mode keeps the interaction local. Diagnostic logs redact Gemini-key patterns, and the app
does not intentionally log audio or conversation transcripts. Bitmap frames used by the screen tool stay in memory
on the client. Any remote retention and usage terms are those of your Google account and Gemini API project.

To uninstall the per-user install, quit Buddy and run the installed `uninstall.ps1` from
`%LOCALAPPDATA%\Programs\BuddyBot`. The default uninstall retains the data folder and the key. The
`-RemoveData` and `-RemoveKey` switches separately remove the default data folder and the saved credential.

## Build, test, and package

Run from the repository root with the .NET 10 SDK on Windows. [global.json](global.json) defines SDK selection and
the Microsoft Testing Platform runner. [BuddyBot.slnx](BuddyBot.slnx) includes the app, libraries, tools, and tests.

```powershell
dotnet restore BuddyBot.slnx
dotnet build src/Buddy.App/Buddy.App.csproj -c Release -r win-x64 -warnaserror
dotnet build BuddyBot.slnx -c Release --no-restore -warnaserror
dotnet test --solution BuddyBot.slnx -c Release --no-build
dotnet run --project src/Buddy.App/Buddy.App.csproj -- --mock-interview
```

[Windows CI](.github/workflows/windows-ci.yml) runs these restore, build, and test steps on GitHub's
`windows-latest` runner for pushes and pull requests. [Hosted run status](https://github.com/mohammed-tousif/buddy_bot/actions/workflows/windows-ci.yml)
is available once the workflow reaches GitHub. The suite tests shortcut conflicts, native x64 window styles,
missing audio endpoints, device changes, and existing companion and practice behavior. It uses fake audio devices
so the runner needs neither playback hardware nor a Gemini key. For Windows audio and live provider checks, use [Buddy.LiveCheck](tools/Buddy.LiveCheck/Program.cs).

```powershell
dotnet run --project tools/Buddy.LiveCheck/Buddy.LiveCheck.csproj -- audio
dotnet run --project tools/Buddy.LiveCheck/Buddy.LiveCheck.csproj -- live demo-audio
```

The live test needs a configured Gemini key. For a release smoke test, launch on Windows, complete a typed session
in Simulated mode, then complete a voice session with the real microphone and Gemini. Exercise minimize,
maximize, resize, light/dark themes, and the opacity slider. A Windows-targeted cross-build can verify compilation
and the portable test suite. For the HUD smoke test, keep an editor active while showing, clicking, and moving
Buddy. Use both HUD shortcuts, verify that locked clicks reach the editor, and check the taskbar and Alt+Tab.
Compare a full-display capture with Presenter Privacy Mode enabled and disabled. With system audio enabled,
play sound through the selected output device while recording microphone input and confirm both audio sources
reach the STT callback independently.

```powershell
.\scripts\publish.ps1 -SelfContained
```

The script builds the Windows x64 application into `publish\Buddy` and creates a
`publish\BuddyBot-<version>-win-x64-selfcontained.zip` with installer scripts. Running without
`-SelfContained` builds the smaller framework-dependent edition. The optional
[Inno Setup script](scripts/installer.iss) defines a Windows installer. Check
[publish.ps1](scripts/publish.ps1), [installation](scripts/install.ps1), and [uninstallation](scripts/uninstall.ps1)
for packaging and per-user install behavior.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Buddy will launch but cannot answer | Check Settings → **Test connection**. Confirm that Simulated mode is set as intended, the key is saved, and the chosen Live model is enabled for your Gemini project. |
| Gemini reports quota, model, or network errors | Verify the project quota and model availability in Google AI Studio, and confirm that your network allows the Gemini Live WebSocket. |
| Microphone is silent | Check Windows privacy permissions for desktop apps, select the right input device, and confirm the microphone is unmuted. Restart a mock interview after changing device or mute settings. |
| Hotkey conflicts with another app | Use the tray menu for HUD visibility or click-through. For push-to-talk, use Buddy's talk button or change the shortcut under **Settings → Voice & conversation**. |
| Hands-free mode hears Buddy's voice | Try headphones or push-to-talk. Buddy uses local echo gating for hands-free playback. |
| Knowledge search returns nothing | Confirm the folder is indexed and the target file type is supported. In mock interview setup, enable the indexed notes under **Add context**. |
| Buddy is hidden | Use the notification-area icon or run Buddy again to show the existing instance. |
| A prebuilt release is older than the branch | Run `Install-Buddy.cmd -FromSource` from the desired checkout to build that version. |

Further reading and historical measurements. [Architecture notes](docs/ARCHITECTURE.md) ·
[Recorded test results](docs/TEST-RESULTS.md) · [Demo walkthrough](docs/DEMO.md)
