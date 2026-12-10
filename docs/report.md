# BuddyBot engineering report

**Project** BuddyBot for Windows\
**Source revision** `64bf0160f695056e984d4f64a6fd2f4a62dcfb33`, published on `main`\
**Verification baseline** 10 December 2026, Windows x64 GitHub Actions\
**Reading order** Start with the briefing. Use the component chapters for runtime behavior and the reference appendices for individual files, functions, and configuration.

## 1. Briefing

BuddyBot is a small companion that sits above the apps you use in Windows. You can hold a shortcut and speak, type a question, ask it to remember a preference, let it search a folder you selected, or run a mock job interview. The desktop app manages the window, microphone, speakers, settings, and local databases. In Live mode, Google's Gemini Live service does the speech recognition and generates the response. In Simulated mode, BuddyBot acts out a conversation with local scripts so you can try the flow without a key.

Imagine you hold **Ctrl+Alt+B** and say “My name is Sam.” BuddyBot opens the microphone, turns the recorded audio into small packets Gemini can understand, and sends them over an encrypted connection. Returned audio plays through your selected speaker, and captions can appear on Buddy or in the chat window. If the turn supports a valid memory write, BuddyBot stores the name locally. A later “What’s my name?” can be answered by BuddyBot’s own memory code, including while offline.

There are three deliberate ways to give BuddyBot extra context. The **Memory** window shows facts you have saved. The **Knowledge** settings let you index one folder on your device for short, searchable excerpts. The **Screen** picker lets you choose what to share for a single question or a short live session. Each path produces a different kind of data and applies different consent and retention rules.

The project also has two independent screen and audio controls. **Presenter Privacy Mode** asks Windows to exclude the floating HUD from compatible third-party captures. **Capture system audio alongside the microphone** collects a second local audio feed while BuddyBot is listening. The current Gemini conversation receives microphone audio. A transcription integration can subscribe to the separate system-output feed.

| User action | Visible result | Local and cloud work |
|---|---|---|
| Hold **Ctrl+Alt+B** and release | Buddy listens, then answers | Windows records the mic. Gemini receives the turn in Live mode. |
| Double-click Buddy and type | Chat shows the question and response | Input is routed to a local memory intent or a Gemini text turn. |
| Press **Ctrl+Shift+H** | Buddy shows or hides | Windows delivers a registered hotkey. Hiding also quiets the companion. |
| Press **Ctrl+Shift+L** | Buddy remains visible and clicks reach the app underneath | The HUD changes its Windows input style. The tray menu provides the same control. |
| Choose **Look at my screen** | A picker opens and a frame can be attached | One selected window or display is captured into memory and sent with an authorized interaction. |
| Choose a knowledge folder | Buddy can answer questions about supported files | A local search index stores extracted text. Relevant excerpts can go to Gemini as tool results. |
| Start **Mock interview** | Buddy asks one question at a time and gives feedback | An isolated practice controller runs the selected format with its own prompt, states, and transcript handling. |
| Open **Memory** | Saved entries can be inspected, edited, forgotten, or exported | The app reads and writes its per-user SQLite database. |


### Contents

- [Briefing](#1-briefing), [Development history and technology](#2-how-the-project-was-made), [Architecture and communication](#3-architecture-and-communication)
- [Windows and the HUD](#4-windows-experience-and-hud-internals), [Audio](#5-audio-from-device-to-answer), [Gemini and the protocol](#6-conversations-networking-and-remote-inference)
- [Storage and schema](#7-local-storage-and-complete-database-schema), [Memory rules](#8-how-memory-is-accepted-used-and-deleted), [Knowledge and screen sharing](#9-knowledge-search-and-screen-context)
- [Mock interview](#10-mock-interview-subsystem), [Settings](#11-settings-dictionary), [Data exposure](#12-data-exposure-and-retained-state), [Build and verification](#13-build-installation-diagnostics-and-verification)
- [Troubleshooting](#14-end-to-end-troubleshooting-map), [Sources](#15-source-and-reference-guide), [C# code reference](#appendix-a--c-code-reference), [XAML and build reference](#appendix-b--xaml-configuration-scripts-and-assets), [Exact SQL](#appendix-c--exact-schema-sql)

## 2. How the project was made

### What the Git history establishes

| Revision | Change established by the repository |
|---|---|
| `0e4c4e0` | The available first-parent history starts with an existing companion and its cyan robot-helmet visual. The referenced snapshot already has native Windows UI, audio, Gemini, and local memory foundations. |
| `9de9578` | The merged mock-interview change adds the isolated practice controller and workspace, glass-style presentation, simulated practice, tool restrictions, recovery behavior, installation material, and architecture documentation. |
| `64bf016` | The HUD and audio release introduces presenter privacy controls, non-activating menu behavior, visibility and click-through shortcuts, system-output loopback, endpoint recovery, x64 window-style hardening, lifecycle regression tests, and Windows CI. |

The available history establishes those milestones. Individual designs in the following chapters explain what the source accomplishes and why the implementation fits its responsibilities. Historical measurements in the repository are evidence about the recorded test setup.

### Why the responsibilities are split

`Buddy.App` owns visual presentation and Windows desktop integration. `Buddy.Audio` owns NAudio and Windows audio devices. `Buddy.Core` owns policies and application state, including conversation orchestration, data storage, wire-message construction, and audio processing. `Buddy.Tests` exercises these policies with replaceable devices, transports and clocks. The app connects those pieces in `AppHost` with ordinary C# construction. That keeps the startup path visible and gives tests a straightforward way to supply fakes.

The project is distributed as a Windows desktop program. Gemini is the remote inference service. Local operations run in the desktop process and in SQLite files under the user's profile. Deployment consists of the executable, its assets and its runtime dependencies.

| Technology | Where it is used | Why this design uses it |
|---|---|---|
| C# and .NET 10 | Six projects in `BuddyBot.slnx` | C# provides typed interfaces, records, async tasks, cancellation, and access to Windows through native imports. A common SDK builds the app, libraries, tests, and tools. |
| WPF and XAML | `Buddy.App` windows, templates, themes and resources | XAML describes the visual tree and modern Windows-style controls. Code-behind owns input and view updates. WPF Dispatcher provides one thread on which windows can be updated safely. |
| Win32, DWM and GDI | Desktop styles, hotkeys, tray, display enumeration, windows and display capture | Windows exposes these desktop capabilities through native APIs. BuddyBot uses pointer-sized window handles and releases its native resources on cleanup. |
| NAudio Core and Wasapi `3.3.0` | `Buddy.Audio` | NAudio wraps Windows Core Audio endpoint discovery, callbacks, capture and playback. WASAPI shared mode lets Buddy use the same devices as ordinary Windows apps. |
| C# audio DSP | `Buddy.Core/Audio` | PCM conversion, resampling, speech-level detection and queues give the transport stable input and keep audio callbacks away from network waits. |
| Gemini Live WebSocket | `Buddy.Core/Gemini` | A long-lived TLS connection can carry audio, text, images, transcripts, tool calls and session signals in both directions during a conversational turn. |
| `System.Text.Json` | Gemini wire format, settings and prompt data | JSON matches the service messages and keeps settings inspectable. Serializers handle escaping and data shape. |
| SQLite via `Microsoft.Data.Sqlite 10.0.13` | `MemoryStore` and `KnowledgeIndex` | Embedded files provide local transactions, indexes and queries without a database server. The application controls retention and which results leave the machine. |
| SQLite FTS5 | `facts_fts` and knowledge `chunks` | Tokenized full-text search retrieves facts and document excerpts locally using keywords. |
| Windows Credential Manager | `CredentialStore` | Windows holds the Gemini key in a per-user credential instead of the settings file. |
| xUnit v3 and Microsoft Testing Platform | `Buddy.Tests` | Repeatable tests cover logic, state transitions, fake devices, transport and native Windows interop. A fake clock makes time-dependent behavior testable. |
| PowerShell, Inno Setup and GitHub Actions | `scripts` and `.github/workflows` | They install, publish, remove or diagnose the app and run a native Windows build and test gate on repository changes. |

Platform references: [Microsoft WPF overview](https://learn.microsoft.com/en-us/dotnet/desktop-wpf/overview/index), [WPF threading model](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/threading-model), [WASAPI loopback recording](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording), [Gemini Live reference](https://ai.google.dev/api/live), [SQLite FTS5](https://www.sqlite.org/fts5.html).

## 3. Architecture and communication

```mermaid
flowchart TD
    Desktop["WPF desktop and Windows input"] --> Host["AppHost"]
    Host --> Actor["ConversationController"]
    Host --> Devices["NAudio and screen adapters"]
    Devices --> Actor
    Actor <--> Live["Gemini Live WebSocket"]
    Actor --> Local["Memory and knowledge services"]
    Local --> DB["Two local SQLite databases"]
    Actor --> Output["Captions, status and playback"]
    Output --> Desktop
```

| Boundary | What crosses it | How it moves |
|---|---|---|
| Keyboard, tray and WPF → host | Hotkey messages, clicks, settings, role and answers | The hidden system window receives Win32 messages, and WPF controls raise events on the Dispatcher. |
| Host → conversation controller | Requests to speak, stop, type, mute, apply settings, hide or lock | Public methods post commands onto a single-reader `Channel<Func<Task>>`. |
| Audio callback → core | Read-only frame bytes and `AudioFormatInfo` | The callback enters the capture pipeline on an audio thread. Normalized chunks use the bounded input queue or the local loopback event. |
| Core → Gemini | Session setup, audio and activity markers, typed turns, approved screen frames, tool responses | A send pump uses transport methods. The transport serializes JSON WebSocket sends. |
| Gemini → core | Audio, transcripts, turn boundaries, tool calls, termination and usage | The transport's receive loop parses typed events. The controller dispatches them on its command loop. |
| Core → local storage | Statements, lookups, forget targets, counters and searches | Local services check policy and bind parameters to SQLite commands. FTS5 queries run in the desktop process. |
| Core → desktop | `PetStatus`, `Caption` and notices | AppHost posts callbacks to the Dispatcher. Chat, the pet and the tray render the latest applicable state. |
| Core → speakers | Mono 24 kHz PCM | Playback uses a bounded buffer. A WASAPI player pulls bytes through its provider. |
| Core → STT extension point | Labeled `Microphone` and `SystemOutput` PCM | `AudioChunkAvailable` invokes subscribed local handlers. It can be called concurrently by the two audio sources. |

### Startup and shutdown

`App.xaml` loads light-theme and shared control resources and uses explicit shutdown. `App.OnStartup` creates a `SingleInstance` object backed by a named mutex and activation signal. A second launch signals the first instance to show Buddy and exits. The first launch constructs `AppHost`, loads the data root and settings, sets the WPF rendering mode, applies the OS theme, and shows the pet. It schedules service setup at Dispatcher background priority so the pet can appear before the stores, controls and audio-related services are needed.

`AppHost.InitializeServices` checks the saved credential, opens the memory and knowledge databases, builds `ScreenService` and `ConversationController`, connects status and caption events, builds the notification icon and hotkeys, and registers display, theme and Windows lock events. It uses factories for microphone, speaker, loopback and transport, so those objects are created on demand. Optional launch arguments open particular windows or run diagnostics. Pending WPF status updates verify that shutdown has not started. AppHost closes secondary windows and the pet, stops screen sharing, ends practice, awaits the controller, then shuts down the application. Its disposal path also covers Windows session shutdown.

### Threading and failure containment

The WPF Dispatcher controls windows. The controller command loop owns turn state, device selection and connection transitions. Audio callbacks run on worker threads and use the capture pipeline, queue and event boundaries. Separate tasks handle connection setup, the audio upload pump and incoming wire messages. Connection IDs reject events from an older socket. The input queue's generation rejects stale audio after a clear. Endpoint identity checks reject callbacks from a replaced audio device. Settings are snapshotted for controller comparisons, which makes a changed microphone detectable even when the UI updates the same settings object.

Closing is coordinated across those same boundaries. Dispatcher timers and HWND hooks follow the window lifetime. The tray icon unsubscribes from shell events. The controller shares one asynchronous disposal task and stops input, transport, and playback. WASAPI adapters release recorder/player and endpoint resources, including on partially failed startup. These measures prevent stale callbacks from updating a closed window or closing the wrong session.

## 4. Windows experience and HUD internals

### Windows and menus

| Component | Purpose and behavior |
|---|---|
| `PetWindow.xaml` and code-behind | Hosts animated sprites, eyes, captions, mute/offline/simulation indicators, live-screen badge and attached-frame marker. It handles drag, left- and right-click, double-click chat, size and collapsed dot. |
| `RingMenu` | Radial mouse menu opens around Buddy. Placement chooses a full circle or an arc that fits the monitor, with spacing and viewport padding. A timer dismisses it after inactivity away from the ring. Hold-to-talk polls release while the menu stays non-activating. |
| `HudMenu` | An ordinary-looking right-click popup built with WPF buttons. It shares the host's command list with the tray, uses a non-activating topmost window, and checks pointer location to dismiss itself. |
| `ChatWindow` | Typed input and a scrollable caption history for the current window. Incoming partial transcripts update the active line and final events commit it. |
| `SettingsWindow` | Model, voice, conversation, Windows behavior, screen safeguards, knowledge and memory choices. Its save path validates the talk shortcut and bounds exposed settings. |
| `MemoryWindow` | Inspect, edit, remove, export or clear locally stored memory. Recent turns and optional history have separate management actions. |
| `ScreenPickerWindow` | Modal target selection for one capture or live sharing. It identifies blocked targets and keeps them unselectable. |
| `InterviewWindow` | Practice setup, timer, question/answer states, typed and spoken input, feedback and restart. It is a regular window with separate topmost and opacity controls. |

Native bits are applied in `SourceInitialized`, when WPF hands the app an HWND. `HudWindowBehavior.Initialize` adds `WS_EX_NOACTIVATE` and `WS_EX_TOOLWINDOW` and clears `WS_EX_APPWINDOW`. `WM_MOUSEACTIVATE` returns `MA_NOACTIVATE`. `Topmost` and `ShowActivated=false` define WPF presentation. On older Windows builds the HUD uses color-keyed layered translucency to accommodate display affinity. On newer builds it uses WPF per-pixel translucency. Windows-style reads and writes use `GetWindowLongPtrW` and `SetWindowLongPtrW`. The wrapper distinguishes a valid zero result from failure by checking the captured native error.

**Presenter Privacy Mode.** The HUD, ring and context menu request display affinity where enabled. `WDA_EXCLUDEFROMCAPTURE` has value `0x11` and full exclusion support starts at Windows 10 version 2004, build 19041. Disabling uses `WDA_NONE`. Failures are logged, and the pet can report a failed apply. This applies to compatible Windows capture paths. The feature's scope is the floating HUD, separate from BuddyBot's own permission to share a selected window. [Microsoft display-affinity reference](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity).

**Click-through and hotkeys.** `HudHotkeys` registers H and L independently with Ctrl, Shift and no-repeat. The playbook for a conflicting shortcut stays in the tray menu. When click-through is locked, `WS_EX_TRANSPARENT` on the layered HUD allows a click to reach the window beneath it. Toggling lock closes HUD interactions that would otherwise float above the passthrough window. `HotkeyService` separately manages the user-configurable hold-to-talk shortcut. Win32 reports the press, and a short key-state poll detects release. The HUD key pairs are reserved from the talk hotkey.

**Display placement.** The manifest declares per-monitor DPI awareness. `MonitorService` reads monitor bounds and work areas in physical pixels, and `Placement` stores a monitor ID, geometry and relative position. The pet clamps to usable bounds and falls back to a visible position if a monitor disappears. Resizing and collapsing preserve the sprite or dot anchor as far as possible, and DPI and work-area events refresh placement. Window movement explicitly uses no-activate positioning so the foreground app keeps keyboard focus.

**Rendering and themes.** `BuddyRig` gives shared character geometry to the renderer and asset generator. `SpriteAnimator` selects sprite strips and advances frames by state, using recent playback level for speaking motion. `EyesView` draws the visor eyes and `EyeTracker` reduces positional polling when the pointer is farther away. `ThemeManager` swaps theme resources on the Windows theme message and applies title-bar dark mode where supported. AppHost defaults to software rendering based on the small-window footprint measurements documented in the repository. Rendering and input timers follow visibility, lock and close state.

**Windows shell services.** `SystemMessageWindow` receives tray callbacks, hotkeys, display changes, theme changes, Explorer's taskbar-created message and WTS session lock/unlock. `TrayIcon` manages and restores the shell icon, tooltip, and native menu. `AutoStart` changes the per-user Run registry value only when the launch-at-sign-in setting is applied. The single-instance activation event is posted back to WPF.

## 5. Audio from device to answer

### Microphone capture and PCM conversion

`WasapiMicrophone.Start` resolves the chosen capture endpoint, falling back to the Windows default if the explicit endpoint is unavailable. `WasapiCaptureStream` wraps the NAudio recorder, holds the endpoint for its lifetime, detects floating-point versus integer samples, and passes format metadata with the raw bytes. Hands-free mode asks Windows to use communications processing if available. The callback handles silence packets as silence, including the midpoint value for unsigned 8-bit PCM.

`PcmConverter.ToMonoFloat` decodes interleaved channels and averages them into mono samples. `StreamingResampler` uses a windowed-sinc low-pass filter and interpolates samples across callback boundaries. The filter reduces aliasing when the device rate is higher than the 16 kHz stream rate. `CapturePipeline` accumulates samples, turns them into signed little-endian 16-bit PCM, calculates RMS level, and emits 40 ms chunks. Forty milliseconds at 16 kHz is 640 mono samples or 1,280 bytes. Manual release can flush a shorter final chunk.

### Turn modes and audio gates

| Mode | Start and stop behavior | Boundary sent to Gemini |
|---|---|---|
| Push-to-talk | Talk press opens capture. Release stops capture, flushes any tail and ends the turn. The controller discards turns under its five-chunk minimum. | `activityStart` and `activityEnd` delimit the input with server automatic activity detection disabled. |
| Hands-free | Starts while visible, unlocked and unmuted. `EnergyVad` uses adaptive noise level, pre-roll and hangover to keep speech and reduce idle streaming. | Automatic activity detection remains enabled. BuddyBot sends `audioStreamEnd` when its local gate ends the stream. |
| Mock-interview voice | Start opens the mic for one answer. A stronger onset gate preserves the beginning of speech. Five seconds of detected silence submits the answer. Thirty seconds without speech closes capture. | Manual activity and completed-turn processing are isolated in the practice controller. |

`EnergyVad` maintains a noise estimate, compares RMS against a floor, preserves 320 ms of pre-roll by default and uses roughly 900 ms of default hangover. While Buddy has recently played audio, the conversation applies `EchoGateFactor`, 4.0 by default, to make retriggering harder. Windows communications mode can offer device-dependent echo processing. The app checks for actual echo-cancellation control availability.

`InputQueue` limits queued microphone audio to 150 chunks, roughly six seconds at 40 ms per chunk. It sheds old audio preferentially while preserving control markers. Queue generations help prevent old bytes from being sent after mute or a clear. Mute closes capture and discards unsent input. Hidden and locked companion states also stop capture and close the Live connection.

### System audio and playback

System-output loopback uses WASAPI shared capture on a render endpoint. `AudioLoopback` resolves the selected endpoint or follows the default console render endpoint. It subscribes to endpoint changes and queues a refresh outside the native notification callback. Switching endpoints closes the old stream, resets the second capture pipeline and attaches the new stream. When no endpoint is available, the controller can keep microphone capture active and the loopback service can wait for a device notification. An explicitly selected missing endpoint is kept as the target. Output activity is required for typical loopback packets. [Microsoft loopback recording](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording).

The two event labels let another local component consume microphone and rendered output separately. Gemini's input pump consumes the microphone queue in the current implementation. The raw mixer can contain other apps and Buddy's own playback when they use the same endpoint. It is a capture feed, so a separate transcription consumer would decide whether and how to handle silence, overlapping speakers and echo.

Gemini returns 24 kHz PCM audio. `PlaybackBuffer` is a bounded ring with capacity set by its owner. AppHost gives the companion 60 seconds and practice 30 seconds. `WasapiSpeaker` gives NAudio an `IWaveProvider` that drains the buffer into a Windows shared-mode render device and fills an idle pull with silence. Mute and stop controls clear or suppress playback as appropriate. The speaker is released after a short idle drain. Device faults receive a retry delay so missing playback does not trigger an unbounded stream of immediate retries.

```mermaid
flowchart TD
    Mic["Microphone endpoint"] --> DSP["Mono and 16 kHz PCM"]
    DSP --> Queue["Bounded input queue"]
    Queue --> Live["Gemini Live"]
    Live --> Playback["24 kHz playback buffer"]
    Playback --> Speaker["WASAPI speaker"]
    Render["Windows render mix"] --> Loopback["WASAPI loopback"]
    Loopback --> SystemPcm["Separate 16 kHz PCM"]
    SystemPcm --> Tap["Local audio event"]
    DSP --> Tap
```

## 6. Conversations, networking and remote inference

### A complete push-to-talk turn

1. `HotkeyService.OnHotkey` or the ring control tells AppHost that the user pressed Talk. The host shows Buddy if needed, then posts `PushToTalkDown`. The controller checks locked, muted, practice and mode states before opening capture.
2. `OnPushToTalkDown` touches activity time, prepares the input queue, clears playback if the user interrupts a response, and begins the transport setup if required. An attached screen frame can enter the same voice activity. Audio processing starts while the connection is being established, using the bounded queue.
3. `GeminiLiveTransport.ConnectAsync` builds the TLS WebSocket URI, reads the key from the supplied credential callback, sends the setup JSON, starts a receive loop and waits for `setupComplete`. The controller accepts the connected transport only when its connection ID still matches.
4. The audio pump reads `InputItem` values in queue order. It calls the appropriate transport method for media or a control marker. Holding release stops capture and marks end of activity. Microphone PCM and screen JPEG bytes are base64-encoded within their JSON payloads.
5. Incoming WebSocket messages are read and decoded into `LiveEvent` records. `ConversationController.OnLiveEvent` updates state, queues output audio, accumulates transcripts and routes authorized tool calls. Controllers normalize provider errors into text the UI can display.
6. `OnTurnComplete` publishes final captions, records allowed companion text, updates practice turn history when applicable, and returns to idle or speaking depending on buffered playback. The ticker handles response deadlines, speaker drain, idle disconnect and deferred reconnection.
7. A later turn uses the live session if still valid. A screen turn, a memory deletion, or a session-shape change can force fresh setup to refresh context. Windows lock, hide, explicit end, or app quit can close the session earlier.

```mermaid
sequenceDiagram
    participant UI as Buddy window
    participant Core as Conversation controller
    participant Live as Gemini Live
    participant Data as Local tools and storage
    UI->>Core: Start a turn
    Core->>Live: Set up session and stream input
    opt Model requests a tool
        Live->>Core: Function name, ID and arguments
        Core->>Data: Validate and execute the permitted action
        Data-->>Core: Return the bounded result
        Core->>Live: Return result with call ID
    end
    Live-->>Core: Audio, partial captions and end signal
    Core-->>UI: Playback, captions and final status
```

### Transport implementation and protocol contract

The app uses `ClientWebSocket` and its own `LiveProtocol` from C#. The configured endpoint is `wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent`. The key travels as a TLS-protected query parameter on connection setup. The client defaults to a 10-second setup timeout. It uses a bounded 512-event receive channel, an 8 MiB message limit, a single send gate, and cancellation for closing or replacing work. `LiveException` carries a typed `LiveError`. Error classes distinguish credentials, model, quota, network, timeout, protocol, server, and missing-key problems. [Gemini Live API reference](https://ai.google.dev/api/live).

| Wire structure | Created or read by BuddyBot | Why it exists |
|---|---|---|
| `setup` | Sets `models/…` ID, audio output, prebuilt voice, system instruction, available tool declarations, input/output transcription, activity settings, session resumption and sliding-window context compression. | Defines what Gemini should do and which local capabilities it can request before any user input. |
| `setupComplete` | The transport resolves its connection handshake. | Prevents treating a connected socket as a ready session before setup is acknowledged. |
| `realtimeInput.text` | Text is escaped into the JSON message. | Handles ordinary typed turns and practice opening or debrief prompts. |
| `realtimeInput.audio` | Sends base64 PCM with `audio/pcm;rate=16000`. | Gives Gemini a continuous, decodable audio input. |
| `activityStart`, `activityEnd` and `audioStreamEnd` | The input pump emits explicit activity markers for manual turns or stream end for local hands-free gating. | Marks the boundary the model uses to process speech or begin a response. |
| `realtimeInput.video` | Carries an approved screenshot as an image packet during voice activity. | Associates visual context with a spoken turn. |
| `clientContent` | Creates one completed user turn containing inline image data and text. | Keeps the typed question and image together when a frame is attached. |
| `serverContent` | The parser emits audio, input and output transcript events, interruption, generation complete, and turn complete. | Lets the app play, caption, cancel and finalize output in arrival order. |
| `toolCall`, `toolResponse` and `toolCallCancellation` | Parses IDs, names, cloned JSON args, builds correlated response objects and handles cancellation IDs. | Connects remote reasoning to validated local actions. |
| `goAway` and `sessionResumptionUpdate` | Parses time-left and new resumption handles. | Lets the controller replace a socket at a quiet point and attempt to preserve compatible session state. |
| `usageMetadata` and `error` | Parses usage fields and error text, then classifies the result. | Supports diagnostic token totals and user-friendly failure reporting. |

`Persona.Build` combines companion identity, language and response-style preferences, tool guidance and a bounded block of stored facts. `MockInterview.BuildInstruction` creates a separate interviewer prompt with role, format, optional job description and completed practice context. `ToolCatalog.Build` selects the allowed tools before setup. The built-in model ID is `gemini-3.8-live` and the voice default is `Kore`. These are configured defaults in the snapshot. Model access and quotas depend on the Google account and project. The Settings connection test performs a short setup and closes it. Simulated mode substitutes `SimulatedLiveTransport`, which emits local scripted audio and events through the same interface.

### Routing, turn state and recovery

`OnSendText` trims text, bounds input to 2,000 characters, handles eligible local memory intents, and chooses normal typed input or a typed turn with an image. `EnsureConnection` and `StartConnect` create a new transport on demand. `BuildSessionConfig` chooses persona, context, activity and tool configuration. `OnConnected` starts the input pump and event reader. `OnConnectFailed` and `OnConnectionLost` decide whether to retry, display an error, resume, or cancel the current practice answer. `DetachTransport` invalidates old connection work. Stale workers cannot close a newer transport because their connection ID is checked.

`ReconnectPolicy` starts at 0.5 seconds, doubles the delay, caps it at 20 seconds and allows five attempts by default. The initial sequence is 0.5, 1, 2, 4 and 8 seconds with those defaults. Server `goAway` can schedule a controlled reconnect after the current turn. Permanent setup errors need a different credential, model, or configuration. If contact is lost during a practice answer, the user can retry the current question.

`BargeIn` clears the playback buffer and tracks server interruption so delayed output from the old answer does not leak into the new response. `OnStopResponse` suppresses the remaining output and closes the app's active turn records. `OnTurnComplete` distinguishes the end of a function-call exchange from the model's eventual spoken follow-up. This protects against prematurely closing or timing out a useful answer after a tool result.

### Functions Gemini may request

| Function | Arguments | Local execution and allowed sessions |
|---|---|---|
| `save_memory` | `subject`, `key`, `value`, `kind`, `user_quote`, plus optional `other_person` and `expires_in_days` | Companion only. Validates shape, subject, evidence, content and consent before changing SQLite. |
| `recall_memory` | `query` | Companion only. Retrieves profile values or ranked matching facts within count and length limits. |
| `forget_memory` | `target` and `user_quote`, with `key` or `topic` where relevant and optional `confirmed` | Companion only. Validates the request. Clear-all uses a separate confirmation. |
| `search_knowledge` | `query` | Companion with an index, and opted-in practice with an index. Returns short excerpts and relative source paths. |
| `look_at_screen` | Optional `reason` | Companion when enabled. Opens the picker, reports outcomes and returns a permitted image only after selection. |

The tool catalog describes names and JSON arguments. `HandleToolCalls` enforces the current session policy and correlates results by ID. Each handler works with typed inputs and prepared SQLite operations when a database is involved. This gives the model a narrow way to request useful operations and keeps the decision and execution in the app.

## 7. Local storage and complete database schema

### Storage map

| Item | Default path or owner | Data and persistence |
|---|---|---|
| Application settings | `%LOCALAPPDATA%\BuddyBot\settings.json` | Per-user JSON settings, including placement, preferences, audio selection and retention flags. |
| Memory database | `%LOCALAPPDATA%\BuddyBot\memory.db` | Profile, facts, recent context, optional history, deletion markers and usage. |
| Knowledge database | `%LOCALAPPDATA%\BuddyBot\knowledge.db` | Chosen-folder metadata, source file tracking and indexed text. |
| Diagnostic log | `%LOCALAPPDATA%\BuddyBot\logs\buddy.log` and `buddy.log.1` | Dated status and error messages. Rotation replaces the previous copy after the current log exceeds 1,000,000 bytes. |
| Gemini API key | Windows Credential Manager target `BuddyBot:GeminiApiKey` | Per-user generic credential. Native write marshals Unicode bytes and cleans up temporary buffers. |
| Install files | `%LOCALAPPDATA%\Programs\BuddyBot` by default | Executable, package assets and runtime dependencies. The default user data directory is a separate location. |
| Optional export | User-selected location, suggested `buddy-memories-YYYYMMDD.json` | A JSON copy of profile and fact entries, with the export time and schema version. |
| Audio, images, unfinished turns | In-memory buffers or fields | PCM chunks, playback, screen JPEGs, current captions, practice turns and connection state live in memory. |
| Windows launch setting | Current-user Run registry value `BuddyBot` | Optional app launch command written or removed by `AutoStart`. |

`BUDDY_DATA_DIR` overrides the data root for testing or isolated use. The key's Windows credential target remains separate. `SettingsStore.Save` writes a sibling temporary file and then moves it over the final JSON. `SettingsStore.Load` creates defaults when the file is absent or fails JSON/I/O parsing, and translates the legacy `ExcludeFromCapture` boolean when `contentProtection` is absent.

SQLite is embedded and uses connections without pooling in these stores. Both enable WAL, `synchronous=NORMAL`, `secure_delete=ON` and a roughly 512 KiB cache preference. `MemoryStore` also uses `temp_store=MEMORY`. WAL writes changes into a sidecar journal so a transaction can commit before checkpointing. Sidecars can exist while the app runs, depending on SQLite behavior. A consistent file-copy backup needs the app closed or a SQLite-aware backup path. The databases are ordinary unencrypted SQLite protected by the Windows user profile's access controls. [SQLite WAL reference](https://www.sqlite.org/wal.html).

### Memory schema v1

`MemoryStore.Migrations` creates v1 in a transaction and advances `PRAGMA user_version` in that same transaction. A database whose version is newer than the app supports is rejected. `PurgeExpired` removes expired facts after opening. Time in this schema is Unix milliseconds. `INTEGER PRIMARY KEY` row IDs are the IDs used in C# records.

| Table | Column | SQL type and constraints | Meaning |
|---|---|---|---|
| `profile` | `key` | `TEXT PRIMARY KEY` | Name of a defined profile attribute. |
| `profile` | `value` | `TEXT NOT NULL` | Current display value. |
| `profile` | `source` | `TEXT NOT NULL` | Provenance such as user statement, explicit request, correction, Settings, or local rule. |
| `profile` | `created_at`, `updated_at` | `INTEGER NOT NULL` each | First insert and latest update times. |
| `facts` | `id` | `INTEGER PRIMARY KEY` | Unique row ID used by FTS and UI editing. |
| `facts` | `subject` | `TEXT NOT NULL` | Entity described, such as `user` or a normalized named person. |
| `facts` | `fact_key` | `TEXT NOT NULL` | Normalized topic key. |
| `facts` | `value` | `TEXT NOT NULL` | Human-readable fact text. |
| `facts` | `norm` | `TEXT NOT NULL` | Normalized value used for matching and deduplication. |
| `facts` | `category` | `TEXT NOT NULL DEFAULT 'general'` | Group used to describe the saved fact. |
| `facts` | `source` | `TEXT NOT NULL` | How the fact was recorded. |
| `facts` | `status` | `TEXT NOT NULL DEFAULT 'active'` with a check for `active` or `superseded` | Separates the current value from replaced facts. |
| `facts` | `confidence` | `REAL NOT NULL DEFAULT 1.0` | Confidence applied to evidence or refresh. |
| `facts` | `created_at`, `updated_at` | `INTEGER NOT NULL` each | Insert and refresh time. |
| `facts` | `expires_at` | Nullable `INTEGER` | Optional time after which the fact is expired. |
| `facts` | `superseded_by` | Nullable `INTEGER` | ID of the newer fact, maintained by application logic. |
| `facts_fts` | `rowid` | SQLite virtual-table row ID | Corresponds to `facts.id`. |
| `facts_fts` | `subject`, `fact_key`, `value` | FTS5 indexed text, external `facts` content | Tokenized search terms maintained by triggers. |
| `tombstones` | `id` | `INTEGER PRIMARY KEY` | Deletion marker ID. |
| `tombstones` | `subject`, `fact_key`, `value_hash` | `TEXT NOT NULL` each | Identifies content previously forgotten without storing the value in this table. |
| `tombstones` | `deleted_at` | `INTEGER NOT NULL` | Time deletion occurred. |
| `recent_turns` | `id` | `INTEGER PRIMARY KEY` | Order and identity of one stored text entry. |
| `recent_turns` | `role`, `text` | `TEXT NOT NULL` each | Sender label and bounded text. |
| `recent_turns` | `created_at` | `INTEGER NOT NULL` | Entry time. |
| `session_summary` | `id` | `INTEGER PRIMARY KEY CHECK(id = 1)` | A single rolling summary record. |
| `session_summary` | `text` | `TEXT NOT NULL` | Condensed context from older user turns. |
| `session_summary` | `updated_at` | `INTEGER NOT NULL` | Latest summary time. |
| `history` | `id` | `INTEGER PRIMARY KEY` | Identity of an optional history entry. |
| `history` | `role`, `text` | `TEXT NOT NULL` each | Sender label and bounded text. |
| `history` | `created_at` | `INTEGER NOT NULL` | Time the history entry was stored. |
| `usage_log` | `id` | `INTEGER PRIMARY KEY` | Identity of one accounting event. |
| `usage_log` | `kind` | `TEXT NOT NULL` | Event kind such as `live`, `memory_tool`, `knowledge_tool` or `summary_local`. |
| `usage_log` | `prompt_tokens`, `response_tokens`, `total_tokens` | `INTEGER NOT NULL DEFAULT 0` each | Provider counts for Live usage or zero when only tracking a local event. |
| `usage_log` | `created_at` | `INTEGER NOT NULL` | Time used for reporting and chronological filtering. |

| Schema item | On-disk definition and rationale |
|---|---|
| `ux_facts_active` | Unique on `subject, fact_key, norm` where status is `active`. Refreshes a repeated fact and leaves superseded entries available for inspection or forgetting. |
| `ix_facts_lookup` | On `status, subject, fact_key`. Supports common filtered lookups. |
| `ix_facts_expiry` | On non-null `expires_at`. Helps locate expiring facts. |
| `facts_ai` | After insert, adds current indexed values with the fact's row ID. |
| `facts_ad` | After delete, sends the external-content FTS delete operation for old values. |
| `facts_au` | After update, removes the old index tokens and inserts the new ones. |
| `ix_tombstones` | On `subject, fact_key, value_hash`. Checks whether a proposed item was previously forgotten. |
| `ix_usage` | On `created_at`. Supports diagnostics for a selected time interval. |

The FTS5 tokenizer is `porter unicode61`. `unicode61` recognizes tokens across Unicode text, while Porter stemming helps some English word forms match. Queries use a constructed match expression and are passed as SQL parameters. `bm25` gives an ordering for relevant matches. The application joins index row IDs back to fact records and applies status and expiry rules. `superseded_by` is an application-maintained reference. SQLite's FTS shadow tables are managed by the engine. [SQLite FTS5 reference](https://www.sqlite.org/fts5.html).

### Knowledge schema

`KnowledgeIndex` creates the following schema with `IF NOT EXISTS` when it opens the file. The indexing workflow coordinates file and chunk updates transactionally. The path is an application-level correlation key across the file row and chunk rows.

| Table | Column | SQL type or FTS declaration | Meaning |
|---|---|---|---|
| `meta` | `key` | `TEXT PRIMARY KEY` | Metadata key. |
| `meta` | `value` | `TEXT` | Stores `folder`, `last_indexed`, `skipped`, `cap_reached` and `cap_bytes` values. |
| `files` | `path` | `TEXT PRIMARY KEY` | Full source path tracked locally. |
| `files` | `size` | `INTEGER NOT NULL` | Source file size in bytes used for change checks. |
| `files` | `mtime` | `INTEGER NOT NULL` | Source `LastWriteTimeUtc.Ticks` used for change checks. |
| `files` | `bytes` | `INTEGER NOT NULL` | UTF-8 byte count of extracted and redacted text used against the index budget. |
| `files` | `indexed_at` | `INTEGER NOT NULL` | Unix milliseconds at which the file was indexed. |
| `chunks` | `rowid` | Implicit FTS5 row ID | SQLite identifier for one indexed fragment. |
| `chunks` | `path` | `UNINDEXED` | Full local source file path associated with the fragment. |
| `chunks` | `ordinal` | `UNINDEXED` | Fragment position in the file, starting at zero. |
| `chunks` | `text` | Indexed FTS5 column | Cleaned fragment text searched by keywords. |

Local inspection can use SQLite read-only mode after confirming the active data root. Run these commands on the user's Windows machine against the default path, or substitute the overridden directory.

```powershell
sqlite3 -readonly "$env:LOCALAPPDATA\BuddyBot\memory.db" ".schema"
sqlite3 -readonly "$env:LOCALAPPDATA\BuddyBot\memory.db" "PRAGMA user_version; PRAGMA integrity_check;"
sqlite3 -readonly "$env:LOCALAPPDATA\BuddyBot\knowledge.db" ".schema"
```

## 8. How memory is accepted, used and deleted

### From statement to storage

`LocalMemoryCommands` recognizes common deterministic requests such as asking a name, expressing a preferred name, choosing response length, remembering a short note, or forgetting selected memory. This makes a set of memory commands available without a network connection and provides a fallback when a normal turn finishes without a memory tool call. `StatementClassifier` checks how a candidate value appears in the utterance. It can distinguish some self-statements from questions, reported speech, hypotheticals, negation and references to someone else.

`MemoryService.HandleToolCall` reads typed JSON arguments and routes known memory function names. `ValidateSave` normalizes the key, checks supported claim kinds, bounds the value to 200 characters and quote to 500 characters, honors automatic-memory settings and checks `SecretDetector`. Transcript evidence is used when available, with a rejection path for mismatched current evidence and a lower-confidence path when current evidence is incomplete. The accepted claim kinds are `first_person_statement`, `explicit_request`, `correction` and `temporary`. `expires_in_days`, when supplied, is restricted to 1–365. The code applies a default expiry of three days to temporary memory.

`Commit` routes defined user attributes such as name, preferred name, language, response length, companion name and companion personality into the profile. Other accepted records enter `facts`. “Call me Sam” can route to `preferred_name`. “My name is Sam” can route to `name`. When a single-valued fact changes, the old row becomes superseded and points to the new row. Keys such as interests, hobbies, goals and projects can retain multiple distinct values. Duplicate active values refresh the row and hold the stronger confidence. A successful local write gives the controller a change event so later Live setup can reflect it.

### Reading and keeping context bounded

| Layer | Use during startup or a turn | What controls it |
|---|---|---|
| Profile | Known names, preferred language and style guide the companion prompt and local answers. | A short set of defined keys and validation in `MemoryService`. |
| Long-term facts | Some interests and recent facts enter setup. A specific question can trigger `recall_memory`. | Active and unexpired filters, normalized uniqueness, FTS5, up to five matched facts in targeted recall and a 900-character recall output budget. |
| Recent context | Finished companion text is reduced to short entries for continuity. Evicted user entries can contribute to the summary. | Recent context enabled by default, 12 stored entries, a 600-character summary and up to the last six stored entries considered for setup. |
| History | Optional long-running text archive for the user. | Off by default, bounded to 5,000 entries. Entries are cleaned and capped by `RecordTurn`. |
| Prompt memory | Some local context enters the actual Live setup as a data block. | Default approximate budget of 400 tokens. The implementation estimates from characters and prioritizes profile, selected facts, summary and recent turns. |

### Forgetting a record and clearing memory

`ForgetKey` and `ForgetTopic` find affected profile and fact entries, including previously superseded facts where relevant. `MemoryStore` hard-deletes the data and records a `tombstones` row for scope and normalized hash. The hash uses SHA-256 truncated to 24 hexadecimal characters after value normalization. Matching recent or historical context is scrubbed, and the rolling summary is cleared. A future explicit current statement can clear its tombstone and save that information again. Deletion also invalidates stale Live context, so another turn can start a fresh session.

Clear-all has a later-user confirmation step for voice, and the Memory window has a confirmation dialog. `ClearAll` deletes facts, recent context, summary and history, preserves companion preferences by default, rebuilds FTS, truncates the WAL and vacuums. Usage accounting and deletion markers have separate responsibilities. Knowledge text lives in its own database and is cleared separately. An export is a deliberate local JSON copy, including any personal data present in the chosen export fields.

The filters are heuristic controls. Examples of their checks include secret-like keys, access tokens, card-like numbers and strings that look like instructions. The log sanitizer has its own narrower key patterns. A Windows user with access to the files, local backups and copies can still inspect data that those files contain. Local removal updates BuddyBot's own state, while Google-side handling of previously sent inputs follows the user's provider terms.

## 9. Knowledge search and screen context

### Folder indexing and retrieval

1. The user chooses one folder in Settings. `AppHost.ReindexKnowledgeAsync` arranges background work with progress messages and cancellation. `KnowledgeIndex.Index` resolves the full path and clears old index data when the root has changed.
2. Enumeration uses a format allowlist and skips hidden, link/reparse, build, dependency and sensitive-name candidates according to the scanner. It considers up to 20,000 files. The source file ceiling is 5 MiB. The total indexed UTF-8 text budget is 50 MiB by default, with a UI-adjustable cap.
3. The app compares path, byte length and last-write ticks. Unchanged source rows are reused. Gone files are removed. Changed files are extracted. Text-like inputs are read directly, HTML is simplified, and DOCX document text is read from word-processing XML within the ZIP package. PDF and image extraction are outside the allowlist.
4. `SecretDetector.Redact` processes extracted text. `Chunk` divides it into fragments around a 1,200-character target. A transaction replaces one file's old chunks and upserts tracking metadata together. The accumulated extracted UTF-8 size is checked against the cap, and final statistics are written into `meta`.
5. A query is converted into an FTS5 expression. `Search` ranks matching fragments with BM25 and asks SQLite for snippets. It normally returns up to five results within 1,800 excerpt characters. The handler limits practical query input length and produces a structured response for Gemini. Local full paths are used for tracking, while the tool presents relative paths.
6. When the session offers the tool, Gemini can ask for excerpts relevant to the current turn. The searchable index is local. An opted-in Live session receives the returned matched excerpts and source identifiers. The current retrieval algorithm is keyword-based.

### Screen selection, privacy and frame encoding

`ScreenPickerWindow.Pick` creates a modal target picker. `ScreenCapture.ListTargets` enumerates suitable display and window targets, skipping invisible, cloaked and app-private entries according to its window checks. `CapturePolicy.Check` uses known process names and title patterns for password managers and financial/payment windows. Full-display policy considers visible blocked windows on that display. Policy is evaluated against the capture target before capture. These checks depend on process and window-title signals.

`ScreenService.PickAndCaptureAsync` runs the picker on WPF's thread, waits briefly for it to disappear, and captures via `ScreenCapture`. Window capture uses `PrintWindow` and crops to the visible bounds. Monitor capture uses `BitBlt`. A failed window capture produces a failure result. Native drawing resources are cleaned up in the capture helpers. The image is downscaled to a 1,600-pixel maximum long side, encoded as an in-memory JPEG at quality 75, and paired with a 16×9 grayscale thumbnail and capture metadata.

| Screen interaction | What is kept in memory and what can be sent |
|---|---|
| One-shot from Buddy's menu | An attached `ScreenFrame` can be used with the next turn or discarded with the badge. Typed turn sends image and text together. A voice turn can send the image inside voice activity. |
| Live share | The chosen target stays selected for a limited window. While the companion is listening, a local loop samples at most once per second and suppresses near-identical frames by thumbnail difference. Hide, lock, user stop and the time limit close the share. |
| Model-requested tool | The request opens the same picker with a reason. The response is a status or an image-bearing tool result after a successful permitted selection. |
| Follow-up after a screen question | The controller marks the turn as having had screen context and can reset the Live session for the next question. |
| Presenter Privacy | Windows display affinity on the floating UI controls whether compatible external recorders show the companion itself. |

`FrameChangeDetector` compares average absolute thumbnail difference with its default threshold of 6.0 and remembers the last accepted thumbnail. `ScreenService.StopLiveShare` clears the selected target atomically. Dispatcher cleanup avoids stopping a newer share's timer if an older stop was queued. Practice mode builds its own controller without a screen source or screen tool.

## 10. Mock interview subsystem

The practice window models a structured interview rather than a continuing free-form chat. Set a role up to 100 characters, choose Mixed, Technical or Behavioral, and add an optional job description up to 3,000 characters. You can separately opt in to indexed résumé or project notes. `AppHost.StartPracticeAsync` snapshots settings, forces manual conversation mode and captions, creates its own playback buffer and temporarily locks the companion controller. When practice ends, the companion resumes according to its real Windows lock state.

```mermaid
flowchart TD
    Setup["Role, format and optional context"] --> Opening["Ask opening question"]
    Opening --> Answer["Ready for an answer"]
    Answer -->|Speak| Voice["Listen and detect speech"]
    Answer -->|Type| Text["Submit typed answer"]
    Voice --> Follow["Ask a follow-up"]
    Text --> Follow
    Follow --> Answer
    Answer -->|Finish or time limit| Feedback["Give feedback"]
    Feedback --> Fresh["Start fresh"]
    Opening -->|Failed response| Retry["Retry opening question"]
    Retry --> Opening
```

| Practice function | How it works and why |
|---|---|
| Start and opening prompt | `InterviewWindow.StartPracticeAsync` validates role and readiness, requests the host's isolated controller, subscribes to caption/status/notice events and sends the opening prompt token. The model is asked to return one question. |
| Voice answer | `Start speaking` opens the mic on demand. The controller uses onset detection, submits after five seconds of detected silence or on explicit finish, and closes a no-speech recording after 30 seconds. This preserves a natural spoken workflow with clear turn boundaries. |
| Typed answer | The answer field supports manual submission with a 2,000-character limit. This also works when the microphone is muted or unavailable. |
| Reconnect and retry | Completed answers and replies can inform a fresh practice prompt. The incomplete answer is cancelled after a lost connection. The UI offers retry for a failed opening question and lets the user repeat an interrupted answer. |
| Feedback | The debrief prompt requests one strength, one improvement and one question to retry, under 75 words in the system instruction. The session timer is 15 minutes. At expiry the app finishes the current turn and requests feedback. |
| Window and retention | Practice has its own window opacity, optional topmost, session timer and recovery controls. Minimizing or locking Windows cancels active recording. Practice captions and turns remain in app memory, while Live responses and answers cross the configured Gemini connection. The local database can retain diagnostic Live usage counts. |

`MockInterview.BuildInstruction` includes role, selected type, a sanitized job description and completed turn context. It asks for one grounded follow-up at a time and a concise debrief. `InterviewWindow.ApplyCaption` places user and assistant data in the correct UI areas. The practice session offers the knowledge tool only if the user opted in and an index is available. Its tool permissions keep the companion's memory and screen operations out of practice state.

## 11. Settings dictionary

The JSON uses the C# property names below except for `contentProtection`, which has an explicit wire name. Defaults are from `AppSettings.cs`. A null endpoint ID means the Windows default. The UI exposes user-facing sections for common options, and other values can be found in configuration code.

| JSON key | Default | What it influences |
|---|---|---|
| `Model` | `gemini-3.8-live` | Live model identifier in setup. |
| `Voice` | `Kore` | Gemini output voice. |
| `SimulatedMode` | `false` | Local scripted transport when true. |
| `CompanionName` | `Buddy` | User-facing identity and companion prompt. |
| `Personality` | `warm, curious, playful and concise` | Companion instruction style. |
| `Mode` | `PushToTalk` | Manual capture or hands-free behavior. |
| `PushToTalkHotkey` | `Ctrl+Alt+B` | Globally registered manual talk key. |
| `MicMuted` | `false` | Mic capture permission in the running app. |
| `SpeakerMuted` | `false` | Playback mute state. |
| `ShowCaptions` | `true` | Assistant caption visibility. |
| `ShowUserCaptions` | `true` | Display of the user's recognized words. |
| `IdleDisconnectSeconds` | `60` | Quiet session disconnect timing. |
| `ResponseTimeoutSeconds` | `20` | Waiting timeout used by the controller. |
| `InputDeviceId` | `null` | Windows capture endpoint. |
| `OutputDeviceId` | `null` | Windows playback endpoint and loopback selection. |
| `CaptureSystemAudio` | `false` | Enables the separate loopback event stream while listening. |
| `EchoGateFactor` | `4.0` | Raises the local VAD gate while Buddy recently played audio. |
| `AllowScreenTool` | `true` | Allows the model to request the screen picker in companion mode. |
| `LiveShareMinutes` | `10` | Automatic live sharing stop interval. |
| `BlockPasswordManagers` | `true` | Enables password-manager window checking for captures. |
| `BlockBanking` | `true` | Enables banking and payment-title checking. |
| `KnowledgeFolder` | `null` | Source folder selected for the index. |
| `KnowledgeCapMB` | `50` | Configured index budget converted from MiB to bytes. |
| `AutoSaveMemories` | `true` | Controls automatic and explicitly requested memory writes. |
| `PersistRecentContext` | `true` | Keeps bounded local conversation snippets and summary. |
| `KeepConversationHistory` | `false` | Controls the optional local history table. |
| `MemoryTokenBudget` | `400` | Approximate character-derived memory context budget. |
| `LaunchAtSignIn` | `false` | Sets per-user Windows startup behavior. |
| `GpuRendering` | `false` | Selects the GPU rendering option at start. |
| `PetScale` | `1.0` | Buddy size multiplier clamped to 0.5–2.0. |
| `Collapsed` | `false` | Shows the small status dot when true. |
| `contentProtection` | `true` | Display affinity for the floating HUD and its menus. |
| `Placement` | `null` | Saved monitor layout and relative position. |

`PetPlacementSetting` serializes `MonitorId`, `MonitorLeft`, `MonitorTop`, `MonitorWidth`, `MonitorHeight`, `RelX` and `RelY`. The monitor box captures physical geometry, and relative coordinates help recover a usable placement across work-area changes. `IsHandsFree` is derived from `Mode` and omitted from JSON. The store writes enums as strings. The desktop has separate controls for Presentation privacy and the screen tool because they govern different directions of capture.

## 12. Data exposure and retained state

| Data | On the PC | Service boundary |
|---|---|---|
| Microphone PCM | Converted into chunks and bounded queues while capture is active. | Sent to Gemini in Live voice turns. |
| System-output PCM | Separate, opt-in local callback during active microphone capture. | The current Live transport consumes its ordinary microphone queue. |
| Model audio | Playback ring and transient output events. | Streams from Gemini to Buddy in Live mode. |
| Typed input and transcripts | Active caption and turn state, with bounded companion text saved only under its memory settings. | Live typed input is sent to Gemini. The service returns transcript events for recognized speech and voice output. |
| Saved memories | Local profile, facts and bounded context in `memory.db`. | Selected data can enter Live setup or a bounded recall tool result. |
| Knowledge files | User-selected originals stay at their paths. Extracted text and file metadata are indexed locally. | Permitted sessions send matched excerpts when Gemini invokes the knowledge tool. |
| Screen pixels | JPEG, metadata and thumbnail held transiently in memory. | Approved images are delivered in an attached turn, voice frame or screen tool result. |
| Credential | Windows Credential Manager. | Read to open the configured Gemini TLS session. |
| Diagnostics | Rotated local log and separately stored usage counters. | Log text has local key scrubbing. Provider usage arrives as service metadata. |
| Practice | Active UI and completed-turn context in RAM, plus provider usage diagnostics as applicable. | In Live mode Gemini receives candidate answers and permitted context and returns the interview response. |

The design separates Windows capture privacy from provider disclosure. Presenter Privacy controls whether a compatible external capture sees the floating UI. The screen picker, voice controls and knowledge settings control what BuddyBot gives the AI service. Simulated mode is useful for exercising local UI and state transitions with scripted responses before configuring Gemini.

## 13. Build, installation, diagnostics and verification

### Building and testing

`global.json` selects .NET SDK `10.0.100` with latest-feature roll-forward and Microsoft Testing Platform. `Directory.Build.props` defines shared language and assembly properties. `Buddy.App.csproj` produces the Windows x64 WPF executable and includes the manifest, icon and sprite resources. `BuddyBot.slnx` wires the application, both libraries, test project and two tools. The solution is built without a global runtime switch. The app is explicitly built for `win-x64`.

```powershell
dotnet restore BuddyBot.slnx
dotnet build src/Buddy.App/Buddy.App.csproj -c Release -r win-x64 -warnaserror
dotnet build BuddyBot.slnx -c Release --no-restore -warnaserror
dotnet test --solution BuddyBot.slnx -c Release --no-build
```

The GitHub Actions workflow runs on `windows-latest` for pushes and pull requests, installs .NET 10 and executes those steps. The push at `64bf016` completed its Windows x64 and solution builds with **0 warnings and 0 errors** and ran **108 tests successfully with 0 skipped**. The native test checks x64 window style operations against a real HWND. Endpoint churn tests use simulated devices, and controller tests use fakes and a controlled clock. Interactive screen-share compatibility, listening with real audio devices and live Gemini usage are separate from the automated CI result. [Windows CI run 48577533259](https://github.com/mohammed-tousif/buddy_bot/actions/runs/48577533259).

### Packaging and development tools

| Item | What it does and why |
|---|---|
| `Install-Buddy.cmd` | Opens the PowerShell bootstrap from a clone or source ZIP. |
| `scripts/bootstrap-install.ps1` | Determines the repository slug, checks the latest GitHub release for a compatible ZIP, verifies a supplied SHA-256 manifest, and falls back to a source build if the release path is unavailable. It can acquire the .NET 10 SDK after consent in the script. |
| `scripts/publish.ps1` | Publishes Windows x64 framework-dependent or self-contained output and bundles the app with install support. Self-contained output includes the runtime. Framework-dependent output expects the .NET 10 Desktop Runtime. |
| `scripts/install.ps1` | Installs under the user profile, copies app files, and builds a per-user Windows shortcut. |
| `scripts/uninstall.ps1` | Removes the install. Separate switches request deletion of local data or the credential. |
| `scripts/installer.iss` | Describes the optional Inno Setup package. |
| `tools/Buddy.AssetGen` | Draws the temporary companion art and shared rig geometry into image assets. |
| `tools/Buddy.LiveCheck` | Exercises real device audio or Gemini Live with scripted examples, including reconnect and capture scenarios where supported. |
| `scripts/make-demo-audio.ps1` and `demo-audio` | Prepare repeatable audio questions and sample picture input for diagnostics. |
| `scripts/measure-perf.ps1` and `PerfDriver` | Run repeatable idle and typed-turn scenarios and sample memory, CPU, connection and response timing. Measurements are specific to the recorded environment. |
| `UiPreview` and `CaptureSelfTest` | Produce UI screenshots for review and exercise owned sample-window capture paths. They are explicit developer entry points. |

## 14. End-to-end troubleshooting map

| What the user sees | First code boundary to inspect | Evidence to look for |
|---|---|---|
| Pet launches but Talk does nothing | `HotkeyService`, tray menu, `AppHost.OnHotkeyPressed` | Registered gesture, conflicting shortcut, hidden/locked state, active practice and selected microphone. |
| Pet floats but shows in a recording | `HudWindowBehavior` and recorder's capture method | Affinity setting, actual apply result, Windows build and capture API support. |
| Audio input is missing | `WasapiMicrophone` and `StartCapture` | Input endpoint, Windows desktop mic permissions, mute, selected capture mode. |
| Mic works while system sound is silent | `AudioLoopback` | Capture System Audio setting, active listening, playback on the selected endpoint and live PCM subscribers. |
| Captions appear but speech is silent | `LiveProtocol`, `PlaybackBuffer` and `WasapiSpeaker` | Speaker mute, output endpoint, model audio event and playback device status. |
| Chat works in Simulated mode only | `GeminiLiveTransport` and `AppHost.TestConnectionAsync` | Missing credential, invalid model, quota, TLS/network problem or setup timeout. |
| Buddy fails to recall a stored preference | `MemoryService` and `MemoryStore` | Correct key and subject, active status, expiry, deletion marker, FTS query, and whether the active Live setup is stale. |
| A file is absent from knowledge search | `KnowledgeIndex` | Allowed extension, access, folder root, size, caps, redaction, unchanged-file checks and matching query terms. |
| Screen picker shows a blocked source | `CapturePolicy` and `ScreenCapture.BlockReason` | Policy toggles, window title or process, selected display contents and active target. |
| A practice response stops after the network drops | `InterviewWindow` and `OnConnectionLost` | Finished versus incomplete answer, caption state, retry control and new session setup. |

## 15. Source and reference guide

The source links in the appendices point to the pinned GitHub revision. The section on each C# file covers its purpose and declared symbols, including helper methods. An inline operation summary gives a trace into the method body and points to the exact source when implementation language matters. XAML controls, tests, build configuration, scripts and supporting assets are mapped separately. C# statements inside anonymous event handlers and lambdas follow the enclosing declaration in the referenced implementation.

- Repository snapshot and revision history. [BuddyBot at commit 64bf016](https://github.com/mohammed-tousif/buddy_bot/tree/64bf0160f695056e984d4f64a6fd2f4a62dcfb33)
- Installation, settings, module outline and running the project. [Pinned README](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/README.md)
- Earlier design notes and performance evidence. [Architecture](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/docs/ARCHITECTURE.md) and [Historical test results](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/docs/TEST-RESULTS.md)
- Native window boundaries and desktop events. [Windows extended styles](https://learn.microsoft.com/en-us/windows/win32/winmsg/extended-window-styles) and [WPF Dispatcher model](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/threading-model)
- Wire contract and credentials guidance. [Gemini Live API](https://ai.google.dev/api/live) and [Gemini audio format reference](https://docs.cloud.google.com/gemini/platform/models/live-api/send-audio-video-streams)


## Appendix A — C# code reference

Each file starts with its responsibility. The numbered source links open the exact revision and declaration. Operation notes show calls, guards, state writes and results. A call list may include callbacks or deferred work. Fields and properties are grouped by owning type. Follow the linked source for individual branches.

### Buddy.App

#### Buddy.App/App.xaml.cs

WPF entry point. Keeps a single visible companion per Windows session, forwards a second launch to the first instance and owns the AppHost and application shutdown. [App.xaml.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/App.xaml.cs).

- **`class App`** [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/App.xaml.cs#L8). Interfaces or base types `Application`.
- `void OnStartup(StartupEventArgs e)` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/App.xaml.cs#L13). Calls `OnStartup`, `_single.SignalFirstInstance`, `Shutdown`, `_host.Start`, `_single.ListenForActivation`. Checks `!_single.IsFirst`, `!Dispatcher.HasShutdownStarted`. Writes `_single`, `_host`.
- `void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/App.xaml.cs#L32). Calls `Log.Error`. Writes `e.Handled`.
- `void OnExit(ExitEventArgs e)` [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/App.xaml.cs#L38). Calls `Dispose`, `OnExit`.

**App state and signals**

`SingleInstance? _single` [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/App.xaml.cs#L10), `AppHost? _host` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/App.xaml.cs#L11).


#### Buddy.App/AppHost.cs

Composition root. Wires stores, transport, controllers, hardware, desktop menus and Dispatcher callbacks. The companion and practice state are coordinated here so a practice recording owns focus for audio without creating duplicate sessions. [AppHost.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs).

- **`class AppHost`** [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L23). Composition root and owner of every long-lived object. Secondary windows are created on demand and released on close. The pet window appears first; services initialize right after so the pet is visible immediately. Interfaces or base types `IDisposable`.
- **`enum Cmd`** [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L25). Values `ToggleVisible = 1`, `MuteMic`, `MuteSpeaker`, `HandsFree`, `Chat`, `Memory`, `Settings`, `Stop`, `Quit`, `TalkHint`, `SizeSmall`, `SizeMedium`, `SizeLarge`, `CaptureExclusion`, `LookOnce`, `LiveShare`, `MockInterview`, `ClickThrough`.
- `AppHost(string[] args)` [49](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L49). Calls `TimeSpan.FromMilliseconds`, `_saveDebounce.Stop`, `SaveSettingsNow`, `_displayDebounce.Stop`, `_pet.EnsureVisiblePlacement`. Writes `_args`, `_saveDebounce`, `Interval`, `_displayDebounce`.
- `void Start()` [72](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L72). Calls `AppPaths.Default`, `Log.Init`, `Log.Info`, `typeof(AppHost).Assembly.GetName`, `_settingsStore.Load`. Checks `!Settings.GpuRendering && !_args.Contains("--gpu-render")`. Writes `Paths`, `_settingsStore`, `Settings`, `System.Windows.Media.RenderOptions.ProcessRenderMode`.
- `void InitializeServices()` [93](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L93). Connects the loaded settings and local stores to UI, tray, screen, transport and audio factories, then opens requested diagnostic or secondary windows. Calls `IsNullOrEmpty`, `SafeReadKey`, `Path.Combine`, `PostToUi`, `OnStatus`. Checks `_quitting`, `!_quitting`. Writes `_hasKey`, `Store`, `Memory`, `Screen`.
- `void PostToUi(Action work)` [172](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L172). Calls `_dispatcher.BeginInvoke`, `work`. Checks `_dispatcher.HasShutdownStarted`, `!_quitting`.
- `string? SafeReadKey()` [181](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L181). Calls `Credentials.Read`, `Log.Error`.
- `void ShowPet()` [189](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L189). Calls `_pet.Show`, `_pet.EnsureVisiblePlacement`, `_pet.SetRenderingPaused`, `SetHidden`. Checks `_quitting`, `!_pet.IsVisible`.
- `void HidePet()` [198](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L198). Calls `_pet.Hide`, `_pet.SetRenderingPaused`, `SetHidden`. Checks `_quitting`.
- `void ToggleVisible()` [206](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L206). Calls `HidePet`, `ShowPet`. Checks `_pet.IsVisible`.
- `void OnHotkeyPressed()` [212](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L212). Calls `ShowPet`, `PushToTalkDown`. Checks `_quitting || _practice is not null`, `!_pet.IsVisible`.
- `void ShowMenu(IntPtr owner, bool fromHud = false)` [221](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L221). Calls `Math.Abs`, `_pet.ShowHudMenu`, `ExecuteMenuCommand`, `PopupMenu.Show`. Checks `_quitting`, `fromHud`.
- `void ExecuteMenuCommand(int command)` [263](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L263). Calls `ToggleVisible`, `_pet.ToggleClickThrough`, `ToggleMic`, `ToggleSpeaker`, `SetHandsFree`. Checks `_quitting`. Writes `_`.
- `Task LookAtScreenOnceAsync()` [291](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L291). Picker → one screenshot, attached to the user's next spoken or typed turn. Calls `Screen.PickAndCaptureAsync`, `Controller.AttachScreenFrame`, `_pet.ShowNotice`, `Shorten`, `TimeSpan.FromSeconds`. Checks `Screen is null || Controller is null || _practice is not null`, `_practice is not null`.
- `void ToggleLiveShare()` [311](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L311). Calls `Screen.StopLiveShare`, `_pet.ShowNotice`, `Screen.StartLiveShareInteractive`, `Shorten`, `TimeSpan.FromSeconds`. Checks `Screen is null || Controller is null || _practice is not null`, `Screen.IsLiveSharing`.
- `Task PetPreviewAsync(string petPath, string ringPath)` [325](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L325). Calls `_pet.RenderPreviewAsync`. Expression `_pet.RenderPreviewAsync(petPath, ringPath)`.
- `string Shorten(string s)` [327](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L327). Expression `s.Length > 40 ? s[..40] + "…" : s`.
- `Task<IndexResult?> ReindexKnowledgeAsync(Action<string>? progress)` [332](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L332). (Re)indexes the knowledge folder in the background. Progress messages arrive on the UI thread. Calls `IsNullOrEmpty`, `Cancel`, `Math.Clamp`, `progress`, `Task.Run`. Checks `Knowledge is null || string.IsNullOrEmpty(folder)`, `!_quitting && !cts.IsCancellationRequested`. Writes `_indexing`.
- `void ClearKnowledge()` [363](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L363). Calls `Cancel`, `Clear`.
- `void SetPetScale(double scale)` [369](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L369). Calls `_pet.SetScale`, `ScheduleSave`.
- `void PreviewPetScale(double scale)` [376](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L376). Live preview from the Settings slider; not persisted until Save. Calls `_pet.SetScale`. Checks `!_quitting`.
- `void SetContentProtection(bool enabled)` [381](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L381). Calls `_pet.SetContentProtection`, `ScheduleSave`. Writes `Settings.ContentProtection`.
- `void ToggleMic()` [388](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L388). Calls `SetMicMuted`. Expression `Controller?.SetMicMuted(!(Controller.Status.MicMuted))`.
- `void ToggleSpeaker()` [389](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L389). Calls `SetSpeakerMuted`. Expression `Controller?.SetSpeakerMuted(!(Controller.Status.SpeakerMuted))`.
- `void SetHandsFree(bool on)` [391](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L391). Calls `ScheduleSave`, `ApplySettings`, `_pet.ShowNotice`, `TimeSpan.FromSeconds`. Writes `Settings.Mode`.
- `void OpenChat()` [401](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L401). Calls `_chat.ShowNear`. Checks `Controller is null || _practice is not null`, `_chat is null`. Writes `_chat`.
- `void OpenInterview()` [412](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L412). Calls `window.SetWindowsLocked`, `EndPracticeAsync`, `window.Show`, `_interview.Activate`. Checks `Controller is null || _quitting`, `_interview is null`. Writes `_interview`, `_`, `_interview.WindowState`.
- `Task<ConversationController?> StartPracticeAsync(InterviewWindow owner, MockInterview interview, bool useNotes)` [430](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L430). Constructs a separate practice controller and pauses the companion so one user answer has one capture and Live state owner. Calls `Settings.Clone`, `TimeSpan.FromSeconds`, `Close`, `companion.SetSessionLocked`, `companion.FlushAsync`. Checks `_practiceEnding is not null`, `_quitting || _windowsLocked || _interview != owner || _practice is not null || Contr…`. Writes `settings.Mode`, `settings.ShowCaptions`, `settings.ShowUserCaptions`, `_practice`.
- `Task EndPracticeAsync()` [461](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L461). Calls `DisposePracticeAsync`. Checks `_practiceEnding is { IsCompleted: false }`, `_practice is not { } practice`. Writes `_practiceEnding`.
- `Task DisposePracticeAsync(ConversationController practice)` [468](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L468). Calls `practice.DisposeAsync`, `Log.Error`, `SetSessionLocked`. Checks `!_quitting`. Writes `_practice`.
- `void OpenSettings()` [479](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L479). Calls `_settingsWindow.Show`, `_settingsWindow.Activate`. Checks `_settingsWindow is null`. Writes `_settingsWindow`.
- `void OpenMemory()` [490](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L490). Calls `_memoryWindow.Show`, `_memoryWindow.Activate`. Checks `Memory is null`, `_memoryWindow is null`. Writes `_memoryWindow`.
- `IAudioDeviceCatalog GetDevices()` [502](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L502). Writes `Devices`. Expression `Devices ??= new WasapiDeviceCatalog()`.
- `void ApplySettings(AppSettings updated)` [506](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L506). Calls `Where`, `GetProperties`, `prop.SetValue`, `prop.GetValue`, `_pet.SetScale`. Checks `Controller is not null`. Writes `Settings.Placement`, `Settings.Collapsed`.
- `void RegisterHotkey()` [528](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L528). Calls `_hotkey.Register`, `_pet.ShowNotice`, `TimeSpan.FromSeconds`. Checks `_hotkey is null`, `!_hotkey.Register(Settings.PushToTalkHotkey)`.
- `void SaveKey(string key)` [535](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L535). Calls `Credentials.Write`, `Log.Info`. Writes `_hasKey`.
- `void RemoveKey()` [542](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L542). Calls `Credentials.Delete`, `Log.Info`. Writes `_hasKey`.
- `Task<string> TestConnectionAsync(string? candidateKey, string model)` [550](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L550). Opens a real Live session with the given key and model, then closes it. Never logs the key. Calls `IsNullOrWhiteSpace`, `SafeReadKey`, `candidateKey.Trim`, `IsNullOrEmpty`, `TimeSpan.FromSeconds`. Checks `string.IsNullOrEmpty(key)`.
- `void ScheduleSave()` [571](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L571). Calls `_saveDebounce.Stop`, `_saveDebounce.Start`.
- `void SaveSettingsNow()` [577](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L577). Calls `_settingsStore.Save`, `Log.Error`.
- `void OnStatus(PetStatus s)` [585](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L585). Calls `_pet.UpdateStatus`, `UpdateStatus`, `UpdateTooltip`, `ScheduleSave`. Checks `_savedMutes != (s.MicMuted, s.SpeakerMuted)`. Writes `_savedMutes`, `Settings.MicMuted`, `Settings.SpeakerMuted`.
- `void UpdateTooltip(PetStatus s)` [601](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L601). Calls `SetTooltip`, `PetStateDeriver.Describe`. Expression `_tray?.SetTooltip($"{Settings.CompanionName} — {PetStateDeriver.Describe(s)}")`.
- `void OnCaption(Caption c)` [604](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L604). Calls `_pet.ShowCaption`, `AddCaption`.
- `Task QuitAsync()` [612](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L612). Calls `Log.Info`, `StopLiveShare`, `Close`, `_pet.CloseForReal`, `EndPracticeAsync`. Checks `_quitting`, `Controller is not null`. Writes `_quitting`, `Controller`.
- `void Dispose()` [632](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L632). Calls `_saveDebounce.Stop`, `_displayDebounce.Stop`, `SaveSettingsNow`, `Dispose`, `Cancel`. Checks `_disposed`, `Settings is not null`. Writes `_disposed`, `_quitting`.
- `void ShutdownController(ConversationController? controller)` [655](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L655). Calls `GetResult`, `GetAwaiter`, `AsTask`, `controller.DisposeAsync`, `Log.Error`. Checks `controller is null`.

**AppHost state and signals**

`string[] _args` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L27), `Stopwatch _startup (_startup = Stopwatch.StartNew())` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L28), `DispatcherTimer _saveDebounce` [29](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L29), `DispatcherTimer _displayDebounce` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L30), `SettingsStore _settingsStore (_settingsStore = null!)` [31](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L31), `PetWindow _pet (_pet = null!)` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L32), `SystemMessageWindow? _messages` [33](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L33).

`TrayIcon? _tray` [34](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L34), `HotkeyService? _hotkey` [35](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L35), `HudHotkeys? _hudHotkeys` [36](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L36), `ChatWindow? _chat` [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L37), `InterviewWindow? _interview` [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L38), `ConversationController? _practice` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L39), `Task? _practiceEnding` [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L40).

`bool _windowsLocked` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L41), `SettingsWindow? _settingsWindow` [42](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L42), `MemoryWindow? _memoryWindow` [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L43), `bool _hasKey` [44](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L44), `bool _quitting` [45](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L45), `bool _disposed` [46](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L46), `Dispatcher _dispatcher (_dispatcher = Application.Current.Dispatcher)` [47](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L47).

`AppPaths Paths = null!` [58](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L58), `AppSettings Settings = null!` [59](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L59), `CredentialStore Credentials = new()` [60](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L60), `MemoryStore? Store` [61](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L61), `MemoryService? Memory` [62](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L62), `ConversationController? Controller` [63](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L63), `PlaybackBuffer Playback = new(TimeSpan.FromSeconds(60))` [64](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L64).

`bool HasKey` [65](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L65), `bool IsPetVisible` [66](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L66), `IAudioDeviceCatalog? Devices` [67](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L67), `ScreenService? Screen` [68](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L68), `KnowledgeIndex? Knowledge` [69](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L69), `CancellationTokenSource? _indexing` [70](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L70), `(bool, bool)? _savedMutes` [599](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/AppHost.cs#L599).


#### Buddy.App/CaptureSelfTest.cs

Diagnostic path for controlled test-window captures. Creates sample windows and tests what selected capture and policy paths return without treating developer screenshots as normal conversation storage. [CaptureSelfTest.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/CaptureSelfTest.cs).

- **`class CaptureSelfTest`** [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/CaptureSelfTest.cs#L17). Developer self-test (--capture-selftest <outDir>): opens its OWN topmost window with known text, captures it with both capture paths (PrintWindow and screen BitBlt), checks the blocklist, saves the two JPEGs of that test window only, logs the results and exits. It never captures the user's other windows.
- `Task RunAsync(string outDir)` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/CaptureSelfTest.cs#L19). Calls `Directory.CreateDirectory`, `window.Show`, `Task.Delay`, `Native.GetWindowRect`, `Log.Info`. Checks `result.Frame is { } f`. Writes `Title`, `Width`, `Height`, `Topmost`.

#### Buddy.App/EyesView.cs

Draws the visor and eyes using BuddyRig geometry. Visual properties feed WPF rendering and variation across movement, expressive state and eye tracking. [EyesView.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs).

- **`class EyesView`** [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L13). Buddy's live eyes: two glowing shapes drawn directly with a DrawingContext on the dark visor of the eyeless body sprite. Open eyes are ovals that slide toward Look (with a bright spot that rolls further the same way); smiling eyes are arcs (while speaking, or while the mouse is on him). Openness drives blinking. No child elements and frozen brushes; it only re-renders when something actually changes. Interfaces or base types `FrameworkElement`.
- **`record Paint(Brush Core, Brush Halo, Brush Spot, Pen Arc, Pen ArcHalo)`** [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L15). Carries the values in its declaration.
- `EyesView()` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L25). Writes `IsHitTestVisible`. Expression `IsHitTestVisible = false`.
- `void OnRender(DrawingContext dc)` [66](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L66). Calls `dc.PushTransform`, `BuddyRig.EyeCenterY`, `arc.Open`, `g.BeginFigure`, `g.QuadraticBezierTo`. Checks `ActualWidth <= 0`, `happy`.
- `Paint Make(Color core, byte haloAlpha, byte spotAlpha)` [106](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L106). Calls `Freeze`, `Color.FromArgb`. Writes `StartLineCap`, `EndLineCap`.
- `T Freeze<T>(T f)` [116](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L116). Calls `f.Freeze`.

**EyesView state and signals**

`Paint Bright (Bright = Make(Color.FromRgb(0x7D, 0xF9, 0xFF), 64, 215))` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L17), `Paint Dimmed (Dimmed = Make(Color.FromRgb(0xA6, 0xC6, 0xCC), 34, 110))` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L18), `EyePose _pose (_pose = BuddyRig.Idle(0))` [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L20), `Vector _look` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L21), `double _openness (_openness = 1)` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L22), `bool _dim, _petted` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L23), `EyePose Pose` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L27).

`Vector Look` [34](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L34), `double Openness` [46](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L46), `bool Dim` [53](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L53), `bool Petted` [60](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/EyesView.cs#L60).


#### Buddy.App/HudMenu.cs

Builds the non-focusable right-click menu from command descriptors. Positions it inside the monitor work area and disposes the pointer timer and native association when it closes. [HudMenu.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/HudMenu.cs).

- **`class HudMenu`** [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/HudMenu.cs#L10). Mouse-operated HUD menu that leaves keyboard input with the foreground window. Interfaces or base types `Window`.
- `HudMenu(IEnumerable<PopupMenu.Item> items, bool contentProtection, Action<int> select)` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/HudMenu.cs#L18). Calls `rows.Children.Add`, `Close`, `select`, `SetResourceReference`, `Native.GetCursorPos`. Checks `item.Id == 0`, `contentProtection`. Writes `WindowStyle`, `ResizeMode`, `ShowInTaskbar`, `ShowActivated`.
- `void CheckPointer(object? sender, EventArgs e)` [79](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/HudMenu.cs#L79). Calls `Native.GetCursorPos`, `Native.GetWindowRect`, `Close`. Checks `_hwnd != IntPtr.Zero && Native.GetCursorPos(out var pointer) && Native.GetWindowRect…`.

**HudMenu state and signals**

`DispatcherTimer _pointerCheck` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/HudMenu.cs#L12), `IntPtr _hwnd` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/HudMenu.cs#L16).


#### Buddy.App/Interop/DesktopServices.cs

Collects monitor enumeration, push-to-talk registration/release polling, per-session single-instance activation and sign-in registry management. Keeps Windows mechanisms outside the conversation domain. [DesktopServices.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs).

- **`class MonitorService`** [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L11). Enumerates displays in physical pixels with their work areas and DPI scale.
- `List<MonitorDesc> GetMonitors()` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L13). Calls `Native.EnumDisplayMonitors`, `System.Runtime.InteropServices.Marshal.SizeOf`, `Native.GetMonitorInfo`, `Native.GetDpiForMonitor`, `list.Add`. Checks `!Native.GetMonitorInfo(h, ref info)`. Writes `cbSize`.
- `PixelRect ToRect(Native.RECT r)` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L27). Expression `new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top)`.
- **`class HotkeyService`** [34](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L34). Global hold-to-talk hotkey. RegisterHotKey reports only the press, so release is detected by polling the key state every 30 ms while held (no low-level keyboard hook is installed). Interfaces or base types `IDisposable`.
- `HotkeyService(SystemMessageWindow window)` [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L43). Calls `TimeSpan.FromMilliseconds`, `Native.GetAsyncKeyState`, `_poll.Stop`. Checks `(Native.GetAsyncKeyState(_vk) & 0x8000) != 0`. Writes `_window`, `_poll`, `Interval`, `_held`.
- `void OnHotkey(int id)` [57](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L57). Calls `_poll.Start`. Checks `id != HotkeyId || !_registered || _held`. Writes `_held`.
- `bool Register(string gesture)` [70](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L70). Calls `Equals`, `Unregister`, `TryParse`, `HudHotkeys.IsReserved`, `Log.Warn`. Checks `_registered && string.Equals(CurrentGesture, gesture, StringComparison.OrdinalIgnore…`, `!TryParse(gesture, out var mods, out var vk) || HudHotkeys.IsReserved(mods, vk)`. Writes `_vk`, `_registered`, `CurrentGesture`.
- `void Unregister()` [86](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L86). Calls `Native.UnregisterHotKey`, `_poll.Stop`. Checks `_registered`, `_held`. Writes `_registered`, `CurrentGesture`, `_held`.
- `bool TryParse(string gesture, out uint modifiers, out int vk)` [94](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L94). Calls `gesture.Split`, `raw.ToLowerInvariant`, `Enum.TryParse`, `KeyInterop.VirtualKeyFromKey`. Checks `!Enum.TryParse<Key>(raw, ignoreCase: true, out var key)`. Writes `modifiers`, `vk`.
- `void Dispose()` [115](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L115). Calls `Unregister`.
- **`class SingleInstance`** [123](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L123). Single instance per user session; a second launch asks the first to show the pet. Interfaces or base types `IDisposable`.
- `SingleInstance(string name)` [129](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L129). Writes `_mutex`, `IsFirst`, `_activate`.
- `void SignalFirstInstance()` [138](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L138). Calls `_activate.Set`. Expression `_activate.Set()`.
- `void ListenForActivation(Action onActivate)` [140](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L140). Calls `ThreadPool.RegisterWaitForSingleObject`, `onActivate`. Writes `_wait`.
- `void Dispose()` [143](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L143). Calls `Unregister`, `_activate.Dispose`, `_mutex.ReleaseMutex`, `_mutex.Dispose`. Checks `IsFirst`.
- **`class AutoStart`** [153](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L153). Optional launch at Windows sign-in via the per-user Run key (off by default).
- `void Apply(bool enabled)` [158](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L158). Calls `Registry.CurrentUser.OpenSubKey`, `Registry.CurrentUser.CreateSubKey`, `key.SetValue`, `key.GetValue`, `key.DeleteValue`. Checks `enabled`, `key.GetValue(ValueName) is not null`.

**HotkeyService state and signals**

`int HotkeyId (HotkeyId = 0xB0D1)` [36](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L36), `SystemMessageWindow _window` [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L37), `DispatcherTimer _poll` [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L38), `int _vk` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L39), `bool _registered` [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L40), `bool _held` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L41), `event Action? Pressed` [65](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L65).

`event Action? Released` [66](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L66), `string? CurrentGesture` [68](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L68).

**SingleInstance state and signals**

`Mutex _mutex` [125](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L125), `EventWaitHandle _activate` [126](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L126), `RegisteredWaitHandle? _wait` [127](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L127), `bool IsFirst` [136](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L136).

**AutoStart state and signals**

`string RunKey (RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run")` [155](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L155), `string ValueName (ValueName = "BuddyBot")` [156](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/DesktopServices.cs#L156).


#### Buddy.App/Interop/HudHotkeys.cs

Small registration policy for visibility and click-through. Registers the two IDs separately, publishes availability and removes only active registrations. [HudHotkeys.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs).

- **`interface IHotkeyWindow`** [5](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L5).
- `bool RegisterHotkey(int id, uint modifiers, uint key)` [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L8). Declares a Windows API boundary or a generated native binding.
- `void UnregisterHotkey(int id)` [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L9). Declares a Windows API boundary or a generated native binding.
- **`class HudHotkeys`** [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L13). Toggle shortcuts use separate registrations from the hold-to-talk shortcut. Interfaces or base types `IDisposable`.
- `HudHotkeys(IHotkeyWindow window, Action toggleVisibility, Action toggleClickThrough)` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L24). Calls `Register`. Writes `_window`, `_toggleVisibility`, `_toggleClickThrough`, `VisibilityRegistered`.
- `bool IsReserved(uint modifiers, int virtualKey)` [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L37). Expression `modifiers == Modifiers && virtualKey is 'H' or 'L'`.
- `bool Register(int id, uint key, string gesture)` [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L40). Calls `_window.RegisterHotkey`, `Log.Warn`, `System.Runtime.InteropServices.Marshal.GetLastWin32Error`. Checks `_window.RegisterHotkey(id, Modifiers | Native.MOD_NOREPEAT, key)`.
- `void OnHotkey(int id)` [47](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L47). Calls `_toggleVisibility`, `_toggleClickThrough`. Checks `id == VisibilityId && VisibilityRegistered`, `id == ClickThroughId && ClickThroughRegistered`.
- `void Dispose()` [53](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L53). Calls `_window.UnregisterHotkey`. Checks `_disposed`, `VisibilityRegistered`. Writes `_disposed`.

**IHotkeyWindow state and signals**

`event Action<int>? Hotkey` [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L7).

**HudHotkeys state and signals**

`int VisibilityId, ClickThroughId (VisibilityId = 0xB0D2, ClickThroughId = 0xB0D3)` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L15), `string VisibilityGesture, ClickThroughGesture (VisibilityGesture = "Ctrl+Shift+H", ClickThroughGesture = "Ctr…` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L16), `uint Modifiers (Modifiers = Native.MOD_CONTROL | Native.MOD_SHIFT)` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L17), `IHotkeyWindow _window` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L19), `Action _toggleVisibility` [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L20), `Action _toggleClickThrough` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L21), `bool _disposed` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L22).

`bool VisibilityRegistered` [34](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L34), `bool ClickThroughRegistered` [35](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudHotkeys.cs#L35).


#### Buddy.App/Interop/HudWindowBehavior.cs

Shared window behavior applied after HWND creation. Sets capture affinity, transparency and no-activate styles, hooks native messages and updates click-through atomically with existing style bits. [HudWindowBehavior.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudWindowBehavior.cs).

- **`class HudWindowBehavior`** [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudWindowBehavior.cs#L10).
- `void ConfigureTransparency(Window window)` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudWindowBehavior.cs#L17). Calls `Color.FromRgb`. Writes `window.AllowsTransparency`, `window.Background`.
- `IntPtr Initialize(Window window, bool transparent = true, HwndSourceHook? windowHook = null)` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudWindowBehavior.cs#L23). Applies the post-creation native HUD styles and attaches activation and caller hooks for the lifetime of this HWND. Calls `Native.TryUpdateExtendedStyle`, `Log.Warn`, `Marshal.GetLastPInvokeError`, `HwndSource.FromHwnd`, `source.AddHook`. Checks `hwnd == IntPtr.Zero`, `transparent && UsesColorKey`. Writes `window.Cursor`, `window.ForceCursor`.
- `void Detach(object? sender, EventArgs args)` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudWindowBehavior.cs#L39). Declares a Windows API boundary or a generated native binding.
- `bool ApplyContentProtection(IntPtr hwnd, bool enabled)` [57](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudWindowBehavior.cs#L57). Requests Windows display affinity and checks the reported state where Windows provides it. Calls `Native.SetWindowDisplayAffinity`, `Log.Warn`, `Marshal.GetLastWin32Error`, `Native.GetWindowDisplayAffinity`. Checks `hwnd == IntPtr.Zero`, `!Native.SetWindowDisplayAffinity(hwnd, affinity)`.
- `bool SetClickThrough(IntPtr hwnd, bool enabled)` [76](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudWindowBehavior.cs#L76). Calls `Native.TryUpdateExtendedStyle`, `Log.Warn`, `Marshal.GetLastPInvokeError`. Checks `hwnd == IntPtr.Zero`, `!succeeded`.
- `IntPtr NoActivate(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)` [86](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudWindowBehavior.cs#L86). Checks `msg != Native.WM_MOUSEACTIVATE`. Writes `handled`.

**HudWindowBehavior state and signals**

`bool UsesColorKey` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudWindowBehavior.cs#L14), `uint ColorKey (ColorKey = 0x00030201)` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/HudWindowBehavior.cs#L15).


#### Buddy.App/Interop/Native.cs

Win32 declarations, constants, layouts and pointer-sized style wrappers used by the desktop project. The wrappers check the last error where a zero return can also mean success. [Native.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs).

- **`class Native`** [5](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L5).
- **`struct RECT`** [48](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L48).
- **`struct POINT`** [51](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L51).
- **`struct MONITORINFOEX`** [54](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L54).
- **`delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data)`** [64](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L64). Defines the callback signature.
- `nint GetWindowLongPtr(nint hWnd, int index)` [68](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L68). Declares a Windows API boundary or a generated native binding.
- `nint SetWindowLongPtr(nint hWnd, int index, nint value)` [71](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L71). Declares a Windows API boundary or a generated native binding.
- `bool TryGetExtendedStyle(nint hwnd, out uint style)` [75](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L75). Calls `GetWindowLongPtr`, `Marshal.GetLastPInvokeError`. Writes `style`.
- `bool TryUpdateExtendedStyle(nint hwnd, uint add = 0, uint remove = 0)` [82](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L82). Calls `TryGetExtendedStyle`, `SetWindowLongPtr`, `Marshal.GetLastPInvokeError`. Checks `!TryGetExtendedStyle(hwnd, out var previous)`, `next == previous`.
- `bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags)` [91](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L91). Declares a Windows API boundary or a generated native binding.
- `bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags)` [95](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L95). Declares a Windows API boundary or a generated native binding.
- `bool GetWindowRect(IntPtr hWnd, out RECT rect)` [99](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L99). Declares a Windows API boundary or a generated native binding.
- `bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data)` [103](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L103). Declares a Windows API boundary or a generated native binding.
- `bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info)` [107](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L107). Declares a Windows API boundary or a generated native binding.
- `int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY)` [111](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L111). Declares a Windows API boundary or a generated native binding.
- `bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk)` [114](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L114). Declares a Windows API boundary or a generated native binding.
- `bool UnregisterHotKey(IntPtr hWnd, int id)` [118](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L118). Declares a Windows API boundary or a generated native binding.
- `short GetAsyncKeyState(int vKey)` [122](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L122). Declares a Windows API boundary or a generated native binding.
- `bool WTSRegisterSessionNotification(IntPtr hWnd, int flags)` [125](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L125). Declares a Windows API boundary or a generated native binding.
- `bool WTSUnRegisterSessionNotification(IntPtr hWnd)` [129](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L129). Declares a Windows API boundary or a generated native binding.
- `int RegisterWindowMessage(string name)` [133](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L133). Declares a Windows API boundary or a generated native binding.
- `IntPtr CreatePopupMenu()` [136](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L136). Declares a Windows API boundary or a generated native binding.
- `bool AppendMenu(IntPtr hMenu, uint flags, UIntPtr id, string? text)` [139](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L139). Declares a Windows API boundary or a generated native binding.
- `int TrackPopupMenuEx(IntPtr hMenu, uint flags, int x, int y, IntPtr hWnd, IntPtr tpm)` [143](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L143). Declares a Windows API boundary or a generated native binding.
- `bool DestroyMenu(IntPtr hMenu)` [146](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L146). Declares a Windows API boundary or a generated native binding.
- `bool SetForegroundWindow(IntPtr hWnd)` [150](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L150). Declares a Windows API boundary or a generated native binding.
- `bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam)` [154](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L154). Declares a Windows API boundary or a generated native binding.
- `bool GetCursorPos(out POINT point)` [158](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L158). Declares a Windows API boundary or a generated native binding.
- `IntPtr LoadImage(IntPtr hInst, string name, uint type, int cx, int cy, uint flags)` [162](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L162). Declares a Windows API boundary or a generated native binding.
- `IntPtr LoadIcon(IntPtr hInst, IntPtr name)` [165](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L165). Declares a Windows API boundary or a generated native binding.
- `bool DestroyIcon(IntPtr hIcon)` [168](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L168). Declares a Windows API boundary or a generated native binding.
- `int GetSystemMetricsForDpi(int index, uint dpi)` [172](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L172). Declares a Windows API boundary or a generated native binding.
- `uint GetDpiForSystem()` [175](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L175). Declares a Windows API boundary or a generated native binding.
- `bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity)` [180](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L180). Declares a Windows API boundary or a generated native binding.
- `bool GetWindowDisplayAffinity(IntPtr hWnd, out uint affinity)` [184](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L184). Declares a Windows API boundary or a generated native binding.

**Native state and signals**

`int GWL_EXSTYLE (GWL_EXSTYLE = -20)` [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L7), `int WS_POPUP (WS_POPUP = unchecked((int)0x80000000))` [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L8), `int WS_EX_TRANSPARENT (WS_EX_TRANSPARENT = 0x00000020)` [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L9), `int WS_EX_APPWINDOW (WS_EX_APPWINDOW = 0x00040000)` [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L10), `int WS_EX_TOOLWINDOW (WS_EX_TOOLWINDOW = 0x00000080)` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L11), `int WS_EX_NOACTIVATE (WS_EX_NOACTIVATE = 0x08000000)` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L12), `int WS_EX_TOPMOST (WS_EX_TOPMOST = 0x00000008)` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L13).

`int WS_EX_LAYERED (WS_EX_LAYERED = 0x00080000)` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L14), `uint LWA_COLORKEY (LWA_COLORKEY = 0x00000001)` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L15), `uint LWA_ALPHA (LWA_ALPHA = 0x00000002)` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L16), `int WM_NULL (WM_NULL = 0x0000)` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L18), `int WM_DISPLAYCHANGE (WM_DISPLAYCHANGE = 0x007E)` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L19), `int WM_SETTINGCHANGE (WM_SETTINGCHANGE = 0x001A)` [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L20), `int WM_DPICHANGED (WM_DPICHANGED = 0x02E0)` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L21).

`int WM_HOTKEY (WM_HOTKEY = 0x0312)` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L22), `int WM_WTSSESSION_CHANGE (WM_WTSSESSION_CHANGE = 0x02B1)` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L23), `int WM_POWERBROADCAST (WM_POWERBROADCAST = 0x0218)` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L24), `int WM_LBUTTONUP (WM_LBUTTONUP = 0x0202)` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L25), `int WM_RBUTTONUP (WM_RBUTTONUP = 0x0205)` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L26), `int WM_CONTEXTMENU (WM_CONTEXTMENU = 0x007B)` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L27), `int WM_MOUSEACTIVATE (WM_MOUSEACTIVATE = 0x0021)` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L28).

`int MA_NOACTIVATE (MA_NOACTIVATE = 3)` [29](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L29), `int WM_APP (WM_APP = 0x8000)` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L30), `int SPI_SETWORKAREA (SPI_SETWORKAREA = 0x002F)` [31](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L31), `int WTS_SESSION_LOCK (WTS_SESSION_LOCK = 0x7)` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L32), `int WTS_SESSION_UNLOCK (WTS_SESSION_UNLOCK = 0x8)` [33](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L33), `uint SWP_NOSIZE (SWP_NOSIZE = 0x0001)` [35](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L35), `uint SWP_NOZORDER (SWP_NOZORDER = 0x0004)` [36](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L36).

`uint SWP_NOACTIVATE (SWP_NOACTIVATE = 0x0010)` [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L37), `uint MONITOR_DEFAULTTONEAREST (MONITOR_DEFAULTTONEAREST = 2)` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L39), `int VK_LBUTTON (VK_LBUTTON = 0x01)` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L41), `uint MOD_ALT, MOD_CONTROL, MOD_SHIFT, MOD_WIN, MOD_NOREPEAT` [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L43), `uint MF_STRING, MF_SEPARATOR, MF_CHECKED, MF_GRAYED (MF_STRING = 0x0, MF_SEPARATOR = 0x800, MF_CHECKED = 0x8,…` [45](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L45), `uint TPM_RIGHTBUTTON, TPM_RETURNCMD, TPM_NONOTIFY, TPM_BOTTOMALIGN` [46](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L46), `uint WDA_NONE, WDA_EXCLUDEFROMCAPTURE (WDA_NONE = 0x0, WDA_EXCLUDEFROMCAPTURE = 0x11)` [178](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L178).

`uint IMAGE_ICON (IMAGE_ICON = 1)` [188](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L188), `uint LR_LOADFROMFILE (LR_LOADFROMFILE = 0x10)` [189](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L189), `int SM_CXSMICON (SM_CXSMICON = 49)` [190](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L190).

**RECT state and signals**

`int Left, Top, Right, Bottom` [49](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L49).

**POINT state and signals**

`int X, Y` [52](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L52).

**MONITORINFOEX state and signals**

`int cbSize` [57](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L57), `RECT rcMonitor` [58](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L58), `RECT rcWork` [59](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L59), `uint dwFlags` [60](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L60), `string szDevice` [61](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/Native.cs#L61).


#### Buddy.App/Interop/ScreenCapture.cs

Enumerates targets, checks their current policy, captures through GDI, encodes JPEG and derives a thumbnail. Native DC and bitmap cleanup is centralized here. [ScreenCapture.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs).

- **`enum CaptureKind`** [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L13). Values `Window`, `Monitor`.
- **`record CaptureTarget(CaptureKind Kind, IntPtr Handle, string Title, string ProcessName, PixelRect Bounds)`** [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L16). Something the user can choose to share: one top-level window, or one whole display. Carries the values in its declaration.
- **`class ScreenCapture`** [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L25). Window/display enumeration and capture with GDI (PrintWindow with PW_RENDERFULLCONTENT for windows, BitBlt for displays). Frames are downscaled to ≤1600 px and JPEG-encoded in memory; nothing is written to disk.
- `List<CaptureTarget> ListTargets()` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L30). Calls `EnumWindows`, `IsWindowVisible`, `IsIconic`, `GetWindow`, `Native.TryGetExtendedStyle`. Checks `!IsWindowVisible(hwnd) || IsIconic(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero`, `Native.TryGetExtendedStyle(hwnd, out var style) && (style & Native.WS_EX_TOOLWINDOW)…`. Writes `process`, `nameCache[pid]`.
- `string? BlockReason(CaptureTarget target, CapturePolicy policy)` [65](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L65). Why a target may not be shared right now (null = allowed). Displays are refused while any visible window on them is sensitive. Calls `policy.Check`, `CurrentTitle`, `Where`, `ListTargets`, `t.Bounds.IntersectionArea`. Checks `target.Kind == CaptureKind.Window`, `policy.Check(w.ProcessName, w.Title) is { } reason`.
- `CaptureResult Capture(CaptureTarget target, CapturePolicy policy)` [74](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L74). Calls `IsWindow`, `BlockReason`, `CaptureWindow`, `CaptureRect`, `CaptureResult.Ok`. Checks `target.Kind == CaptureKind.Window && !IsWindow(target.Handle)`, `BlockReason(target, policy) is { } reason`.
- `ScreenFrame Encode(BitmapSource source, string label)` [93](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L93). Calls `Math.Min`, `Math.Max`, `encoder.Frames.Add`, `BitmapFrame.Create`, `encoder.Save`. Writes `QualityLevel`.
- `BitmapSource? CaptureWindow(IntPtr hwnd)` [109](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L109). Calls `GetWindowRect`, `WithMemoryBitmap`, `PrintWindow`, `WindowBounds`, `Math.Max`. Checks `w <= 0 || h <= 0`, `full is null`. Writes `crop.Width`, `crop.Height`.
- `BitmapSource? CaptureRect(PixelRect r)` [125](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L125). Calls `GetDC`, `WithMemoryBitmap`, `BitBlt`, `ReleaseDC`.
- `BitmapSource? WithMemoryBitmap(int w, int h, Func<IntPtr, bool> draw)` [135](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L135). Calls `GetDC`, `CreateCompatibleDC`, `Marshal.SizeOf`, `CreateDIBSection`, `SelectObject`. Checks `dib == IntPtr.Zero || !draw(mem)`, `dib != IntPtr.Zero`. Writes `biSize`, `biWidth`, `biHeight`, `biPlanes`.
- `PixelRect WindowBounds(IntPtr hwnd)` [158](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L158). Calls `DwmGetWindowAttribute`, `Marshal.SizeOf`, `GetWindowRect`. Checks `DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT r, Marshal.…`.
- `string? CurrentTitle(IntPtr hwnd)` [165](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L165). Calls `GetWindowTextLength`, `GetWindowText`, `sb.ToString`. Checks `len == 0`.
- **`struct BITMAPINFO`** [181](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L181).
- **`delegate bool EnumProc(IntPtr hwnd, IntPtr lParam)`** [190](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L190). Defines the callback signature.
- `bool EnumWindows(EnumProc proc, IntPtr lParam)` [192](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L192). Declares a Windows API boundary or a generated native binding.
- `bool IsWindowVisible(IntPtr hwnd)` [193](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L193). Declares a Windows API boundary or a generated native binding.
- `bool IsWindow(IntPtr hwnd)` [194](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L194). Declares a Windows API boundary or a generated native binding.
- `bool IsIconic(IntPtr hwnd)` [195](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L195). Declares a Windows API boundary or a generated native binding.
- `IntPtr GetWindow(IntPtr hwnd, uint cmd)` [196](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L196). Declares a Windows API boundary or a generated native binding.
- `int GetWindowText(IntPtr hwnd, System.Text.StringBuilder sb, int max)` [197](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L197). Declares a Windows API boundary or a generated native binding.
- `int GetWindowTextLength(IntPtr hwnd)` [198](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L198). Declares a Windows API boundary or a generated native binding.
- `uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid)` [199](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L199). Declares a Windows API boundary or a generated native binding.
- `bool GetWindowRect(IntPtr hwnd, out Native.RECT rect)` [200](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L200). Declares a Windows API boundary or a generated native binding.
- `bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags)` [201](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L201). Declares a Windows API boundary or a generated native binding.
- `IntPtr GetDC(IntPtr hwnd)` [202](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L202). Declares a Windows API boundary or a generated native binding.
- `int ReleaseDC(IntPtr hwnd, IntPtr hdc)` [203](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L203). Declares a Windows API boundary or a generated native binding.
- `int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size)` [204](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L204). Declares a Windows API boundary or a generated native binding.
- `int DwmGetWindowAttribute(IntPtr hwnd, int attr, out Native.RECT value, int size)` [205](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L205). Declares a Windows API boundary or a generated native binding.
- `IntPtr CreateCompatibleDC(IntPtr hdc)` [206](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L206). Declares a Windows API boundary or a generated native binding.
- `IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO info, uint usage, out IntPtr bits, IntPtr section, uint offset)` [207](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L207). Declares a Windows API boundary or a generated native binding.
- `IntPtr SelectObject(IntPtr hdc, IntPtr obj)` [208](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L208). Declares a Windows API boundary or a generated native binding.
- `bool DeleteObject(IntPtr obj)` [209](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L209). Declares a Windows API boundary or a generated native binding.
- `bool DeleteDC(IntPtr hdc)` [210](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L210). Declares a Windows API boundary or a generated native binding.
- `bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop)` [211](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L211). Declares a Windows API boundary or a generated native binding.

**CaptureTarget state and signals**

`string Label` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L18).

**ScreenCapture state and signals**

`int MaxLongSide (MaxLongSide = 1600)` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L27), `int JpegQuality (JpegQuality = 75)` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L28), `uint GW_OWNER (GW_OWNER = 4)` [176](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L176), `int DWMWA_EXTENDED_FRAME_BOUNDS, DWMWA_CLOAKED (DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14)` [177](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L177), `uint PW_RENDERFULLCONTENT (PW_RENDERFULLCONTENT = 2)` [178](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L178), `int SRCCOPY, CAPTUREBLT (SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000)` [179](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L179).

**BITMAPINFO state and signals**

`int biSize, biWidth, biHeight` [184](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L184), `short biPlanes, biBitCount` [185](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L185), `int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant` [186](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L186), `int bmiColors` [187](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/ScreenCapture.cs#L187).


#### Buddy.App/Interop/SystemMessageWindow.cs

Receives window-system messages without a visible control. Contains tray icon lifecycle and native popup construction. It routes system events to AppHost on the UI thread. [SystemMessageWindow.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs).

- **`class SystemMessageWindow`** [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L12). Hidden top-level window that receives tray callbacks, the global hotkey, display/work-area changes and session lock notifications. Top-level (not message-only) so it also gets the TaskbarCreated broadcast after Explorer restarts. Interfaces or base types `IDisposable`, `IHotkeyWindow`.
- `SystemMessageWindow()` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L18). Calls `_source.AddHook`, `Native.RegisterWindowMessage`, `Native.WTSRegisterSessionNotification`, `Log.Warn`. Checks `!Native.WTSRegisterSessionNotification(Handle, 0)`. Writes `Width`, `Height`, `WindowStyle`, `ExtendedWindowStyle`.
- `bool RegisterHotkey(int id, uint modifiers, uint key)` [35](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L35). Calls `Native.RegisterHotKey`. Expression `Native.RegisterHotKey(Handle, id, modifiers, key)`.
- `void UnregisterHotkey(int id)` [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L38). Calls `Native.UnregisterHotKey`. Expression `Native.UnregisterHotKey(Handle, id)`.
- `IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)` [48](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L48). Calls `Marshal.PtrToStringUni`. Checks `(int)wParam == Native.WTS_SESSION_LOCK`, `(int)wParam == Native.WTS_SESSION_UNLOCK`. Writes `handled`.
- `void Dispose()` [80](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L80). Calls `Native.WTSUnRegisterSessionNotification`, `_source.RemoveHook`, `_source.Dispose`. Checks `_source.IsDisposed`.
- **`class TrayIcon`** [90](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L90). Notification-area icon with a native popup menu (no WinForms dependency). Interfaces or base types `IDisposable`.
- `TrayIcon(SystemMessageWindow window, string iconPath)` [102](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L102). Calls `Native.GetSystemMetricsForDpi`, `Native.GetDpiForSystem`, `File.Exists`, `Native.LoadImage`, `Native.LoadIcon`. Checks `_icon == IntPtr.Zero`. Writes `_window`, `_icon`, `_ownsIcon`.
- `void SetTooltip(string text)` [117](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L117). Calls `Notify`. Checks `_added`. Writes `_tooltip`.
- `void OnTaskbarCreated()` [123](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L123). Calls `Show`. Writes `_added`.
- `void Show()` [125](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L125). Calls `Notify`, `Log.Warn`. Checks `_added`, `!_added`. Writes `_added`.
- `void OnTrayEvent(int message)` [132](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L132). Checks `message == Native.WM_LBUTTONUP`, `message is Native.WM_RBUTTONUP or Native.WM_CONTEXTMENU`.
- `bool Notify(uint action)` [138](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L138). Calls `Marshal.SizeOf`, `Shell_NotifyIcon`. Writes `cbSize`, `hWnd`, `uID`, `uFlags`.
- `void Dispose()` [155](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L155). Calls `Notify`, `Native.DestroyIcon`. Checks `_disposed`, `_added`. Writes `_disposed`, `_added`.
- **`struct NOTIFYICONDATAW`** [166](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L166).
- `bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATAW data)` [186](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L186). Declares a Windows API boundary or a generated native binding.
- **`class PopupMenu`** [192](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L192). A native popup menu shown at the cursor. Returns the chosen command id, or 0.
- **`record Item(int Id, string Text, bool Checked = false, bool Enabled = true)`** [194](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L194). Carries the values in its declaration.
- `int Show(IntPtr owner, IEnumerable<Item> items)` [199](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L199). Calls `Native.CreatePopupMenu`, `Native.AppendMenu`, `Native.GetCursorPos`, `Native.SetForegroundWindow`, `Native.TrackPopupMenuEx`. Checks `menu == IntPtr.Zero`, `item.Text == "-"`.

**SystemMessageWindow state and signals**

`int TrayCallbackMessage (TrayCallbackMessage = Native.WM_APP + 1)` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L14), `HwndSource _source` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L15), `int _taskbarCreated` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L16), `IntPtr Handle` [33](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L33), `event Action<int>? TrayEvent` [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L40), `event Action? TaskbarCreated` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L41), `event Action<int>? Hotkey` [42](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L42).

`event Action? DisplayChanged` [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L43), `event Action<bool>? SessionLockChanged` [44](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L44), `event Action? ThemeChanged` [46](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L46).

**TrayIcon state and signals**

`uint NIM_ADD, NIM_MODIFY, NIM_DELETE (NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2)` [92](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L92), `uint NIF_MESSAGE, NIF_ICON, NIF_TIP (NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4)` [93](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L93), `SystemMessageWindow _window` [95](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L95), `IntPtr _icon` [96](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L96), `bool _ownsIcon` [97](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L97), `string _tooltip (_tooltip = "Buddy")` [98](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L98), `bool _added` [99](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L99).

`bool _disposed` [100](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L100), `event Action? LeftClick` [114](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L114), `event Action? MenuRequested` [115](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L115).

**NOTIFYICONDATAW state and signals**

`int cbSize` [169](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L169), `IntPtr hWnd` [170](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L170), `uint uID` [171](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L171), `uint uFlags` [172](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L172), `int uCallbackMessage` [173](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L173), `IntPtr hIcon` [174](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L174), `string szTip` [175](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L175).

`uint dwState` [176](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L176), `uint dwStateMask` [177](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L177), `string szInfo` [178](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L178), `uint uTimeoutOrVersion` [179](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L179), `string szInfoTitle` [180](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L180), `uint dwInfoFlags` [181](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L181), `Guid guidItem` [182](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L182).

`IntPtr hBalloonIcon` [183](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L183).

**Item state and signals**

`Item Separator (Separator = new(0, "-"))` [196](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Interop/SystemMessageWindow.cs#L196).


#### Buddy.App/PerfDriver.cs

Plays repeatable typed sequences through the app and captures timings. It is an explicit diagnostic entry point that uses the same conversation controller as the desktop UI. [PerfDriver.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PerfDriver.cs).

- **`class PerfDriver`** [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PerfDriver.cs#L12). Measurement-only driver (enabled with --perf-text "a|b" [--perf-repeat N]). Sends typed turns through the normal controller, waits for each answer, ends the session, and logs process memory so scripts/measure-perf.ps1 can observe active-call memory and growth across repeated sessions. It is never active in normal use.
- `Task RunAsync(AppHost host, string[] args)` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PerfDriver.cs#L14). Calls `Arg`, `Split`, `TryParse`, `Log.Info`, `controller.SendText`. Checks `texts.Length == 0 || host.Controller is not { } controller`.
- `void OnCaption(Caption c)` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PerfDriver.cs#L25). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `void LogMemory(string label)` [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PerfDriver.cs#L43). Calls `Process.GetCurrentProcess`, `Log.Info`, `GC.GetTotalMemory`.
- `string? Arg(string[] args, string name)` [49](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PerfDriver.cs#L49). Calls `Array.IndexOf`.

#### Buddy.App/PetWindow.xaml.cs

Coordinates HUD placement, sprite and dot mode, status bubbles, input gestures, lock, privacy, and menus. Anchored positioning and clean native shutdown make the pet behave consistently across displays. [PetWindow.xaml.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs).

- **`class PetWindow`** [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L22). Compact transparent overlay. Never takes focus (WS_EX_NOACTIVATE + MA_NOACTIVATE), has no taskbar or Alt+Tab entry (WS_EX_TOOLWINDOW), and is positioned in physical pixels through Placement. It can be scaled (50–200%), shrunk to a status dot, and excluded from screen capture. Interfaces or base types `Window`.
- `PetWindow(AppHost host)` [45](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L45). Calls `InitializeComponent`, `HudWindowBehavior.ConfigureTransparency`, `TimeSpan.FromMilliseconds`, `UpdateAnimatorPause`, `AppSettings.ClampScale`. Checks `!HudWindowBehavior.UsesColorKey`, `pose is { } p`. Writes `_host`, `Root.Opacity`, `e.Handled`, `_dragTimer`.
- `void ToggleRing()` [111](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L111). Opens or closes the ring of options around Buddy. Calls `CloseRing`, `Close`, `Anchor`, `PushToTalkDown`, `PushToTalkUp`. Checks `_ring is not null`, `_collapsed || _hwnd == IntPtr.Zero || IsClickThrough`. Writes `_`, `_ring`.
- `Task RenderPreviewAsync(string petPath, string ringPath)` [143](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L143). Preview tooling only: renders Buddy in several states with the eyes looking around, and the ring. Calls `SetRenderingPaused`, `visual.RenderOpen`, `dc.DrawRectangle`, `FindResource`, `_animator.SetAnimation`. Writes `Eyes.Look`, `Eyes.Openness`, `Offscreen`.
- `RenderTargetBitmap Snapshot(FrameworkElement element)` [217](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L217). Renders an element at its own origin (rendering it directly would keep its offset inside the window). Calls `element.UpdateLayout`, `visual.RenderOpen`, `dc.DrawRectangle`, `bmp.Render`, `bmp.Freeze`. Writes `Stretch`.
- `void CloseRing()` [229](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L229). Calls `Close`. Writes `_ring`.
- `void RefreshBubbleTheme()` [236](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L236). Calls `Bubble.SetResourceReference`.
- `void OnSourceInitialized(object? sender, EventArgs e)` [244](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L244). Calls `HudWindowBehavior.Initialize`, `SetContentProtection`, `PlaceFromSettings`, `_animator.SetAnimation`, `UpdateAnimatorPause`. Writes `_hwnd`.
- `IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)` [253](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L253). Calls `Dispatcher.BeginInvoke`. Checks `msg == Native.WM_DPICHANGED`.
- `void ToggleClickThrough()` [261](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L261). Calls `HudWindowBehavior.SetClickThrough`, `CloseHudInteractions`. Checks `_hwnd == IntPtr.Zero || !HudWindowBehavior.SetClickThrough(_hwnd, enabled)`, `enabled`. Writes `IsClickThrough`.
- `void ShowHudMenu(IEnumerable<PopupMenu.Item> items, Action<int> select)` [269](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L269). Calls `CloseHudInteractions`, `menu.Show`. Writes `_menu`.
- `void CloseHudInteractions()` [277](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L277). Calls `StopDrag`, `Close`, `CloseRing`.
- `void SetContentProtection(bool enabled, bool showFailure = false)` [284](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L284). Calls `Close`, `CloseRing`, `HudWindowBehavior.ApplyContentProtection`, `ShowNotice`, `TimeSpan.FromSeconds`. Checks `_hwnd == IntPtr.Zero`, `enabled && !_contentProtectionApplied && showFailure`. Writes `_contentProtectionApplied`.
- `void ApplyLayout()` [298](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L298). Calls `CloseRing`. Checks `_collapsed`. Writes `FullView.Visibility`, `DotView.Visibility`, `Bubble.Visibility`, `Width`.
- `(double X, double Y) Anchor()` [319](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L319). Physical-pixel point that stays fixed across resizes: the sprite centre, or the dot centre. Calls `CurrentRect`.
- `PixelRect RectForAnchor((double X, double Y) a)` [327](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L327). Calls `Math.Round`.
- `void MoveTo(PixelRect rect)` [336](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L336). Calls `Native.SetWindowPos`.
- `PixelRect ExpandedRect()` [340](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L340). The full-size rectangle the pet occupies (or would occupy when expanded from the dot). Calls `CurrentRect`, `Anchor`, `Math.Round`. Checks `!_collapsed`.
- `void SetCollapsed(bool collapsed)` [349](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L349). Calls `Anchor`, `ApplyLayout`, `MoveTo`, `RectForAnchor`, `ClampIntoWorkArea`. Checks `_collapsed == collapsed || _hwnd == IntPtr.Zero`, `_status is { } s`. Writes `_collapsed`, `_host.Settings.Collapsed`.
- `void SetScale(double scale, bool persist)` [364](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L364). Resizes around the sprite centre. persist false is used for live preview from Settings. Calls `AppSettings.ClampScale`, `Math.Abs`, `Anchor`, `ApplyLayout`, `MoveTo`. Checks `_hwnd == IntPtr.Zero || Math.Abs(scale - _scale) < 0.001`, `persist`. Writes `scale`, `_host.Settings.PetScale`, `_scale`.
- `void PlaceFromSettings()` [383](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L383). Calls `MonitorService.GetMonitors`, `Placement.Resolve`, `Placement.MonitorFor`, `Math.Round`, `MoveTo`. Checks `_collapsed`.
- `void EnsureVisiblePlacement()` [400](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L400). After display changes: keep the pet where it was if still visible, otherwise restore it to a visible spot. Calls `MonitorService.GetMonitors`, `Placement.IsMostlyVisible`, `CurrentRect`, `PlaceFromSettings`, `ClampIntoWorkArea`. Checks `_hwnd == IntPtr.Zero`, `!Placement.IsMostlyVisible(monitors, CurrentRect())`.
- `void ClampIntoWorkArea()` [412](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L412). Calls `MonitorService.GetMonitors`, `CurrentRect`, `Placement.MonitorFor`, `monitors.FirstOrDefault`, `Placement.Clamp`. Checks `_hwnd == IntPtr.Zero`, `monitor is null`.
- `PixelRect CurrentRect()` [424](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L424). Calls `Native.GetWindowRect`.
- `void SavePlacement()` [430](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L430). Calls `Placement.Capture`, `MonitorService.GetMonitors`, `ExpandedRect`, `_host.ScheduleSave`. Writes `_host.Settings.Placement`.
- `void OnSpriteMouseDown(object sender, MouseButtonEventArgs e)` [438](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L438). Calls `CloseHudInteractions`, `_host.OpenChat`, `BeginDrag`, `ToggleRing`. Checks `e.ClickCount == 2`, `!ringWasOpen`.
- `void OnDotMouseDown(object sender, MouseButtonEventArgs e)` [451](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L451). Calls `CloseHudInteractions`, `BeginDrag`, `SetCollapsed`.
- `void BeginDrag(Action onClick)` [459](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L459). Calls `Native.GetCursorPos`, `CurrentRect`, `_dragTimer.Start`. Checks `!Native.GetCursorPos(out var start)`. Writes `_dragHandler`.
- `void TrackPointer(object? sender, EventArgs e)` [467](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L467). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `void StopDrag()` [491](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L491). Calls `_dragTimer.Stop`. Writes `_dragHandler`.
- `void UpdateStatus(PetStatus s)` [500](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L500). Calls `PetStateDeriver.Describe`, `UpdateDot`, `ApplyAnimation`. Writes `_status`, `MicMutedBadge.Visibility`, `SpeakerMutedBadge.Visibility`, `OfflineBadge.Visibility`.
- `void UpdateDot(PetStatus s)` [516](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L516). Calls `PetStateDeriver.Derive`, `Color.FromRgb`. Checks `s.LiveSharing`. Writes `DotColor.Color`, `DotGlow.Fill`, `DotGlow.Opacity`.
- `void ApplyAnimation()` [540](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L540). Calls `_animator.SetAnimation`, `PetStateDeriver.Derive`. Checks `_status is { } s`.
- `void ShowCaption(Caption c)` [545](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L545). Calls `c.Text.Trim`, `BubbleText.SetResourceReference`, `RefreshBubbleTheme`, `_bubbleHide.Stop`, `TimeSpan.FromSeconds`. Checks `!_host.Settings.ShowCaptions`, `c.Role == "user" && !_host.Settings.ShowUserCaptions`. Writes `text`, `DotView.ToolTip`, `BubbleText.Text`, `BubbleText.FontStyle`.
- `void ShowNotice(string message, TimeSpan? duration = null)` [568](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L568). Calls `BubbleText.SetResourceReference`, `RefreshBubbleTheme`, `_bubbleHide.Stop`, `TimeSpan.FromSeconds`, `_bubbleHide.Start`. Checks `_collapsed`. Writes `DotView.ToolTip`, `BubbleText.Text`, `BubbleText.FontStyle`, `Bubble.Tag`.
- `void SetRenderingPaused(bool paused)` [588](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L588). Calls `UpdateAnimatorPause`. Writes `_renderingPaused`.
- `void UpdateAnimatorPause()` [595](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L595). The sprite timer and eye tracking only run while the full pet is actually visible. Calls `_animator.SetPaused`, `_eyeTracker.SetActive`.
- `void OnClosing(CancelEventArgs e)` [602](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L602). Calls `_host.HidePet`, `OnClosing`. Checks `!_closingForReal`. Writes `e.Cancel`.
- `void OnClosed(EventArgs e)` [613](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L613). Calls `_bubbleHide.Stop`, `_animationRefresh.Stop`, `CloseHudInteractions`, `SetRenderingPaused`, `OnClosed`. Writes `_hwnd`.
- `void CloseForReal()` [624](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L624). Calls `Close`. Writes `_closingForReal`.

**PetWindow state and signals**

`double BaseWidth, BaseHeight (BaseWidth = 210, BaseHeight = 258)` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L24), `double PetCenterX, PetCenterY (PetCenterX = 105, PetCenterY = 177)` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L25), `double DotWindow (DotWindow = 34)` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L26), `AppHost _host` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L28), `SpriteAnimator _animator` [29](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L29), `EyeTracker _eyeTracker` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L30), `DispatcherTimer _bubbleHide` [31](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L31).

`DispatcherTimer _animationRefresh` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L32), `DispatcherTimer _dragTimer` [33](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L33), `PetStatus? _status` [34](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L34), `IntPtr _hwnd` [35](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L35), `RingMenu? _ring` [36](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L36), `HudMenu? _menu` [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L37), `bool _contentProtectionApplied` [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L38).

`EventHandler? _dragHandler` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L39), `bool _eyesLive` [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L40), `bool _closingForReal` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L41), `bool _collapsed` [42](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L42), `double _scale (_scale = 1.0)` [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L43), `bool IsCollapsed` [241](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L241), `double PetScale` [242](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L242).

`bool IsClickThrough` [259](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L259), `double Dpi` [296](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L296), `bool _renderingPaused` [586](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml.cs#L586).


#### Buddy.App/RingMenu.cs

Builds and positions mouse-only radial actions around the pet. It lays out visible arcs, protects the separate HWND and releases Talk when the press ends. [RingMenu.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs).

- **`record RingItem(string Glyph, string Label, Action? OnClick = null, bool Active = false, bool Slashed = false, Action? OnPress = null, Action? OnRelease =…`** [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L14). One action in the ring around Buddy. Carries the values in its declaration.
- **`class RingMenu`** [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L23). The ring of options that opens around Buddy on click. A small transparent, never-activated window created on demand and destroyed on close (nothing is kept in memory while closed). Fully transparent pixels — including the centre over Buddy — click through, so clicking Buddy again closes it. Items avoid the screen edges by fanning out on an arc toward the middle of the screen when a full circle would not fit. Interfaces or base types `Window`.
- `RingMenu(IReadOnlyList<RingItem> items, Point centerPx, double petScale, bool contentProtection)` [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L40). Calls `HudWindowBehavior.ConfigureTransparency`, `TimeSpan.FromMilliseconds`, `CloseWhenMouseLeaves`, `Native.GetAsyncKeyState`, `Close`. Checks `(Native.GetAsyncKeyState(Native.VK_LBUTTON) & 0x8000) == 0`. Writes `_items`, `_centerPx`, `_scale`, `_contentProtection`.
- `void OnSourceInitialized(object? sender, EventArgs e)` [73](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L73). Calls `HudWindowBehavior.Initialize`, `HudWindowBehavior.ApplyContentProtection`, `_awayCheck.Start`, `Build`, `VisualTreeHelper.GetDpi`. Checks `_contentProtection`.
- `void Build(IntPtr hwnd, double dpi)` [81](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L81). Calls `MonitorService.GetMonitors`, `monitors.FirstOrDefault`, `m.WorkArea.Contains`, `Math.Atan2`, `Math.Max`. Checks `positions.All(inset.Contains)`, `Offscreen`. Writes `positions`, `Width`, `Height`, `_canvas.Width`.
- `List<Point> Layout(int n, double r, double spanDeg, double centerAngle)` [140](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L140). Calls `list.Add`, `Math.Cos`, `Math.Sin`.
- `void AddItem(RingItem item, Point center)` [154](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L154). Calls `Application.Current.FindResource`, `glyph.SetResourceReference`, `grid.Children.Add`, `Color.FromRgb`, `button.SetResourceReference`. Checks `item.Slashed`, `_captionHost is not null`. Writes `Text`, `FontFamily`, `FontSize`, `HorizontalAlignment`.
- `void ShowCaption(string text, Point near)` [221](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L221). Calls `_captionHost.Measure`, `outward.Normalize`, `Math.Max`, `Canvas.SetLeft`, `Math.Clamp`. Checks `_captionHost is null`, `outward.Length > 0.1`. Writes `_caption.Text`, `_captionHost.Visibility`.
- `void CloseWhenMouseLeaves()` [237](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L237). Closes when the mouse has been away from the ring for 2.5 s (never while holding Talk). Calls `Native.GetCursorPos`, `VisualTreeHelper.GetDpi`, `Math.Sqrt`, `Math.Pow`, `TimeSpan.FromSeconds`. Checks `_talkReleasePoll.IsEnabled`, `!Native.GetCursorPos(out var p)`. Writes `_lastNear`.

**RingMenu state and signals**

`double ItemSize (ItemSize = 40)` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L25), `IReadOnlyList<RingItem> _items` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L26), `Point _centerPx` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L27), `double _scale` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L28), `bool _contentProtection` [29](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L29), `DispatcherTimer _awayCheck` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L30), `TextBlock _caption` [31](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L31).

`Canvas _canvas (_canvas = new())` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L32), `DateTime _lastNear (_lastNear = DateTime.UtcNow)` [33](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L33), `DispatcherTimer _talkReleasePoll` [34](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L34), `Action? _releaseTalk` [35](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L35), `bool Offscreen` [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L38), `Border? _captionHost` [137](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L137), `double _extent` [138](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/RingMenu.cs#L138).


#### Buddy.App/ScreenService.cs

Adapter from Core's IScreenSource to the picker, GDI capture and Dispatcher timer. Owns live target and time limit, and publishes changes to controller and HUD. [ScreenService.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs).

- **`class ScreenService`** [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L14). Screen access for the conversation. Every on-demand capture opens the picker; live sharing captures only the target picked when sharing started and stops automatically after AppSettings.LiveShareMinutes. Interfaces or base types `IScreenSource`.
- `ScreenService(Func<AppSettings> settings, Dispatcher ui)` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L21). Calls `Log.Info`, `StopLiveShare`. Writes `_settings`, `_ui`, `_autoStop`.
- `Task<CaptureResult> PickAndCaptureAsync(string reason, CancellationToken ct)` [50](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L50). Calls `_ui.InvokeAsync(() => ScreenPickerWindow.Pick(reason, live: false, Policy, ct)).Task…`, `_ui.InvokeAsync`, `ScreenPickerWindow.Pick`, `CaptureResult.Cancelled`, `ConfigureAwait`. Checks `target is null`.
- `CaptureResult CaptureShared()` [60](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L60). Calls `ScreenCapture.Capture`. Checks `target is null`.
- `CaptureTarget? StartLiveShareInteractive()` [68](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L68). Asks what to share and starts live sharing. Must be called on the UI thread. Calls `ScreenPickerWindow.Pick`, `TimeSpan.FromMinutes`, `Math.Clamp`, `_settings`, `_autoStop.Stop`. Checks `target is null`. Writes `_live`, `_autoStop.Interval`.
- `void StopLiveShare()` [81](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L81). Calls `Interlocked.Exchange`, `_ui.CheckAccess`, `FinishStop`, `_ui.BeginInvoke`. Checks `Interlocked.Exchange(ref _live, null) is null`, `_ui.CheckAccess()`.
- `void FinishStop()` [87](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L87). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.

**ScreenService state and signals**

`Func<AppSettings> _settings` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L16), `Dispatcher _ui` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L17), `DispatcherTimer _autoStop` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L18), `CaptureTarget? _live` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L19), `event Action? Changed` [35](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L35), `event Action? AutoStopped` [36](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L36), `bool IsLiveSharing` [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L38).

`string? LiveShareLabel` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L39), `CapturePolicy Policy` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ScreenService.cs#L41).


#### Buddy.App/SpriteAnimator.cs

Selects sprite frame and pose based on pet activity and playback level. EyeTracker polls pointer location at different rates and stops when the pet is hidden, asleep or collapsed. [SpriteAnimator.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs).

- **`class SpriteAnimator`** [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L16). Swaps pre-cut, frozen frames of the sprite strips on a modest timer. Frame rate depends on the state (≈6 fps idle, ≈2 fps sleeping, 15 fps while speaking) and the timer stops entirely while hidden, collapsed or locked. Awake strips have no eyes; PoseChanged tells the live eye overlay where to draw them (null = this state has eyes baked in, e.g. sleeping or offline).
- `SpriteAnimator(Image image, Func<float> speechLevel)` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L28). Calls `Render`, `UpdateInterval`, `_timer.Start`. Writes `_image`, `_speechLevel`, `_timer`.
- `void SetAnimation(PetAnimation animation)` [42](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L42). Calls `UpdateInterval`, `Render`. Checks `animation == _animation && _image.Source is not null`. Writes `_animation`, `_frame`.
- `void SetPaused(bool paused)` [51](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L51). Calls `_timer.Stop`, `UpdateInterval`, `_timer.Start`, `Render`. Checks `_paused == paused`, `paused`. Writes `_paused`.
- `void UpdateInterval()` [59](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L59). Calls `TimeSpan.FromMilliseconds`. Branches on `PetAnimation.Speaking`, `PetAnimation.Listening`. Writes `_timer.Interval`.
- `void Render()` [72](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L72). Calls `SpeakFrame`, `BuddyRig.Listen`, `BuddyRig.Wait`, `BuddyRig.Muted`, `BuddyRig.Idle`. Checks `!ReferenceEquals(_image.Source, frame)`. Writes `(string strip, int index, EyePose? pose)`, `_image.Source`.
- `(string, int, EyePose?) SpeakFrame()` [89](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L89). Calls `_speechLevel`, `BuddyRig.Speak`.
- `BitmapSource[] Get(string name)` [96](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L96). Calls `Strips.TryGetValue`, `sheet.BeginInit`, `sheet.EndInit`, `sheet.Freeze`, `crop.Freeze`. Checks `Strips.TryGetValue(name, out var frames)`. Writes `sheet.UriSource`, `sheet.CacheOption`, `frames`, `frames[i]`.
- **`class EyeTracker`** [123](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L123). Moves the eyes toward the mouse when it is within ~300 DIP of Buddy, glances around on its own otherwise, and blinks every few seconds, and smiles while the mouse is on him. Polls the cursor 4×/s while it is far and ~30×/s while it is near; stops completely while Buddy is asleep, offline, hidden or shrunk to a dot.
- `EyeTracker(EyesView eyes)` [138](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L138). Calls `Tick`. Writes `_eyes`, `_timer`, `Interval`.
- `void SetActive(bool active)` [146](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L146). Starts or stops tracking (only while awake eyes are visible). Calls `_timer.Start`, `_timer.Stop`. Checks `_active == active`, `active`. Writes `_active`, `_blinkStep`, `_eyes.Openness`, `_eyes.Petted`.
- `void Tick()` [160](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L160). Calls `Interop.Native.GetCursorPos`, `PresentationSource.FromVisual`, `_eyes.PointToScreen`, `Math.Min`, `dir.Normalize`. Checks `Interop.Native.GetCursorPos(out var p) && PresentationSource.FromVisual(_eyes) is {…`, `near`. Writes `near`, `_eyes.Petted`, `_target`, `_nextGlance`.

**SpriteAnimator state and signals**

`int FrameSize (FrameSize = BuddyRig.FrameSize)` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L18), `Dictionary<string, BitmapSource[]> Strips (Strips = new())` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L19), `Image _image` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L21), `Func<float> _speechLevel` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L22), `DispatcherTimer _timer` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L23), `PetAnimation _animation (_animation = PetAnimation.Idle)` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L24), `int _frame` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L25).

`bool _paused` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L26), `event Action<EyePose?>? PoseChanged` [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L38), `PetAnimation Animation` [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L40).

**EyeTracker state and signals**

`double RangeDip (RangeDip = 300)` [125](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L125), `TimeSpan NearInterval (NearInterval = TimeSpan.FromMilliseconds(33))` [126](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L126), `TimeSpan FarInterval (FarInterval = TimeSpan.FromMilliseconds(250))` [127](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L127), `EyesView _eyes` [129](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L129), `DispatcherTimer _timer` [130](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L130), `Random _random (_random = new())` [131](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L131), `Vector _target` [132](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L132).

`DateTime _nextGlance (_nextGlance = DateTime.UtcNow.AddSeconds(2))` [133](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L133), `DateTime _nextBlink (_nextBlink = DateTime.UtcNow.AddSeconds(3))` [134](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L134), `int _blinkStep (_blinkStep = -1)` [135](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L135), `bool _active` [136](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/SpriteAnimator.cs#L136).


#### Buddy.App/ThemeManager.cs

Loads light or dark dictionaries and updates native title bars for eligible windows. The light and dark themes share common control structures. [ThemeManager.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ThemeManager.cs).

- **`class ThemeManager`** [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ThemeManager.cs#L9). Follows the Windows light/dark app setting: swaps the colour dictionary and the title-bar mode, live.
- `void Apply()` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ThemeManager.cs#L17). Calls `ReadWindowsDarkMode`, `Contains`, `ApplyTitleBar`. Checks `merged.Count > 0 && dark == IsDark && merged[0].Source?.OriginalString.Contains(dark…`. Writes `IsDark`, `merged[0]`, `Source`.
- `void ForceForPreview(bool dark)` [29](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ThemeManager.cs#L29). Preview tooling only: force light or dark regardless of the Windows setting. Writes `IsDark`, `Application.Current.Resources.MergedDictionaries[0]`, `Source`.
- `void Attach(Window window)` [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ThemeManager.cs#L37). Call from a window's constructor so its title bar matches the theme. Calls `ApplyTitleBar`. Expression `window.SourceInitialized += (_, _) => ApplyTitleBar(window)`.
- `void ApplyTitleBar(Window window)` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ThemeManager.cs#L39). Calls `DwmSetWindowAttribute`. Checks `hwnd == IntPtr.Zero`.
- `bool ReadWindowsDarkMode()` [47](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ThemeManager.cs#L47). Calls `Registry.CurrentUser.OpenSubKey`, `GetValue`.
- `int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size)` [57](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ThemeManager.cs#L57). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.

**ThemeManager state and signals**

`int DWMWA_USE_IMMERSIVE_DARK_MODE (DWMWA_USE_IMMERSIVE_DARK_MODE = 20)` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ThemeManager.cs#L11), `bool IsDark` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ThemeManager.cs#L13), `event Action? Changed` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/ThemeManager.cs#L15).


#### Buddy.App/UiPreview.cs

Developer renderer for selected windows, themes and pet states. Writes explicit preview artifacts and is separate from the normal capture workflow. [UiPreview.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/UiPreview.cs).

- **`class UiPreview`** [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/UiPreview.cs#L17). Developer preview (--render-ui <dir>): renders Buddy's own windows off-screen to PNG in light and dark themes with sample data, so the design can be reviewed without capturing the user's screen. Use a throwaway BUDDY_DATA_DIR: it writes sample memories.
- `Task RunAsync(AppHost host, string dir)` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/UiPreview.cs#L19). Calls `Directory.CreateDirectory`, `SaveFromUi`, `ThemeManager.ForceForPreview`, `settings.ShowPage`, `Render`.
- `Task Render(Window window, string path)` [61](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/UiPreview.cs#L61). Calls `window.Show`, `Task.Delay`, `window.UpdateLayout`, `RenderElement`. Checks `!window.IsVisible`. Writes `window.WindowStartupLocation`, `window.Left`, `window.Top`, `window.ShowActivated`.
- `void RenderElement(FrameworkElement element, Brush? background, string path)` [77](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/UiPreview.cs#L77). Calls `Math.Max`, `visual.RenderOpen`, `dc.DrawRectangle`, `bmp.Render`, `enc.Frames.Add`. Checks `background is not null`.

#### Buddy.App/Windows/ChatWindow.xaml.cs

Manages typed sending, clipboard actions and bounded transcript rows. Partial user and assistant captions update their own rows before a final caption resets each row reference. [ChatWindow.xaml.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs).

- **`class ChatWindow`** [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L10). Focusable window for typed input and a bounded caption log (last 60 messages, RAM only). Interfaces or base types `Window`.
- `ChatWindow(AppHost host)` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L18). Calls `InitializeComponent`, `ThemeManager.Attach`, `Send`, `StopResponse`, `Join`. Checks `text.Length == 0`, `_host.Controller is { } c`. Writes `_host`, `NameText.Text`, `Lines.ItemsSource`, `StatusText.Text`.
- `void ShowNear(Window pet)` [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L38). Calls `Math.Clamp`, `Show`, `Activate`, `Input.Focus`. Checks `!IsVisible`. Writes `Left`, `Top`.
- `void Send()` [51](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L51). Calls `Input.Text.Trim`, `Input.Clear`, `SendText`. Checks `text.Length == 0`. Writes `_partialUser`.
- `void AddCaption(Caption c)` [60](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L60). Calls `_lines.Add`, `_lines.RemoveAt`, `Scroller.ScrollToEnd`. Checks `partial is null`, `c.Final`. Writes `partial`, `partial.Text`.
- `void UpdateStatus(PetStatus s)` [75](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L75). Calls `PetStateDeriver.Describe`. Writes `StatusText.Text`. Expression `StatusText.Text = PetStateDeriver.Describe(s)`.
- **`class ChatLine(string who, string text, bool isUser)`** [78](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L78). Interfaces or base types `INotifyPropertyChanged`.
- `void OnChanged([CallerMemberName] string? name = null)` [91](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L91). Expression `PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name))`.

**ChatWindow state and signals**

`int MaxLines (MaxLines = 60)` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L12), `AppHost _host` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L13), `ObservableCollection<ChatLine> _lines (_lines = new())` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L14), `ChatLine? _partialUser` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L15), `ChatLine? _partialPet` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L16).

**ChatLine state and signals**

`string _text (_text = text)` [80](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L80), `string Who = who` [81](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L81), `bool IsUser = isUser` [82](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L82), `string Text` [84](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L84), `event PropertyChangedEventHandler? PropertyChanged` [90](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml.cs#L90).


#### Buddy.App/Windows/InterviewWindow.xaml.cs

Coordinates input mode, countdown, question and answer display, state transitions, errors, retries and debrief. Its subscription lifecycle prevents an old practice controller from repainting a new practice. [InterviewWindow.xaml.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs).

- **`class InterviewWindow`** [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L11). Interfaces or base types `Window`.
- **`enum Turn`** [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L13). Values `None`, `Opening`, `Answer`, `Feedback`.
- `InterviewWindow(AppHost host)` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L30). Calls `InitializeComponent`, `ThemeManager.Attach`, `Enum.GetValues`, `TimeSpan.FromSeconds`, `UpdateClock`. Checks `_controller is null`, `WindowState != WindowState.Minimized || !_micRequested`. Writes `_host`, `TargetRole.MaxLength`, `JobBox.MaxLength`, `FormatBox.ItemsSource`.
- `void SetWindowsLocked(bool locked)` [76](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L76). Calls `RestorePreviousTurn`, `RequestTimedFeedback`, `Render`. Checks `locked && _turn != Turn.None`, `!locked`. Writes `_locked`.
- `void ApplyOpacity()` [84](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L84). Calls `Native.TryUpdateExtendedStyle`, `Math.Round`, `Native.SetLayeredWindowAttributes`, `Log.Warn`. Checks `handle == IntPtr.Zero`, `!Native.TryUpdateExtendedStyle(handle, add: Native.WS_EX_LAYERED)`. Writes `OpacitySlider.IsEnabled`, `OpacitySlider.ToolTip`.
- `Task StartAsync()` [99](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L99). Calls `IsNullOrWhiteSpace`, `TargetRole.Focus`, `TargetRole.Text.Trim`, `Render`, `_host.StartPracticeAsync`. Checks `_locked || _changingSession`, `string.IsNullOrWhiteSpace(TargetRole.Text)`. Writes `StatusText.Text`, `_changingSession`, `_status`, `_typing`.
- `void ConnectHandlers(ConversationController controller)` [147](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L147). Calls `Dispatch`, `ApplyCaption`, `ApplyStatus`, `RestorePreviousTurn`, `Render`. Checks `controller.Status.Activity == ActivityState.Idle && _turn != Turn.None`. Writes `_controller`, `_captionHandler`, `_statusHandler`, `_noticeHandler`.
- `void Dispatch(ConversationController controller, Action work)` [164](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L164). Calls `Dispatcher.BeginInvoke`, `work`. Checks `_controller == controller && !_closed`. Expression `Dispatcher.BeginInvoke(() => { if (_controller == controller && !_closed) work(); })`.
- `void DisconnectHandlers()` [169](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L169). Checks `_controller is not { } controller`. Writes `_controller`.
- `void Request(Turn turn)` [183](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L183). Calls `PromptBox.Clear`, `controller.RequestInterviewQuestion`, `controller.RequestInterviewDebrief`, `Render`. Checks `_controller is not { } controller || !CanRequest`, `turn == Turn.Opening`. Writes `_notice`, `_turn`, `LastAnswer.Text`, `PromptHeading.Text`.
- `void ChangeAnswerMode()` [199](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L199). Calls `Render`, `AnswerBox.Focus`, `SpeakButton.Focus`. Checks `!CanAnswer || (_typing && _status?.MicMuted == true)`, `_typing`. Writes `_typing`.
- `void SubmitText()` [208](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L208). Calls `IsNullOrWhiteSpace`, `AnswerBox.Text.Trim`, `controller.SendText`, `AnswerBox.Clear`, `Render`. Checks `!CanAnswer || _controller is not { } controller || string.IsNullOrWhiteSpace(AnswerB…`. Writes `_notice`, `_typedDraft`, `_turn`.
- `void ToggleMicrophone()` [219](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L219). Calls `controller.PushToTalkUp`, `controller.PushToTalkDown`, `Render`. Checks `_controller is not { } controller`, `_micRequested`. Writes `_micRequested`, `_notice`, `_turn`, `LastAnswer.Text`.
- `void ApplyCaption(Caption caption)` [238](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L238). Calls `caption.Text.Trim`, `_clock.Restart`, `_timer.Start`, `UpdateClock`, `_clock.Stop`. Checks `_turn == Turn.None`, `caption.Role == "user"`. Writes `LastAnswer.Text`, `PromptBox.Text`, `_lastQuestion`, `_hasQuestion`.
- `void ApplyStatus(PetStatus status)` [271](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L271). Calls `CloseCompletedConnection`, `RestorePreviousTurn`, `RequestTimedFeedback`, `Render`. Checks `status.Activity == ActivityState.Idle`, `_finished`. Writes `_status`.
- `void CloseCompletedConnection()` [284](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L284). Calls `EndSession`. Checks `_closingConnection || _status?.Activity != ActivityState.Idle`. Writes `_closingConnection`.
- `void RestorePreviousTurn(string notice)` [291](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L291). Checks `_typedDraft is { } draft`. Writes `_notice`, `_turn`, `_micRequested`, `PromptHeading.Text`.
- `void UpdateClock()` [302](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L302). Calls `remaining.ToString`, `_timer.Stop`, `RequestTimedFeedback`, `Render`. Checks `remaining > TimeSpan.Zero`. Writes `ClockText.Text`, `_expired`.
- `void RequestTimedFeedback()` [318](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L318). Calls `Request`. Checks `!_expired || !_hasQuestion || !CanRequest || _automaticFeedbackRequested`. Writes `_automaticFeedbackRequested`.
- `void Render()` [325](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L325). Calls `IsNullOrWhiteSpace`, `FindResource`. Checks `_closed`, `_controller is null`. Writes `StartButton.IsEnabled`, `StatusText.Text`, `SpeakButton.Visibility`, `AnswerPanel.Visibility`.
- `Task ResetAsync()` [366](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L366). Calls `DisconnectHandlers`, `_timer.Stop`, `_clock.Reset`, `_host.EndPracticeAsync`, `AnswerBox.Clear`. Checks `_changingSession`, `_closed`. Writes `_changingSession`, `ResetButton.IsEnabled`, `_status`, `_turn`.
- `void RefreshNotesOption()` [397](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L397). Calls `IsNullOrEmpty`. Checks `!NotesBox.IsEnabled`. Writes `NotesBox.IsEnabled`, `NotesBox.IsChecked`.

**InterviewWindow state and signals**

`TimeSpan SessionLength (SessionLength = TimeSpan.FromMinutes(15))` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L15), `AppHost _host` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L16), `Stopwatch _clock (_clock = new())` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L17), `DispatcherTimer _timer` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L18), `ConversationController? _controller` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L19), `PetStatus? _status` [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L20), `Action<Caption>? _captionHandler` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L21).

`Action<PetStatus>? _statusHandler` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L22), `Action<string>? _noticeHandler` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L23), `Turn _turn` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L24), `bool _locked, _closed, _changingSession, _hasQuestion, _micRequested, _typing` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L25), `bool _expired, _finished, _closingConnection, _automaticFeedbackRequested` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L26), `string _lastQuestion (_lastQuestion = "")` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L27), `string? _notice, _typedDraft` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L28).

`bool CanRequest` [178](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L178), `bool CanAnswer` [181](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml.cs#L181).


#### Buddy.App/Windows/MemoryWindow.xaml.cs

Shows profile and fact views, editing and deletion actions, export and clear confirmation. It subscribes to memory-change notifications and maps database models to display rows. [MemoryWindow.xaml.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs).

- **`class MemoryWindow`** [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L10). View, edit, delete and export saved memories. Every change goes through MemoryService. Interfaces or base types `Window`.
- **`record ProfileRow(string Key, string Label, string Value, string Source, string Updated)`** [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L12). Carries the values in its declaration.
- **`record FactRow(long Id, string About, string Topic, string Value, string Status, string Source, string Updated)`** [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L13). Carries the values in its declaration.
- **`record KeyOption(string Key, string Label)`** [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L14). Carries the values in its declaration.
- `MemoryWindow(AppHost host)` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L19). Calls `InitializeComponent`, `ThemeManager.Attach`, `ToList`, `ProfileKeys.All.Select`, `ProfileKeys.Label`. Checks `ProfileList.SelectedItem is ProfileRow r`, `FactList.SelectedItem is FactRow r`. Writes `_host`, `ProfilePanel.Visibility`, `FactsPanel.Visibility`, `ProfileKeyBox.ItemsSource`.
- `void OnMemoryChanged(MemoryChange change)` [50](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L50). Calls `Dispatcher.BeginInvoke`. Expression `Dispatcher.BeginInvoke(Refresh)`.
- `void Refresh()` [52](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L52). Calls `ToList`, `Select`, `store.GetProfile().Values.OrderBy`, `store.GetProfile`, `ProfileKeys.Label`. Writes `ProfileList.ItemsSource`, `FactList.ItemsSource`, `InfoText.Text`, `InfoText.ToolTip`.
- `string Friendly(string source)` [68](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L68). Branches on `MemorySources.UserStatement`, `MemorySources.UserExplicit`.
- `void SetProfile()` [78](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L78). Calls `IsNullOrWhiteSpace`, `Show`, `Memory.SaveFromUi`, `ProfileValueBox.Text.Trim`. Checks `ProfileKeyBox.SelectedValue is not string key || string.IsNullOrWhiteSpace(ProfileVa…`.
- `void DeleteProfile()` [84](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L84). Calls `Show`, `Memory.DeleteProfileFromUi`. Checks `ProfileList.SelectedItem is not ProfileRow row`.
- `void AddFact()` [90](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L90). Calls `IsNullOrWhiteSpace`, `Show`, `Memory.SaveFromUi`, `FactKeyBox.Text.Trim`, `FactValueBox.Text.Trim`. Checks `string.IsNullOrWhiteSpace(FactKeyBox.Text) || string.IsNullOrWhiteSpace(FactValueBox…`.
- `void UpdateFact()` [96](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L96). Calls `IsNullOrWhiteSpace`, `Show`, `Memory.UpdateFactFromUi`. Checks `FactList.SelectedItem is not FactRow row || string.IsNullOrWhiteSpace(FactValueBox.T…`.
- `void DeleteFacts()` [102](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L102). Calls `ToList`, `FactList.SelectedItems.OfType`, `Memory.DeleteFactFromUi`. Checks `rows.Count == 0`. Writes `ResultText.Text`.
- `void Export()` [110](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L110). Calls `dialog.ShowDialog`, `store.GetSchemaVersion`, `store.GetProfile().Values.Select`, `store.GetProfile`, `Select`. Checks `dialog.ShowDialog(this) != true`. Writes `FileName`, `Filter`, `WriteIndented`, `ResultText.Text`.
- `void ClearAll()` [127](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L127). Calls `MessageBox.Show`, `Memory.ClearAll`. Checks `MessageBox.Show(this, "Delete everything Buddy remembers about you (profile, facts,…`. Writes `ResultText.Text`.
- `void Show(MemoryResult result)` [135](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L135). Calls `Refresh`. Writes `ResultText.Text`.

**MemoryWindow state and signals**

`AppHost _host` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L16), `MemoryService Memory` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml.cs#L17).


#### Buddy.App/Windows/ScreenPickerWindow.xaml.cs

Builds selectable targets and explanatory blocked rows from the Windows capture inventory. The modal picker returns a user-approved target or cancellation. [ScreenPickerWindow.xaml.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml.cs).

- **`class ScreenPickerWindow`** [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml.cs#L10). Asks the user which window or display to share. Blocked (sensitive) windows are listed but cannot be chosen. Interfaces or base types `Window`.
- **`record Row(CaptureTarget Target, string? Blocked)`** [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml.cs#L12). Carries the values in its declaration.
- `ScreenPickerWindow CreatePreview()` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml.cs#L24). Preview tooling only: the picker with made-up entries (never lists the user's real windows).
- `ScreenPickerWindow(string reason, bool live, CapturePolicy policy, IReadOnlyList<Row>? rows = null)` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml.cs#L32). Calls `InitializeComponent`, `ThemeManager.Attach`, `IsNullOrWhiteSpace`, `ToList`, `Select`. Checks `rows is not null`, `e.Key == Key.Escape`. Writes `Heading.Text`, `ReasonText.Text`, `ReasonText.Visibility`, `ShareButton.Content`.
- `void Accept()` [51](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml.cs#L51). Calls `Close`. Checks `Targets.SelectedItem is not Row { Blocked: null } row`. Writes `_chosen`.
- `CaptureTarget? Pick(string reason, bool live, CapturePolicy policy, CancellationToken ct)` [59](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml.cs#L59). Modal; returns the chosen target or null. Closes itself if ct is cancelled. Calls `ct.Register`, `window.Dispatcher.BeginInvoke`, `window.ShowDialog`.

**Row state and signals**

`string Glyph` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml.cs#L14), `string Primary` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml.cs#L15), `string Secondary` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml.cs#L16), `double Opacity` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml.cs#L17), `string Tooltip` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml.cs#L18).

**ScreenPickerWindow state and signals**

`CaptureTarget? _chosen` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml.cs#L21).


#### Buddy.App/Windows/SettingsWindow.xaml.cs

Maps WPF inputs onto AppSettings, validation, device choices, API key actions and knowledge indexing. It uses a clone for editing and previews scale before save. [SettingsWindow.xaml.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs).

- **`class SettingsWindow`** [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L8). Interfaces or base types `Window`.
- `SettingsWindow(AppHost host)` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L15). Calls `InitializeComponent`, `ThemeManager.Attach`, `ShowPage`, `Load`, `Save`. Checks `IsLoaded`, `!_scaleSaved`. Writes `_host`, `TestButton.IsEnabled`, `TestResult.Text`, `ScaleText.Text`.
- `void Load(AppSettings s)` [63](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L63). Calls `UpdateKeyStatus`, `s.IdleDisconnectSeconds.ToString`, `s.MemoryTokenBudget.ToString`, `Math.Round`, `AppSettings.ClampScale`. Checks `_host.Store is { } store`. Writes `ModelBox.Text`, `VoiceBox.ItemsSource`, `VoiceBox.Text`, `SimulatedBox.IsChecked`.
- `string Line(string kind, string label)` [114](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L114). Expression `usage.TryGetValue(kind, out var u) ? $"{label}: {u.Events} events, {u.Tokens:N0} tokens reported" : $"{label}: none"`.
- `void ShowPage(string page)` [121](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L121). Calls `FirstOrDefault`, `Nav.Items.OfType`, `ReferenceEquals`, `Scroller.ScrollToTop`. Checks `navItem is not null && !ReferenceEquals(Nav.SelectedItem, navItem)`. Writes `Nav.SelectedItem`, `panel.Visibility`.
- `Task ReindexAsync()` [131](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L131). Calls `IsNullOrEmpty`, `UpdateKnowledgeStatus`, `TryParse`, `Math.Clamp`, `_host.ReindexKnowledgeAsync`. Checks `string.IsNullOrEmpty(_host.Settings.KnowledgeFolder)`, `int.TryParse(CapBox.Text, out var cap)`. Writes `_host.Settings.KnowledgeCapMB`, `ReindexButton.IsEnabled`, `KnowledgeStatus.Text`.
- `void UpdateKnowledgeStatus(string? headline = null)` [146](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L146). Calls `Stats`, `t.ToLocalTime`. Writes `KnowledgeStatus.Text`.
- `void UpdateKeyStatus()` [156](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L156). Writes `KeyStatus.Text`.
- `void SaveKey()` [159](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L159). Calls `KeyBox.Password.Trim`, `_host.SaveKey`, `KeyBox.Clear`, `UpdateKeyStatus`. Checks `key.Length < 20`. Writes `TestResult.Text`.
- `void RemoveKey()` [173](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L173). Calls `MessageBox.Show`, `_host.RemoveKey`, `UpdateKeyStatus`. Checks `MessageBox.Show(this, "Remove the saved Gemini API key?", "Buddy", MessageBoxButton.…`. Writes `TestResult.Text`.
- `void Save()` [181](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L181). Calls `_host.Settings.Clone`, `HotkeyBox.Text.Trim`, `HotkeyService.TryParse`, `MessageBox.Show`, `HudHotkeys.IsReserved`. Checks `!HotkeyService.TryParse(hotkey, out var modifiers, out var key)`, `HudHotkeys.IsReserved(modifiers, key)`. Writes `s.Model`, `s.Voice`, `s.SimulatedMode`, `s.CompanionName`.

**SettingsWindow state and signals**

`string[] Voices` [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L10), `AudioDevice DefaultDevice (DefaultDevice = new("", "System default", true))` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L11), `AppHost _host` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L12), `bool _scaleSaved` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml.cs#L13).


### Buddy.Audio

#### Buddy.Audio/AudioLoopback.cs

Monitors the render endpoint and races between device changes, capture failures and disposal. It publishes a stream-change event to reset DSP and filters late events from an old recorder. [AudioLoopback.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs).

- **`class AudioLoopback`** [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L10). Captures the shared WASAPI mix on the selected or default Windows render endpoint. Interfaces or base types `IAudioLoopback`.
- `AudioLoopback()` [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L20). Initializes the instance with the supplied dependencies.
- `AudioLoopback(Func<ILoopbackEndpoints> openEndpoints)` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L21). Writes `_openEndpoints`. Expression `_openEndpoints = openEndpoints`.
- `void Start(string? renderDeviceId)` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L27). Calls `Stop`, `IsNullOrWhiteSpace`, `_openEndpoints`, `ThreadPool.QueueUserWorkItem`, `Refresh`. Writes `_requestedDevice`, `_reportedUnavailable`, `_endpoints`.
- `void Refresh(ILoopbackEndpoints endpoints)` [48](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L48). Resolves the current endpoint, compares it with the active capture, closes an outdated stream and starts a replacement or reports unavailability. Calls `ReferenceEquals`, `endpoints.Resolve`, `Equals`, `CloseCapture`, `ReportUnavailable`. Checks `!ReferenceEquals(_endpoints, endpoints)`, `_capture is not null && string.Equals(id, _activeDevice, StringComparison.OrdinalIgn…`. Writes `_activeDevice`, `_reportedUnavailable`.
- `void CaptureStopped(IAudioCaptureStream capture, Exception? error)` [84](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L84). Disregards old recorder callbacks and attempts replacement when the render endpoint has changed. A missing endpoint remains recoverable on device notification. Calls `ReferenceEquals`, `CloseCapture`, `Resolve`, `Equals`, `Refresh`. Checks `!ReferenceEquals(_capture, capture)`, `endpoints is not null && currentDevice is not null && !string.Equals(currentDevice,…`. Writes `error`.
- `void ReportUnavailable(Exception? error)` [109](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L109). Calls `Log.Error`. Checks `_reportedUnavailable`. Writes `_reportedUnavailable`.
- `void CloseCapture()` [117](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L117). Calls `Interlocked.Exchange`, `Dispose`, `Log.Error`. Writes `_activeDevice`.
- `void Stop()` [125](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L125). Calls `CloseCapture`, `Dispose`, `Log.Error`. Writes `_endpoints`.
- `void Dispose()` [137](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L137). Calls `Stop`. Expression `Stop()`.
- **`interface ILoopbackEndpoints`** [140](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L140). Interfaces or base types `IDisposable`.
- `string? Resolve(string? requestedId)` [143](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L143). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `IAudioCaptureStream Open(string endpointId)` [144](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L144). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- **`class WasapiLoopbackEndpoints`** [147](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L147). Interfaces or base types `ILoopbackEndpoints`.
- `WasapiLoopbackEndpoints()` [152](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L152). Calls `_enumerator.CreateNotificationClient`, `Log.Warn`, `ex.GetType`. Checks `e.Flow == DataFlow.Render && e.Role == Role.Console`. Writes `_notifications`.
- `string? Resolve(string? requestedId)` [170](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L170). Calls `_enumerator.TryGetDefaultAudioEndpoint`, `_enumerator.GetDevice`. Checks `requestedId is null`, `!_enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Console, out var devic…`.
- `IAudioCaptureStream Open(string endpointId)` [181](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L181). Calls `_enumerator.GetDevice`, `WithBufferLength`, `WithEventSync`, `WithSharedMode`, `WithLoopbackCapture`.
- `void Dispose()` [185](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L185). Calls `Dispose`, `_enumerator.Dispose`. Writes `Changed`.

**AudioLoopback state and signals**

`object _lifecycle (_lifecycle = new())` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L12), `Func<ILoopbackEndpoints> _openEndpoints` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L13), `ILoopbackEndpoints? _endpoints` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L14), `IAudioCaptureStream? _capture` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L15), `string? _requestedDevice` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L16), `string? _activeDevice` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L17), `bool _reportedUnavailable` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L18).

`event RawAudioHandler? DataAvailable` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L23), `event Action? StreamChanged` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L24), `event Action<Exception?>? Faulted` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L25).

**ILoopbackEndpoints state and signals**

`event Action? Changed` [142](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L142).

**WasapiLoopbackEndpoints state and signals**

`MMDeviceEnumerator _enumerator (_enumerator = new())` [149](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L149), `MMDeviceNotificationClient? _notifications` [150](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L150), `event Action? Changed` [168](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/AudioLoopback.cs#L168).


#### Buddy.Audio/WasapiCaptureStream.cs

Wraps a single NAudio recorder and endpoint with format detection, muted-packet handling and deterministic cleanup. Used by mic and loopback so format and lifetime behavior stay consistent. [WasapiCaptureStream.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs).

- **`interface IAudioCaptureStream`** [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L7). Interfaces or base types `IDisposable`.
- `void Start()` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L11). Starts the resource or operation described by this type.
- **`class WasapiCaptureStream`** [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L15). Owns the NAudio recorder and the endpoint it was built from. Interfaces or base types `IAudioCaptureStream`.
- `WasapiCaptureStream(MMDevice device, WasapiRecorderBuilder builder)` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L24). Calls `Build`, `builder.WithDevice`, `device.Dispose`. Writes `_device`, `_recorder`, `_format`.
- `void Start()` [47](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L47). Calls `_recorder.StartRecording`. Expression `_recorder.StartRecording()`.
- `void OnData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)` [49](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L49). Calls `Volatile.Read`, `silence.Fill`. Checks `Volatile.Read(ref _disposed) != 0`, `(flags & AudioClientBufferFlags.Silent) == 0`.
- `void OnStopped(object? sender, StoppedEventArgs e)` [62](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L62). Calls `Volatile.Read`. Checks `Volatile.Read(ref _disposed) == 0`.
- `void Dispose()` [67](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L67). Calls `Interlocked.Exchange`, `_recorder.Dispose`, `_device.Dispose`. Checks `Interlocked.Exchange(ref _disposed, 1) != 0`.

**IAudioCaptureStream state and signals**

`event RawAudioHandler? DataAvailable` [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L9), `event Action<Exception?>? Faulted` [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L10).

**WasapiCaptureStream state and signals**

`MMDevice _device` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L17), `WasapiRecorder _recorder` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L18), `AudioFormatInfo _format` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L19), `int _disposed` [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L20), `Guid IeeeFloatSubtype (IeeeFloatSubtype = new("00000003-0000-0010-8000-00aa00389b71"))` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L22), `AudioFormatInfo Format` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L41), `bool EchoCancellationControlAvailable` [42](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L42).

`event RawAudioHandler? DataAvailable` [44](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L44), `event Action<Exception?>? Faulted` [45](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiCaptureStream.cs#L45).


#### Buddy.Audio/WasapiDevices.cs

Defines microphone, speaker, endpoint selection and device catalog. The adapters translate between Core interfaces and NAudio while observing device availability, cancellation and resource ownership. [WasapiDevices.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs).

- **`class WasapiMicrophone`** [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L9). WASAPI microphone (shared mode). Communications mode requests the Windows voice-processing path. Interfaces or base types `IMicrophone`.
- `void Start(string? deviceId, bool communicationsMode)` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L21). Calls `Stop`, `WithBufferLength`, `WithEventSync`, `WithSharedMode`, `builder.WithCommunicationsMode`. Checks `communicationsMode`, `ReferenceEquals(Volatile.Read(ref _capture), capture)`. Writes `builder`, `_isCapturing`, `EchoCancellationControlAvailable`, `LastStartUsedCommunications`.
- `void Stop()` [58](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L58). Calls `Interlocked.Exchange`, `Dispose`. Writes `_isCapturing`.
- `void Dispose()` [68](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L68). Calls `Stop`. Expression `Stop()`.
- **`class WasapiEndpoint`** [71](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L71).
- `MMDevice OpenPreferred(MMDeviceEnumerator enumerator, string? id, DataFlow flow)` [73](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L73). Calls `IsNullOrWhiteSpace`, `enumerator.GetDevice`, `Log.Warn`, `ex.GetType`, `Dispose`. Checks `!string.IsNullOrWhiteSpace(id)`, `selected.DataFlow == flow && selected.State == DeviceState.Active`. Writes `selected`.
- **`class WasapiSpeaker(PlaybackBuffer buffer)`** [102](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L102). WASAPI speaker pulling 24 kHz mono PCM16 from the shared playback buffer (Windows converts to the mix format). Interfaces or base types `ISpeaker`.
- `void Start(string? deviceId)` [110](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L110). Calls `Stop`, `WasapiEndpoint.OpenPreferred`, `Build`, `WithDevice`, `WithLatency`. Checks `_player is { PlaybackState: PlaybackState.Playing }`, `ReferenceEquals(Volatile.Read(ref _player), player)`. Writes `_device`.
- `void Stop()` [136](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L136). Calls `Interlocked.Exchange`, `Dispose`. Writes `_device`.
- `void Dispose()` [145](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L145). Calls `Stop`. Expression `Stop()`.
- **`class BufferProvider(PlaybackBuffer buffer)`** [147](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L147). Interfaces or base types `IWaveProvider`.
- `int Read(Span<byte> destination)` [150](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L150). Calls `buffer.Read`.
- **`class WasapiDeviceCatalog`** [158](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L158). Interfaces or base types `IAudioDeviceCatalog`, `IDisposable`.
- `WasapiDeviceCatalog()` [163](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L163). Calls `_enumerator.CreateNotificationClient`, `_enumerator.Dispose`. Writes `_notifications`.
- `IReadOnlyList<AudioDevice> CaptureDevices()` [179](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L179). Calls `List`. Expression `List(DataFlow.Capture)`.
- `IReadOnlyList<AudioDevice> RenderDevices()` [180](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L180). Calls `List`. Expression `List(DataFlow.Render)`.
- `List<AudioDevice> List(DataFlow flow)` [182](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L182). Calls `_enumerator.TryGetDefaultAudioEndpoint`, `_enumerator.EnumerateAudioEndPoints`, `result.Add`.
- `void Dispose()` [196](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L196). Calls `_notifications.Dispose`, `_enumerator.Dispose`.

**WasapiMicrophone state and signals**

`object _lifecycle (_lifecycle = new())` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L11), `WasapiCaptureStream? _capture` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L12), `bool _isCapturing` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L13), `bool IsCapturing` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L15), `bool LastStartUsedCommunications` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L16), `bool EchoCancellationControlAvailable` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L17), `event RawAudioHandler? DataAvailable` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L18).

`event Action<Exception?>? Faulted` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L19).

**WasapiSpeaker state and signals**

`WasapiPlayer? _player` [104](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L104), `MMDevice? _device` [105](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L105), `bool IsRunning` [107](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L107), `event Action<Exception?>? Faulted` [108](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L108).

**BufferProvider state and signals**

`WaveFormat WaveFormat = new(PlaybackBuffer.SampleRate, 16, 1)` [149](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L149).

**WasapiDeviceCatalog state and signals**

`MMDeviceEnumerator _enumerator (_enumerator = new())` [160](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L160), `MMDeviceNotificationClient _notifications` [161](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L161), `event Action? DevicesChanged` [177](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/WasapiDevices.cs#L177).


### Buddy.Core

#### Buddy.Core/Audio/AudioContracts.cs

Defines microphone, speaker, loopback and device-list interfaces plus format, source and callback contracts. The app can substitute a fake without changing the controller. [AudioContracts.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs).

- **`record AudioFormatInfo(int SampleRate, int Channels, int BitsPerSample, bool IsFloat)`** [3](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L3). Carries the values in its declaration.
- **`record AudioDevice(string Id, string Name, bool IsDefault)`** [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L8). Carries the values in its declaration.
- **`delegate void RawAudioHandler(ReadOnlySpan<byte> data, AudioFormatInfo format)`** [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L10). Defines the callback signature.
- **`interface IMicrophone`** [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L13). Microphone endpoint. Implementations must deliver no data after Stop returns. Interfaces or base types `IDisposable`.
- `void Start(string? deviceId, bool communicationsMode)` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L17). Communications mode asks Windows for its voice-processing path (may include driver AEC/NS).
- `void Stop()` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L18). Stops the current operation and makes later cleanup safe.
- **`interface IAudioLoopback`** [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L25). Playback capture endpoint. Stop waits for in-flight capture callbacks. Interfaces or base types `IDisposable`.
- `void Start(string? renderDeviceId)` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L27). Starts the resource or operation described by this type.
- `void Stop()` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L28). Stops the current operation and makes later cleanup safe.
- **`enum AudioCaptureSource`** [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L37). Values `Microphone`, `SystemOutput`.
- **`interface ISpeaker`** [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L40). Speaker endpoint that pulls 24 kHz mono PCM16 from a PlaybackBuffer. Interfaces or base types `IDisposable`.
- `void Start(string? deviceId)` [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L43). Starts the resource or operation described by this type.
- `void Stop()` [44](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L44). Stops the current operation and makes later cleanup safe.
- **`interface IAudioDeviceCatalog`** [48](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L48).
- `IReadOnlyList<AudioDevice> CaptureDevices()` [50](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L50). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `IReadOnlyList<AudioDevice> RenderDevices()` [51](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L51). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.

**AudioFormatInfo state and signals**

`int BlockAlign` [5](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L5).

**IMicrophone state and signals**

`bool IsCapturing` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L15), `event RawAudioHandler? DataAvailable` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L19), `event Action<Exception?>? Faulted` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L21).

**IAudioLoopback state and signals**

`event RawAudioHandler? DataAvailable` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L30), `event Action? StreamChanged` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L32), `event Action<Exception?>? Faulted` [34](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L34).

**ISpeaker state and signals**

`bool IsRunning` [42](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L42), `event Action<Exception?>? Faulted` [45](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L45).

**IAudioDeviceCatalog state and signals**

`event Action? DevicesChanged` [52](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/AudioContracts.cs#L52).


#### Buddy.Core/Audio/CapturePipeline.cs

Combines PCM decode, mono resampling, chunking, RMS measurement and speech gating. EnergyVad is a local rolling state machine with pre-roll, onset and hangover thresholds. [CapturePipeline.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs).

- **`class CapturePipeline`** [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L7). Device audio (any rate/channels/format) → mono float → 16 kHz → PCM16 chunks of ChunkMilliseconds. Runs on the capture thread; allocation is limited to one small array per emitted chunk.
- `CapturePipeline(Action<byte[], float> chunkReady)` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L23). Writes `_chunkReady`. Expression `_chunkReady = chunkReady`.
- `void Process(ReadOnlySpan<byte> data, AudioFormatInfo format)` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L27). Calls `format.Equals`, `PcmConverter.ToMonoFloat`, `MaxOutputFor`, `_resampler.Process`, `_mono.AsSpan`. Checks `!format.Equals(_format)`, `frames == 0`. Writes `_format`, `_resampler`, `_pendingCount`, `_mono`.
- `void Flush()` [56](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L56). Emits any partial chunk (used when push-to-talk is released). Calls `Emit`. Checks `_pendingCount > 0`.
- `void Reset()` [61](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L61). Calls `Reset`, `Volatile.Write`. Writes `_pendingCount`.
- `void Emit()` [68](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L68). Calls `_pending.AsSpan`, `PcmConverter.Rms`, `Volatile.Write`, `PcmConverter.FloatToPcm16`, `_chunkReady`. Writes `_pendingCount`.
- **`class EnergyVad`** [84](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L84). Hands-free voice activity gate on 16 kHz chunks: adaptive noise floor, pre-roll and hangover. While the pet is speaking the threshold is multiplied by an echo factor (half-duplex echo mitigation).
- `EnergyVad(int preRollMs = 320, int hangoverMs = 900, int onsetChunks = 1)` [94](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L94). Calls `Math.Max`. Writes `_preRollChunks`, `_hangoverChunks`, `_onsetChunks`.
- `(IReadOnlyList<byte[]> Send, bool SpeechEnded) Feed(byte[] chunk, float rms, double echoFactor)` [105](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L105). Feeds one chunk; returns chunks that should be transmitted (possibly including pre-roll) and whether speech ended. Calls `Math.Max`, `_preRoll.Enqueue`, `_preRoll.Dequeue`, `Array.Empty`, `send.AddRange`. Checks `!InSpeech`, `_loudChunks < _onsetChunks`. Writes `_loudChunks`, `_noiseFloor`, `InSpeech`, `_silentChunks`.
- `void Reset()` [139](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L139). Calls `_preRoll.Clear`. Writes `InSpeech`, `_silentChunks`, `_loudChunks`.

**CapturePipeline state and signals**

`int TargetRate (TargetRate = 16000)` [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L9), `int ChunkMilliseconds (ChunkMilliseconds = 40)` [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L10), `int ChunkSamples (ChunkSamples = TargetRate * ChunkMilliseconds / 1000)` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L11), `Action<byte[], float> _chunkReady` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L13), `StreamingResampler? _resampler` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L14), `AudioFormatInfo? _format` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L15), `float[] _mono (_mono = new float[4096])` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L16).

`float[] _resampled (_resampled = new float[2048])` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L17), `float[] _pending (_pending = new float[ChunkSamples])` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L18), `int _pendingCount` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L19), `float _level` [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L20), `float Level` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L25).

**EnergyVad state and signals**

`Queue<byte[]> _preRoll (_preRoll = new())` [86](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L86), `int _preRollChunks` [87](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L87), `int _hangoverChunks` [88](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L88), `float _noiseFloor (_noiseFloor = 0.005f)` [89](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L89), `int _silentChunks` [90](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L90), `int _onsetChunks` [91](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L91), `int _loudChunks` [92](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L92).

`float MinThreshold = 0.012f` [101](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L101), `bool InSpeech` [102](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/CapturePipeline.cs#L102).


#### Buddy.Core/Audio/InputQueue.cs

Bounded queue of audio and input markers. Drops old audio under pressure, tracks a generation for stale data and signals a waiting sender asynchronously. [InputQueue.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs).

- **`enum InputKind`** [3](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L3). Values `Audio`, `ActivityStart`, `ActivityEnd`, `AudioStreamEnd`, `Video`.
- **`record InputItem(InputKind Kind, byte[]? Audio)`** [5](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L5). Carries the values in its declaration.
- `InputItem Chunk(byte[] pcm)` [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L7). Expression `new(InputKind.Audio, pcm)`.
- `InputItem Frame(byte[] jpeg)` [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L9). A JPEG screen frame; at most one is queued at a time (a newer frame replaces an unsent older one). Expression `new(InputKind.Video, jpeg)`.
- **`class InputQueue`** [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L20). Bounded microphone → network queue. When full, the oldest *audio* chunk is dropped; activity markers are never dropped so turn boundaries stay consistent. Clear bumps a generation counter so a chunk racing with a clear (for example during mic mute) can never be read afterwards.
- `InputQueue(int maxAudioChunks)` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L28). Writes `MaxAudioChunks`. Expression `MaxAudioChunks = maxAudioChunks`.
- `bool Enqueue(InputItem item, long? expectedGeneration = null)` [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L38). Enqueue tagged with the generation observed by the producer; stale items are rejected. Calls `_items.Remove`, `_items.AddLast`, `_signal.Release`. Checks `expectedGeneration is { } g && g != _generation`, `item.Kind == InputKind.Video`. Writes `node`.
- `void Clear()` [69](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L69). Calls `_items.Clear`. Writes `_audioCount`.
- `bool TryDequeue(out InputItem item)` [79](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L79). Calls `_items.RemoveFirst`. Checks `node.Value.Item.Kind == InputKind.Audio`, `node.Value.Generation != _generation`. Writes `item`.
- `ValueTask<InputItem> DequeueAsync(CancellationToken ct)` [96](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L96). Calls `TryDequeue`, `ConfigureAwait`, `_signal.WaitAsync`. Checks `TryDequeue(out var item)`.

**InputItem state and signals**

`InputItem Start (Start = new(InputKind.ActivityStart, null))` [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L10), `InputItem End (End = new(InputKind.ActivityEnd, null))` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L11), `InputItem StreamEnd (StreamEnd = new(InputKind.AudioStreamEnd, null))` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L12).

**InputQueue state and signals**

`object _gate (_gate = new())` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L22), `LinkedList<(long Generation, InputItem Item)> _items (_items = new())` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L23), `SemaphoreSlim _signal (_signal = new(0))` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L24), `int _audioCount` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L25), `long _generation` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L26), `int MaxAudioChunks` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L30), `long DroppedChunks` [31](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L31).

`long Generation` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L32), `int Count` [34](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L34), `int AudioCount` [35](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/InputQueue.cs#L35).


#### Buddy.Core/Audio/PcmConverter.cs

Converts device sample formats to mono floats and encodes signed PCM16. Also computes RMS so gates, animation and tests use consistent units. [PcmConverter.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PcmConverter.cs).

- **`class PcmConverter`** [5](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PcmConverter.cs#L5).
- `int ToMonoFloat(ReadOnlySpan<byte> data, AudioFormatInfo format, Span<float> destination)` [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PcmConverter.cs#L8). Converts interleaved device audio to mono float [-1, 1]. Returns frames written. Calls `Math.Min`, `ReadSample`, `data.Slice`. Writes `destination[f]`.
- `float ReadSample(ReadOnlySpan<byte> s, AudioFormatInfo format)` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PcmConverter.cs#L25). Calls `BinaryPrimitives.ReadDoubleLittleEndian`, `BinaryPrimitives.ReadSingleLittleEndian`, `BinaryPrimitives.ReadInt16LittleEndian`, `BinaryPrimitives.ReadInt32LittleEndian`. Checks `format.IsFloat`.
- `void FloatToPcm16(ReadOnlySpan<float> source, Span<byte> destination)` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PcmConverter.cs#L41). Calls `Math.Clamp`, `BinaryPrimitives.WriteInt16LittleEndian`, `destination.Slice`, `Math.Round`.
- `float Rms(ReadOnlySpan<float> samples)` [50](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PcmConverter.cs#L50). Calls `Math.Sqrt`. Checks `samples.IsEmpty`.
- `float RmsPcm16(ReadOnlySpan<byte> pcm)` [58](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PcmConverter.cs#L58). Calls `BinaryPrimitives.ReadInt16LittleEndian`, `pcm.Slice`, `Math.Sqrt`. Checks `n == 0`.

#### Buddy.Core/Audio/PlaybackBuffer.cs

Thread-safe bounded output ring. Tracks output level and recent audio, applies mute and lets the WASAPI provider pull samples at the hardware's pace. [PlaybackBuffer.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs).

- **`class PlaybackBuffer`** [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L8). Bounded ring buffer of 24 kHz mono PCM16 model speech. The speaker pulls from it on the audio thread; the conversation controller pushes into it. Mute outputs silence without stopping consumption, so timing and animation stay consistent. Clear drops obsolete speech immediately on interruption.
- `PlaybackBuffer(TimeSpan capacity)` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L19). Calls `Math.Max`. Writes `_ring`.
- `bool RecentlyActive(TimeSpan tail)` [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L37). True while audio was audible recently (used by the hands-free echo gate). Calls `Interlocked.Read`. Expression `!IsEmpty || Environment.TickCount64 - Interlocked.Read(ref _lastAudioTicks) < tail.TotalMilliseconds`.
- `int Write(ReadOnlySpan<byte> pcm)` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L41). Appends audio. Returns bytes accepted; the rest is dropped and counted. Calls `Math.Min`, `CopyTo`, `_ring.AsSpan`, `pcm.Slice`.
- `int Read(Span<byte> destination)` [59](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L59). Fills destination fully, padding with silence. Returns real audio bytes read. Calls `Math.Min`, `CopyTo`, `_ring.AsSpan`, `Clear`, `PcmConverter.RmsPcm16`. Checks `got > 0`, `_muted`. Writes `got`, `_read`, `rms`.
- `void Clear()` [86](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L86). Calls `Volatile.Write`, `Interlocked.Exchange`. Writes `_read`, `_count`.
- `int BytesFor(TimeSpan duration)` [98](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L98). Converts a duration at 24 kHz mono PCM16 to bytes. Expression `(int)(duration.TotalSeconds * SampleRate) * 2`.

**PlaybackBuffer state and signals**

`int SampleRate (SampleRate = 24000)` [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L10), `object _gate (_gate = new())` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L11), `byte[] _ring` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L12), `int _read` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L13), `int _count` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L14), `bool _muted` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L15), `float _level` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L16).

`long _lastAudioTicks` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L17), `bool Muted` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L25), `long DroppedBytes` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L26), `int CapacityBytes` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L27), `int BufferedBytes` [29](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L29), `TimeSpan Buffered` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L30), `bool IsEmpty` [31](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L31).

`float Level` [34](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/PlaybackBuffer.cs#L34).


#### Buddy.Core/Audio/StreamingResampler.cs

Windowed-sinc filtering, interpolation and retained tail state. Converts incoming sample rates to the fixed transport rate while avoiding discontinuities across callbacks. [StreamingResampler.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs).

- **`class StreamingResampler`** [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L7). Streaming mono resampler: windowed-sinc low-pass (anti-aliasing) followed by linear interpolation. Good enough for speech at 16 kHz and cheap (~3 M multiply-adds per second at 48 kHz input).
- `StreamingResampler(int inputRate, int outputRate, int tapCount = 63)` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L17). Calls `Math.Min`, `DesignLowPass`. Checks `inputRate <= 0 || outputRate <= 0`. Writes `InputRate`, `OutputRate`, `_step`, `_taps`.
- `int MaxOutputFor(int inputCount)` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L32). Calls `Math.Ceiling`. Expression `(int)Math.Ceiling(inputCount / _step) + 2`.
- `int Process(ReadOnlySpan<float> input, Span<float> output)` [34](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L34). Calls `_scratch.AsSpan`, `Math.Floor`. Checks `n == 0`, `_scratch.Length < n`. Writes `_scratch`, `_history[_historyIndex]`, `idx`, `filtered[i]`.
- `void Reset()` [71](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L71). Calls `Array.Clear`. Writes `_historyIndex`, `_position`, `_lastFiltered`.
- `float[] DesignLowPass(int count, double cutoff)` [79](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L79). Calls `Math.Sin`, `Math.Cos`. Writes `taps[i]`.

**StreamingResampler state and signals**

`double _step` [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L9), `float[] _taps` [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L10), `float[] _history` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L11), `int _historyIndex` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L12), `double _position` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L13), `float _lastFiltered` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L14), `float[] _scratch (_scratch = new float[4096])` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L15).

`int InputRate` [29](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L29), `int OutputRate` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Audio/StreamingResampler.cs#L30).


#### Buddy.Core/Common/AppPaths.cs

Resolves the per-user data root and override and provides file locations. The install path is outside the per-user data root. [AppPaths.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/AppPaths.cs).

- **`class AppPaths`** [4](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/AppPaths.cs#L4). Per-user data locations. BUDDY_DATA_DIR overrides the root (used by tests and demos).
- `AppPaths(string root)` [6](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/AppPaths.cs#L6). Calls `Directory.CreateDirectory`. Writes `Root`.
- `AppPaths Default()` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/AppPaths.cs#L17). Calls `Environment.GetEnvironmentVariable`, `IsNullOrWhiteSpace`, `Path.Combine`, `Environment.GetFolderPath`.

**AppPaths state and signals**

`string Root` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/AppPaths.cs#L12), `string SettingsFile` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/AppPaths.cs#L13), `string DatabaseFile` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/AppPaths.cs#L14), `string LogDirectory` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/AppPaths.cs#L15).


#### Buddy.Core/Common/Log.cs

Small synchronized logger with rotation. Sanitizer applies recognizable key and query-parameter patterns before log output. [Log.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs).

- **`class Log`** [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs#L10). Tiny size-capped file logger. Every line passes through Sanitizer so API keys never reach disk. Raw microphone audio and transcripts are never logged by the app.
- `void Init(string logDirectory)` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs#L16). Calls `Directory.CreateDirectory`, `Path.Combine`. Writes `_path`.
- `void Info(string message)` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs#L22). Calls `Write`. Expression `Write("INF", message)`.
- `void Warn(string message)` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs#L23). Calls `Write`. Expression `Write("WRN", message)`.
- `void Error(string message, Exception? ex = null)` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs#L25). Calls `Write`, `ex.GetType`. Expression `Write("ERR", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}")`.
- `void Write(string level, string message)` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs#L28). Calls `Sanitizer.Clean`, `Debug.WriteLine`, `File.Move`, `File.AppendAllText`. Checks `path is null`, `info.Exists && info.Length > MaxBytes`.
- **`class Sanitizer`** [48](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs#L48).
- `Regex KeyParameter()` [50](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs#L50). Declares a generated expression used by the enclosing component.
- `Regex GoogleApiKey()` [53](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs#L53). Declares a generated expression used by the enclosing component.
- `string Clean(string text)` [56](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs#L56). Calls `Replace`, `GoogleApiKey`, `KeyParameter`. Expression `GoogleApiKey().Replace(KeyParameter().Replace(text, "$1***"), "AIza***")`.

**Log state and signals**

`long MaxBytes (MaxBytes = 1_000_000)` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs#L12), `object Gate (Gate = new())` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs#L13), `string? _path` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Common/Log.cs#L14).


#### Buddy.Core/Conversation/ConversationController.cs

Serializes commands and owns the companion or practice state machine. Manages audio capture and playback, screen turns, connection recovery, tools, captions, memory recording and orderly shutdown. [ConversationController.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs).

- **`class ConversationDependencies`** [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L13).
- **`class ConversationController`** [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L37). Conversation orchestration. All state lives on a single actor loop: public methods only post commands, so the UI thread never blocks on audio, network or SQLite. Network connect, audio upload and event reading run as separate tasks that post their results back to the loop. Stale results from old connections are ignored by connection id. Interfaces or base types `IAsyncDisposable`.
- `ConversationController(ConversationDependencies deps)` [104](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L104). Calls `Clone`, `deps.Settings`, `deps.Time.GetUtcNow`, `BuildStatus`, `Post`. Checks `!IsPractice`, `_handsFree && !_micMuted`. Writes `_deps`, `_settings`, `_vad`, `_micMuted`.
- `void PushToTalkDown()` [148](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L148). Calls `Post`. Expression `Post(OnPushToTalkDown)`.
- `void PushToTalkUp()` [149](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L149). Calls `Post`. Expression `Post(OnPushToTalkUp)`.
- `void SendText(string text)` [150](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L150). Calls `Post`, `OnSendText`. Expression `Post(() => OnSendText(text))`.
- `void RequestInterviewQuestion()` [151](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L151). Calls `Post`, `OnSendText`. Expression `Post(() => OnSendText(MockInterview.OpenPrompt, practiceCommand: true))`.
- `void RequestInterviewDebrief()` [152](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L152). Calls `Post`, `OnSendText`. Expression `Post(() => OnSendText(MockInterview.DebriefPrompt, practiceCommand: true))`.
- `void CancelInterviewAnswer()` [154](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L154). Calls `Post`, `GoQuiet`, `Say`. Checks `!IsPractice || !_pttActive`.
- `void StopResponse()` [160](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L160). Calls `Post`. Expression `Post(OnStopResponse)`.
- `void SetMicMuted(bool muted)` [161](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L161). Calls `Post`, `OnSetMicMuted`. Expression `Post(() => OnSetMicMuted(muted))`.
- `void SetSpeakerMuted(bool muted)` [162](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L162). Calls `Post`, `OnSetSpeakerMuted`. Expression `Post(() => OnSetSpeakerMuted(muted))`.
- `void SetHidden(bool hidden)` [163](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L163). Calls `Post`, `OnSetHidden`. Expression `Post(() => OnSetHidden(hidden))`.
- `void SetSessionLocked(bool locked)` [164](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L164). Calls `Post`, `OnSetLocked`. Expression `Post(() => OnSetLocked(locked))`.
- `void AttachScreenFrame(ScreenFrame frame)` [166](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L166). Attaches a screenshot the user just picked; it is sent with their next spoken or typed turn. Calls `Post`, `Touch`. Writes `_attachedFrame`. Expression `Post(() => { _attachedFrame = frame; Touch(); })`.
- `void ClearScreenFrame()` [167](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L167). Calls `Post`. Writes `_attachedFrame`. Expression `Post(() => _attachedFrame = null)`.
- `void RefreshScreenState()` [169](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L169). Re-reads live-share state from the screen source (call after starting or stopping sharing). Calls `Post`, `StopLiveFrames`, `_frameChanges.Reset`. Checks `_deps.Screen is { IsLiveSharing: false }`. Writes `_liveShareProblemShown`.
- `void EndSession()` [171](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L171). Stops any answer and closes the Gemini connection now (the next turn opens a fresh session). Calls `Post`, `OnStopResponse`, `CloseConnectionAsync`. Writes `_resumptionHandle`, `_`. Expression `Post(() => { OnStopResponse(); _resumptionHandle = null; _ = CloseConnectionAsync("session ended"); })`.
- `void ApplySettings()` [179](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L179). Re-reads settings (mode, model, voice, persona). Context changes apply from the next session. Calls `Post`. Expression `Post(OnApplySettings)`.
- `Task FlushAsync()` [182](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L182). Completes after all previously posted commands have run (used by tests and shutdown). Calls `_commands.Writer.TryWrite`, `tcs.TrySetResult`. Checks `!_commands.Writer.TryWrite(() => { tcs.TrySetResult(); return Task.CompletedTask; })`.
- `Task TickForTestAsync()` [189](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L189). Calls `Post`, `OnTick`, `tcs.TrySetResult`.
- `void Post(Func<Task> work)` [196](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L196). Calls `_commands.Writer.TryWrite`. Expression `_commands.Writer.TryWrite(work)`.
- `void Post(Action work)` [197](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L197). Calls `_commands.Writer.TryWrite`, `work`. Expression `_commands.Writer.TryWrite(() => { work(); return Task.CompletedTask; })`.
- `Task RunLoopAsync()` [199](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L199). Calls `ConfigureAwait`, `_commands.Reader.ReadAllAsync`, `work`, `Log.Error`, `PublishIfChanged`.
- `void OnPushToTalkDown()` [211](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L211). Checks state and mic permission, prepares a new manual activity, connects or interrupts existing work and associates selected screen context if available. Calls `Touch`, `Say`, `BargeIn`, `CloseTurnRecords`, `ClearInput`. Checks `_hidden || _locked || (IsPractice && _activity != ActivityState.Idle)`, `_micMuted`. Writes `_pttActive`, `_suppressResponse`, `_practiceVoiceEnded`, `_practiceListenStarted`.
- `void OnPushToTalkUp()` [257](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L257). Stops capture, flushes a final PCM fragment and ends a qualifying manual turn. Discards sub-threshold turns and reports the outcome. Calls `StopLiveFrames`, `StopCapture`, `Touch`, `Volatile.Read`, `ClearInput`. Checks `!_pttActive`, `Volatile.Read(ref _turnChunks) < MinimumTurnChunks`. Writes `_pttActive`, `_suppressResponse`, `_activity`, `_waitingSinceTicks`.
- `void BargeIn(bool expectServerInterrupt = true)` [285](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L285). Clears queued speech and tracks the remote interruption boundary so an older answer does not replay during the user's new turn. Calls `_deps.Playback.Clear`. Checks `_activity == ActivityState.Speaking || !_deps.Playback.IsEmpty || _generating`, `_generating && expectServerInterrupt`. Writes `_awaitingInterruption`, `_generating`, `_turnDone`, `_activity`.
- `void OnSendText(string text, bool practiceCommand = false)` [299](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L299). Separates built-in practice commands, local memory intents and remote typed turns. Tracks the image attachment together with its user text. Calls `text.Trim`, `Touch`, `BargeIn`, `CloseTurnRecords`, `_deps.Memory.NoteUserUtterance`. Checks `practiceCommand && !IsPractice`, `IsPractice && (_locked || _activity != ActivityState.Idle || _connection is Connecti…`. Writes `text`, `_suppressResponse`, `_activity`, `_waitingSinceTicks`.
- `void DispatchText(string text, ScreenFrame? frame)` [346](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L346). Chooses a simple text send or one completed text-and-image message, preserving the association of a frame with its prompt. Calls `SendSafeAsync`, `tr.SendTextAsync`, `tr.SendTextWithImageAsync`, `EnsureConnection`. Checks `frame is not null`, `_connection == ConnectionState.Connected && _transport is { } t`. Writes `_turnHadScreen`, `_`, `_pendingText`, `_pendingTextFrame`.
- `CaptureResult SafeCaptureShared(IScreenSource screen)` [363](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L363). Calls `screen.CaptureShared`, `Log.Error`.
- `void StartLiveFrames()` [374](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L374). While the user speaks during live sharing: one frame per second, only when the screen changed. Calls `_frameChanges.Reset`, `CancellationTokenSource.CreateLinkedTokenSource`, `Task.Run`, `SafeCaptureShared`, `_frameChanges.HasChanged`. Checks `_deps.Screen is not { IsLiveSharing: true } screen || _liveFrameLoop is not null`, `result.Frame is { } f && _frameChanges.HasChanged(f.Thumbnail)`. Writes `_liveFrameLoop`, `_`.
- `void StopLiveFrames()` [399](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L399). Calls `Cancel`, `Dispose`. Writes `_liveFrameLoop`.
- `void OnLiveShareProblem(CaptureResult result)` [408](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L408). Calls `StopLiveFrames`, `StopLiveShare`, `Say`. Checks `result.Outcome == CaptureOutcome.TargetGone`, `!_liveShareProblemShown`. Writes `_liveShareProblemShown`.
- `void HandleLookAtScreen(int id, FunctionCall call)` [424](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L424). Gemini asked to look: the user picks a window (or cancels); the image goes back inside the tool result. Calls `RespondToTool`, `call.Args.TryGetProperty`, `MemoryText.ForPrompt`, `r.GetString`, `Task.Run`. Checks `_deps.Screen is not { } screen`, `screen.IsLiveSharing`. Writes `_waitingSinceTicks`, `_`, `result`, `_pendingScreenTools`.
- `void RespondToTool(int id, FunctionResponse response)` [478](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L478). Calls `SendSafeAsync`, `tr.SendToolResponseAsync`. Checks `_transport is { } t && id == _connectionId`. Writes `_awaitingToolFollowUp`, `_`.
- `void AnswerOffline(string text, LiveErrorKind reason)` [484](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L484). Calls `CloseTurnRecords`, `Say`, `_deps.Memory.AnswerLocally`, `Append`, `_modelTurn.Clear`. Checks `IsPractice`, `reason == LiveErrorKind.MissingKey`. Writes `_activity`.
- `void OnStopResponse()` [505](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L505). Calls `Touch`, `_deps.Playback.Clear`, `CloseTurnRecords`. Checks `_generating || _activity == ActivityState.Waiting`, `_activity is ActivityState.Speaking or ActivityState.Waiting`. Writes `_suppressResponse`, `_generating`, `_turnDone`, `_pendingText`.
- `void OnSetMicMuted(bool muted)` [517](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L517). Calls `PersistToggle`, `StopLiveFrames`, `StopCapture`, `ClearInput`, `_input.Enqueue`. Checks `_micMuted == muted`, `muted`. Writes `_micMuted`, `s.MicMuted`, `_pttActive`, `_suppressResponse`.
- `void OnSetSpeakerMuted(bool muted)` [544](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L544). Calls `PersistToggle`. Writes `_speakerMuted`, `_deps.Playback.Muted`, `s.SpeakerMuted`.
- `void OnSetHidden(bool hidden)` [555](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L555). Hidden pet = quiet pet: capture stops, any answer is stopped and the connection closes. Mute settings are not changed. Showing it again resumes hands-free listening only if hands-free mode is on. Calls `GoQuiet`, `StartHandsFreeCapture`. Checks `_hidden == hidden`, `hidden`. Writes `_hidden`.
- `void OnSetLocked(bool locked)` [563](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L563). Calls `GoQuiet`, `StartHandsFreeCapture`. Checks `_locked == locked`, `locked`. Writes `_locked`.
- `void GoQuiet(string reason)` [571](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L571). Calls `StopLiveFrames`, `StopLiveShare`, `StopCapture`, `ClearInput`, `OnStopResponse`. Writes `_attachedFrame`, `_pttActive`, `_activity`, `_`.
- `void OnApplySettings()` [585](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L585). Compares a fresh snapshot, invalidates stale setup, safely swaps device adapters and updates mode, echo and loopback behavior. Calls `Clone`, `_deps.Settings`, `OnPushToTalkUp`, `StopCapture`, `_input.Enqueue`. Checks `sessionShapeChanged`, `inputChanged && _mic is not null`. Writes `_settings`, `_echoFactor`, `_contextStale`, `_resumptionHandle`.
- `void OnMemoryChanged(MemoryChange change, bool viaTool)` [639](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L639). Calls `CloseConnectionAsync`. Checks `viaTool && change.Kind == MemoryChangeKind.Updated`, `IsQuiet && _connection == ConnectionState.Connected`. Writes `_contextStale`, `_resumptionHandle`, `_`.
- `void StartHandsFreeCapture()` [651](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L651). Calls `_vad.Reset`, `StartCapture`, `EnsureTicker`. Checks `!_handsFree || _micMuted || _hidden || _locked || _captureOpen`, `StartCapture(communications: true)`.
- `void OnHandsFreeSpeechStart()` [658](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L658). Calls `Touch`, `BargeIn`, `CloseTurnRecords`, `_deps.Memory.NoteUserUtterance`, `_input.Enqueue`. Checks `_attachedFrame is { } attached`, `_deps.Screen is { IsLiveSharing: true }`. Writes `_suppressResponse`, `_activity`, `_attachedFrame`.
- `void OnHandsFreeSpeechEnd()` [676](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L676). Calls `StopLiveFrames`. Checks `_activity == ActivityState.Listening`. Writes `_activity`, `_waitingSinceTicks`.
- `bool StartCapture(bool communications)` [688](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L688). Calls `CreateMicrophone`, `_capture.Reset`, `_mic.Start`, `Log.Error`, `Say`. Writes `_mic`, `_captureGeneration`, `_handsFreeCapture`, `_captureOpen`.
- `void UpdateAudioLoopback()` [711](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L711). Reconciles capture state and the opt-in output endpoint. Attaches a second PCM pipeline, resets it on endpoint change and posts failure notices. Calls `StopAudioLoopback`, `factory`, `PublishAudioChunk`, `Post`, `Log.Warn`. Checks `_audioLoopback is not null && (!enabled || _loopbackDeviceId != _settings.OutputDevi…`, `!enabled || _audioLoopback is not null || _deps.AudioLoopbackFactory is not { } fact…`. Writes `_audioLoopback`, `_loopbackDeviceId`.
- `void StopAudioLoopback()` [744](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L744). Calls `Dispose`, `Log.Error`. Writes `_audioLoopback`.
- `void StopCapture(bool flush)` [752](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L752). Calls `StopAudioLoopback`, `_mic.Stop`, `Log.Error`, `_capture.Flush`, `_capture.Reset`. Checks `!flush`, `_mic is null`. Writes `_captureOpen`.
- `IMicrophone CreateMicrophone()` [764](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L764). Calls `_deps.MicrophoneFactory`, `_capture.Process`, `Post`, `OnMicrophoneFaulted`. Checks `_captureOpen`, `_mic == mic`.
- `void OnMicrophoneFaulted(Exception? ex)` [778](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L778). Calls `Log.Error`, `StopAudioLoopback`, `DisposeMicrophone`, `GoQuiet`, `Say`. Checks `!wasCapturing`, `IsPractice`. Writes `_captureOpen`, `_settings.InputDeviceId`, `_pttActive`, `_activity`.
- `void DisposeMicrophone()` [805](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L805). Calls `Dispose`, `Log.Error`. Writes `_mic`.
- `void PublishAudioChunk(AudioCaptureSource source, byte[] chunk)` [813](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L813). Calls `Log.Error`.
- `void OnCaptureChunk(byte[] chunk, float rms)` [820](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L820). Publishes microphone PCM locally and routes it through practice, manual turn or hands-free VAD rules before the upload queue. Calls `PublishAudioChunk`, `Interlocked.Read`, `OnPracticeAudio`, `_input.Enqueue`, `InputItem.Chunk`. Checks `!_captureOpen`, `IsPractice`. Writes `var (send, ended)`.
- `void OnPracticeAudio(byte[] chunk, float rms, long generation)` [847](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L847). Keeps onset and silence handling isolated to one answer, and posts actor transitions without blocking the capture thread. Calls `_vad.Feed`, `_input.Enqueue`, `InputItem.Chunk`, `Interlocked.Increment`, `Post`. Checks `_practiceVoiceEnded`, `started`. Writes `var (audio, ended)`, `_practiceVoiceEnded`.
- `void EnsureConnection()` [876](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L876). Calls `_reconnect.Reset`, `StartConnect`. Checks `_connection is ConnectionState.Connected or ConnectionState.Connecting or Connection…`.
- `void StartConnect(bool resume)` [883](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L883). Calls `_deps.HasCredentials`, `OnConnectFailed`, `BuildSessionConfig`, `_deps.TransportFactory`, `Log.Info`. Checks `!_settings.SimulatedMode && !_deps.HasCredentials()`, `!resume || _contextStale`. Writes `_connection`, `_contextStale`, `_`.
- `LiveSessionConfig BuildSessionConfig(string? resumptionHandle)` [914](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L914). Selects persona or interviewer instructions and decides which tools, activity mode and handle the server receives. Calls `IsNullOrEmpty`, `interview.BuildInstruction`, `ToolCatalog.Build`, `_deps.Memory.BuildSessionContext`, `Persona.BuildSystemInstruction`. Checks `_deps.Interview is { } interview`.
- `void OnConnected(int id, ILiveTransport transport)` [931](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L931). Accepts only the current connection, starts upload and receive workers and dispatches pending input. Calls `AsTask`, `transport.DisposeAsync`, `_reconnect.Reset`, `CancellationTokenSource.CreateLinkedTokenSource`, `Task.Run`. Checks `id != _connectionId || _shutdown.IsCancellationRequested || _connection is not (Conn…`, `_pendingText is { } text`. Writes `_`, `_transport`, `_connection`, `_lastError`.
- `void OnConnectFailed(int id, LiveError error)` [960](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L960). Calls `Log.Warn`, `ScheduleReconnect`, `StopCapture`, `ClearInput`, `_userTurn.Clear`. Checks `id != _connectionId`, `_connection == ConnectionState.Reconnecting && !error.IsPermanent && _reconnect.CanR…`. Writes `_connection`, `_lastError`, `_pttActive`, `_pendingText`.
- `void ScheduleReconnect()` [988](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L988). Calls `_reconnect.NextDelay`, `Log.Info`, `Task.Run`, `ConfigureAwait`, `Task.Delay`. Checks `_connectionId == expected && _connection == ConnectionState.Reconnecting`. Writes `_connection`, `_`.
- `void OnConnectionLost(int id, LiveError? error)` [1002](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1002). Discards stale connections, resolves incomplete turns and selects retry or an actionable error. Calls `GoQuiet`, `Say`, `DetachTransport`, `Log.Info`, `ClearInput`. Checks `id != _connectionId || _transport is null`, `IsPractice && (_pttActive || _activity == ActivityState.Waiting || (_activity == Act…`. Writes `_activity`, `_connection`, `_lastError`, `_pttActive`.
- `void DetachTransport()` [1035](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1035). Calls `Cancel`, `Dispose`, `AsTask`, `transport.DisposeAsync`. Checks `transport is not null`. Writes `_transport`, `_connectionCts`, `_generating`, `_`.
- `Task CloseConnectionAsync(string reason)` [1046](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1046). Calls `DetachTransport`, `Log.Info`, `ConfigureAwait`, `WaitAsync`, `transport.CloseAsync`. Checks `transport is not null`. Writes `_pendingText`, `_connection`, `_goAwayPending`.
- `Task PumpInputAsync(int id, ILiveTransport transport, CancellationToken ct)` [1062](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1062). Calls `ConfigureAwait`, `_input.DequeueAsync`, `transport.SendAudioAsync`, `transport.SendActivityStartAsync`, `transport.SendActivityEndAsync`. Branches on `InputKind.Audio`, `InputKind.ActivityStart`.
- `Task ReadEventsAsync(int id, ILiveTransport transport, CancellationToken ct)` [1087](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1087). Calls `ConfigureAwait`, `transport.Events.ReadAllAsync`, `Post`, `OnLiveEvent`, `OnConnectionLost`. Checks `ev is ClosedEvent`.
- `Task SendSafeAsync(ILiveTransport transport, int id, Func<ILiveTransport, CancellationToken, ValueTask> send)` [1101](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1101). Calls `ConfigureAwait`, `send`, `Post`, `OnConnectionLost`.
- `void OnLiveEvent(int id, LiveEvent ev)` [1110](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1110). Calls `_deps.Playback.Write`, `EnsureSpeaker`, `_modelTurn.Append`, `_modelTurn.ToString`, `_userTurn.Append`. Checks `id != _connectionId`, `_suppressResponse || _awaitingInterruption`. Writes `_awaitingToolFollowUp`, `_generating`, `_turnDone`, `_waitingSinceTicks`.
- `void HandleToolCalls(int id, ToolCallEvent call)` [1170](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1170). Routes only available function names, validates arguments through local handlers, counts diagnostic use and sends results correlated by the server call IDs. Calls `_userTurn.ToString`, `_previousUtterances.ToList`, `responses.Add`, `HandleLookAtScreen`, `SearchKnowledge`. Checks `IsPractice && fc.Name != ToolCatalog.SearchKnowledge`, `fc.Name == ToolCatalog.LookAtScreen`. Writes `t_inToolCall`, `result`, `_activity`, `_waitingSinceTicks`.
- `object SearchKnowledge(System.Text.Json.JsonElement args)` [1211](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1211). Calls `args.TryGetProperty`, `q.GetString`, `query.Trim`, `index.Search`, `Log.Info`. Checks `_deps.Knowledge is not { } index`, `query.Trim().Length == 0`.
- `void OnTurnComplete()` [1232](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1232). Separates a tool-only completion from a final model response, commits final captions and closes the corresponding turn state. Calls `Log.Info`, `_modelTurn.Clear`, `_practiceTurns.Dequeue`, `_practiceTurns.Enqueue`, `MemoryText.ForPrompt`. Checks `_awaitingToolFollowUp && !_suppressResponse && _modelTurn.Length == 0 && _deps.Playb…`, `_turnHadScreen`. Writes `_awaitingToolFollowUp`, `_awaitingInterruption`, `_generating`, `_turnDone`.
- `void CloseTurnRecords(bool localOnly = false)` [1277](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1277). Writes eligible companion turns and applies local fallback extraction where allowed. Practice uses bounded in-memory completed prompts. Calls `_userTurn.Clear`, `_modelTurn.Clear`, `Trim`, `_userTurn.ToString`, `_modelTurn.ToString`. Checks `IsPractice`, `user.Length > 0`. Writes `_awaitingToolFollowUp`, `_memoryCallsThisTurn`.
- `void EnsureSpeaker()` [1307](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1307). Calls `_deps.Time.GetUtcNow`, `CreateSpeaker`, `_speaker.Start`, `DisposeSpeaker`, `AddSeconds`. Checks `_speaker is { IsRunning: true } || _deps.Time.GetUtcNow() < _speakerRetryAfter`. Writes `_speakerIdleSinceTicks`, `_speaker`, `_speakerRetryAfter`.
- `ISpeaker CreateSpeaker()` [1325](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1325). Calls `_deps.SpeakerFactory`, `Post`, `Log.Error`, `DisposeSpeaker`, `AddSeconds`. Checks `_speaker != speaker`. Writes `_speakerRetryAfter`.
- `void DisposeSpeaker()` [1338](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1338). Calls `Dispose`, `Log.Error`. Writes `_speaker`.
- `void EnsureTicker()` [1348](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1348). Calls `Task.Run`, `ConfigureAwait`, `Task.Delay`, `Post`, `tcs.TrySetResult`. Checks `_tickerRunning`, `!await tcs.Task.ConfigureAwait(false)`. Writes `_tickerRunning`, `_`.
- `bool OnTick()` [1369](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1369). Maintains no-speech, response, playback and connection timers while the actor has something to supervise. Calls `Volatile.Read`, `Elapsed`, `TimeSpan.FromSeconds`, `OnPushToTalkUp`, `Math.Max`. Checks `IsPractice && _pttActive && Volatile.Read(ref _turnChunks) == 0 && Elapsed(_practice…`, `_activity == ActivityState.Speaking && playback.IsEmpty && (_turnDone || (!IsPractic…`. Writes `_activity`, `_suppressResponse`, `_waitingSinceTicks`, `_speakerIdleSinceTicks`.
- `Task CloseThenAsync(string reason, bool resume)` [1424](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1424). Calls `CloseConnectionAsync`, `StartConnect`, `closing.ConfigureAwait`. Checks `resume && handle is not null`. Writes `_resumptionHandle`.
- `void ClearInput()` [1441](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1441). Drops unsent input. A capture that keeps running re-binds to the new generation; racing chunks are rejected. Calls `_input.Clear`, `Interlocked.Exchange`.
- `TimeSpan Elapsed(long from, long to)` [1448](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1448). Calls `_deps.Time.GetElapsedTime`. Expression `_deps.Time.GetElapsedTime(from, to)`.
- `void Touch()` [1450](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1450). Calls `_deps.Time.GetUtcNow`. Writes `_lastInteraction`. Expression `_lastInteraction = _deps.Time.GetUtcNow()`.
- `void Say(string message)` [1452](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1452). Calls `Log.Info`.
- `void PersistToggle(Action<AppSettings> apply)` [1458](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1458). Calls `apply`, `_deps.Settings`.
- `PetStatus BuildStatus()` [1464](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1464). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `void PublishIfChanged()` [1469](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1469). Calls `BuildStatus`, `Volatile.Write`. Checks `next == _status`.
- `ValueTask DisposeAsync()` [1477](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1477). Calls `ShutdownAsync`. Writes `_disposal`.
- `Task ShutdownAsync()` [1482](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1482). Completes a single cleanup path for the actor, current transport, input and audio devices, including bounded waits. Calls `Post`, `StopLiveFrames`, `StopCapture`, `ClearInput`, `ConfigureAwait`. Checks `_memoryChanged is not null`. Writes `_pttActive`.

**ConversationDependencies state and signals**

`Func<AppSettings> Settings` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L15), `MemoryService Memory` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L16), `Func<AppSettings, ILiveTransport> TransportFactory` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L18), `Func<bool> HasCredentials` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L19), `Func<IMicrophone> MicrophoneFactory` [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L20), `Func<IAudioLoopback>? AudioLoopbackFactory` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L21), `Func<ISpeaker> SpeakerFactory` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L22).

`PlaybackBuffer Playback` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L23), `TimeProvider Time = TimeProvider.System` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L24), `IScreenSource? Screen` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L26), `KnowledgeIndex? Knowledge` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L28), `MockInterview? Interview` [29](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L29).

**ConversationController state and signals**

`int MinimumTurnChunks (MinimumTurnChunks = 5)` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L39), `TimeSpan TickInterval (TickInterval = TimeSpan.FromMilliseconds(100))` [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L40), `TimeSpan SpeakerIdleStop (SpeakerIdleStop = TimeSpan.FromSeconds(3))` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L41), `ConversationDependencies _deps` [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L43), `Channel<Func<Task>> _commands` [44](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L44), `CancellationTokenSource _shutdown (_shutdown = new())` [45](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L45), `Task _loop` [46](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L46).

`object _disposeGate (_disposeGate = new())` [47](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L47), `Task? _disposal` [48](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L48), `InputQueue _input (_input = new(maxAudioChunks: 150))` [49](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L49), `CapturePipeline _capture` [50](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L50), `EnergyVad _vad` [51](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L51), `Queue<(string Answer, string Reply)> _practiceTurns (_practiceTurns = new())` [52](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L52), `Action<MemoryChange>? _memoryChanged` [53](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L53).

`bool IsPractice` [54](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L54), `bool _practiceVoiceEnded` [55](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L55), `long _practiceListenStarted` [56](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L56), `ReconnectPolicy _reconnect (_reconnect = new())` [57](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L57), `PetStatus _status` [60](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L60), `AppSettings _settings` [61](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L61), `ConnectionState _connection (_connection = ConnectionState.Disconnected)` [62](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L62).

`ActivityState _activity (_activity = ActivityState.Idle)` [63](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L63), `LiveError? _lastError` [64](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L64), `ILiveTransport? _transport` [65](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L65), `CancellationTokenSource? _connectionCts` [66](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L66), `int _connectionId` [67](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L67), `IMicrophone? _mic` [68](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L68), `IAudioLoopback? _audioLoopback` [69](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L69).

`string? _loopbackDeviceId` [70](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L70), `ISpeaker? _speaker` [71](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L71), `DateTimeOffset _speakerRetryAfter` [72](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L72), `bool _micMuted, _speakerMuted, _handsFree, _hidden, _locked` [73](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L73), `bool _pttActive` [74](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L74), `bool _suppressResponse` [75](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L75), `bool _awaitingInterruption` [76](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L76).

`bool _generating, _turnDone (_turnDone = true)` [77](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L77), `bool _goAwayPending, _contextStale` [78](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L78), `bool _awaitingToolFollowUp` [79](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L79), `bool t_inToolCall` [80](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L80), `string? _resumptionHandle` [81](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L81), `string? _pendingText` [82](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L82), `long _lastActivityTicks, _waitingSinceTicks, _speakerIdleSinceTicks` [83](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L83).

`DateTimeOffset _lastInteraction` [84](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L84), `StringBuilder _userTurn (_userTurn = new())` [85](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L85), `StringBuilder _modelTurn (_modelTurn = new())` [86](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L86), `List<string> _previousUtterances (_previousUtterances = new())` [87](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L87), `int _memoryCallsThisTurn` [88](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L88), `bool _tickerRunning` [89](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L89), `ScreenFrame? _attachedFrame` [90](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L90).

`ScreenFrame? _pendingTextFrame` [91](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L91), `int _pendingScreenTools` [92](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L92), `bool _turnHadScreen` [93](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L93), `CancellationTokenSource? _liveFrameLoop` [94](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L94), `FrameChangeDetector _frameChanges (_frameChanges = new())` [95](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L95), `bool _captureOpen` [98](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L98), `bool _handsFreeCapture` [99](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L99).

`long _captureGeneration` [100](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L100), `int _turnChunks` [101](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L101), `double _echoFactor (_echoFactor = 4.0)` [102](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L102), `event Action<PetStatus>? StatusChanged` [131](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L131), `event Action<Caption>? CaptionReceived` [132](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L132), `event Action<AudioCaptureSource, ReadOnlyMemory<byte>>? AudioChunkAvailable` [138](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L138), `event Action<string>? Notice` [139](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L139).

`PetStatus Status` [141](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L141), `float InputLevel` [142](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L142), `PlaybackBuffer Playback` [143](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L143), `long DroppedInputChunks` [144](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L144), `bool _liveShareProblemShown` [406](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L406), `bool IsQuiet` [1436](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1436), `long NowTicks` [1447](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/ConversationController.cs#L1447).


#### Buddy.Core/Conversation/MockInterview.cs

Practice formats, time and length constants, control prompts and session instruction builder. Keeps practice wording and constrained context separate from companion memory. [MockInterview.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/MockInterview.cs).

- **`enum InterviewFormat`** [6](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/MockInterview.cs#L6). Values `Mixed`, `Technical`, `Behavioral`.
- **`record MockInterview(string Role, InterviewFormat Format, string JobDescription)`** [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/MockInterview.cs#L8). Carries the values in its declaration.
- `string BuildInstruction(IEnumerable<(string Answer, string Reply)> recentTurns)` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/MockInterview.cs#L16). Calls `JsonSerializer.Serialize`, `MemoryText.ForPrompt`, `SecretDetector.Redact`, `Format.ToString`, `recentTurns.Select`.

**MockInterview state and signals**

`int RoleLimit (RoleLimit = 100)` [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/MockInterview.cs#L10), `int JobDescriptionLimit (JobDescriptionLimit = 3000)` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/MockInterview.cs#L11), `int SilenceMilliseconds (SilenceMilliseconds = 5000)` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/MockInterview.cs#L12), `string OpenPrompt (OpenPrompt = "[BuddyBot: start mock interview]")` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/MockInterview.cs#L13), `string DebriefPrompt (DebriefPrompt = "[BuddyBot: finish mock interview and debrief]")` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/MockInterview.cs#L14).


#### Buddy.Core/Conversation/Persona.cs

Builds companion system instructions from settings and validated stored context. Translates profile style and language preferences into prompt controls. [Persona.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/Persona.cs).

- **`class Persona`** [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/Persona.cs#L7). Builds the session system instruction: behavior rules first, then clearly delimited memory DATA.
- `string BuildSystemInstruction(AppSettings settings, IReadOnlyDictionary<string, ProfileEntry> profile, string memoryContext)` [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/Persona.cs#L9). Calls `profile.TryGetValue`, `MemoryText.ForPrompt`.

#### Buddy.Core/Conversation/PetStatus.cs

Presents connection and activity as immutable snapshots and derives animation or description text. The UI reads these snapshots instead of reading mutable actor internals. [PetStatus.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/PetStatus.cs).

- **`enum MicState`** [5](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/PetStatus.cs#L5). Values `Off`, `Capturing`.
- **`enum ConnectionState`** [6](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/PetStatus.cs#L6). Values `Disconnected`, `Connecting`, `Connected`, `Reconnecting`, `Error`.
- **`enum ActivityState`** [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/PetStatus.cs#L7). Values `Idle`, `Listening`, `Waiting`, `Speaking`.
- **`enum PetAnimation`** [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/PetStatus.cs#L8). Values `Idle`, `Listening`, `Waiting`, `Speaking`, `Sleeping`, `Muted`, `Offline`.
- **`record PetStatus( MicState Mic, bool MicMuted, bool SpeakerMuted, ConnectionState Connection, ActivityState Activity, LiveError? LastError, bool HandsFree…`** [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/PetStatus.cs#L14). Snapshot of independent state dimensions. Microphone, speaker, connection and activity are kept separate so combinations such as "speaking while the microphone is muted and the connection is reconnecting" are representable. Carries the values in its declaration.
- `PetStatus Initial(bool micMuted, bool speakerMuted, bool handsFree, bool simulated)` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/PetStatus.cs#L30). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- **`class PetStateDeriver`** [34](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/PetStatus.cs#L34).
- `PetAnimation Derive(PetStatus s, DateTimeOffset now)` [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/PetStatus.cs#L37). Picks the single animation to show; badges (mic/speaker muted, offline) are shown separately. Checks `s.Connection is ConnectionState.Connecting or ConnectionState.Reconnecting`, `s.Connection == ConnectionState.Error`.
- `string Describe(PetStatus s)` [53](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/PetStatus.cs#L53). Calls `parts.Add`, `Join`. Checks `s.MicMuted`, `s.SpeakerMuted`.
- **`record Caption(string Role, string Text, bool Final)`** [78](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/PetStatus.cs#L78). Carries the values in its declaration.

**PetStatus state and signals**

`TimeSpan SleepAfter (SleepAfter = TimeSpan.FromMinutes(5))` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Conversation/PetStatus.cs#L28).


#### Buddy.Core/Desktop/BuddyRig.cs

Defines shared robot sprite dimensions, visor and eye geometry and speaking pose metadata. Runtime animation and generated art use the same positioning model. [BuddyRig.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs).

- **`record EyePose(double Bob, double Scale, double Open, double LookX, double LookY, bool Happy = false)`** [4](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L4). Body/eye pose for one sprite frame, in sprite pixels (frames are BuddyRig.FrameSize square). Carries the values in its declaration.
- **`class BuddyRig`** [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L10). Single source of truth for Buddy's geometry, shared by the sprite generator (tools/Buddy.AssetGen) and the live eye overlay in the app, so the glowing eyes sit exactly on the dark visor in every frame.
- `EyePose Idle(int i)` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L24). Calls `Math.Sin`. Expression `new(Math.Sin(i / 6.0 * 2 * Math.PI) * 4, 1, 1, 0, 0)`.
- `double IdleSquash(int i)` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L25). Calls `Math.Sin`. Expression `Math.Sin(i / 6.0 * 2 * Math.PI) * 0.025`.
- `EyePose Listen(int i)` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L26). Expression `new(-3, 1.15, 1, 0, 0)`.
- `EyePose Wait(int i)` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L27). Calls `Math.Sin`. Expression `new(Math.Sin(i / 6.0 * 2 * Math.PI) * 2, 1, 1, 4, -5)`.
- `EyePose Speak(int mouth)` [29](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L29). Speaking: smiling arc eyes over an open mouth. Expression `new(-mouth * 0.8, 1, 1, 0, 0, Happy: true)`.
- `double SpeakSquash(int mouth)` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L30). Expression `-mouth * 0.01`.
- `EyePose Muted(int i)` [31](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L31). Expression `new(i * 1.5, 1, 0.55, 0, 0)`.
- `double EyeCenterY(EyePose p)` [33](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L33). Expression `BaseCenterY + p.Bob + EyeOffsetY`.

**BuddyRig state and signals**

`int FrameSize (FrameSize = 192)` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L12), `double CenterX, BaseCenterY (CenterX = 96, BaseCenterY = 112)` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L13), `double BodyRx, BodyRy (BodyRx = 61, BodyRy = 53)` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L15), `double EyeOffsetX, EyeOffsetY (EyeOffsetX = 23, EyeOffsetY = 1)` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L16), `double EyeRx, EyeRy, ArcHalfWidth (EyeRx = 7.5, EyeRy = 10, ArcHalfWidth = 10)` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L18), `double MaxLook (MaxLook = 5)` [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L20), `int IdleFrames, ListenFrames, WaitFrames, SpeakFrames, MutedFrames` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/BuddyRig.cs#L22).


#### Buddy.Core/Desktop/Placement.cs

Pure monitor and rectangle arithmetic with DPI, visibility, clamp and relative restoration. Portable computations can be tested independently from native monitor enumeration. [Placement.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs).

- **`record PixelRect(int Left, int Top, int Width, int Height)`** [5](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L5). Carries the values in its declaration.
- `bool Contains(int x, int y)` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L11). Expression `x >= Left && x < Right && y >= Top && y < Bottom`.
- `int IntersectionArea(PixelRect o)` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L13). Calls `Math.Min`, `Math.Max`.
- **`record MonitorDesc(string Id, PixelRect Bounds, PixelRect WorkArea, bool IsPrimary, double Scale)`** [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L22). A display in physical pixels (virtual-screen coordinates may be negative). Scale = DPI / 96. Carries the values in its declaration.
- **`class Placement`** [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L28). Pure placement math for the pet window: default position near the right edge, saved-position restore, clamping into the work area, and recovery when the saved monitor is gone.
- `PixelRect Resolve(IReadOnlyList<MonitorDesc> monitors, PetPlacementSetting? saved, double widthDip, double heightDip)` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L32). Calls `FindSavedMonitor`, `Primary`, `SizeOn`, `Math.Max`, `Math.Round`. Checks `monitors.Count == 0`, `saved is null || FindSavedMonitor(monitors, saved) is null`.
- `PetPlacementSetting Capture(IReadOnlyList<MonitorDesc> monitors, PixelRect window)` [53](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L53). Converts the current window rectangle into a monitor-relative, resolution-independent placement. Calls `MonitorFor`, `Primary`, `Math.Max`, `Math.Clamp`. Writes `MonitorId`, `MonitorLeft`, `MonitorTop`, `MonitorWidth`.
- `bool IsMostlyVisible(IReadOnlyList<MonitorDesc> monitors, PixelRect window)` [72](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L72). True when at least half of the window lies within some monitor's work area. Calls `monitors.Sum`, `m.WorkArea.IntersectionArea`. Checks `area == 0`.
- `PixelRect Clamp(PixelRect rect, PixelRect work)` [80](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L80). Calls `Math.Clamp`, `Math.Max`. Writes `Left`, `Top`.
- `MonitorDesc? MonitorFor(IReadOnlyList<MonitorDesc> monitors, PixelRect window)` [87](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L87). Calls `monitors.FirstOrDefault`, `m.Bounds.Contains`, `FirstOrDefault`, `monitors.OrderByDescending`, `m.Bounds.IntersectionArea`.
- `MonitorDesc? FindSavedMonitor(IReadOnlyList<MonitorDesc> monitors, PetPlacementSetting? saved)` [91](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L91). Calls `monitors.FirstOrDefault`, `SameBounds`. Checks `saved?.MonitorId is null`.
- `bool SameBounds(MonitorDesc m, PetPlacementSetting s)` [100](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L100). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `MonitorDesc Primary(IReadOnlyList<MonitorDesc> monitors)` [103](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L103). Calls `monitors.FirstOrDefault`. Expression `monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0]`.
- `(int W, int H) SizeOn(MonitorDesc m, double widthDip, double heightDip)` [105](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L105). Calls `Math.Round`. Expression `((int)Math.Round(widthDip * m.Scale), (int)Math.Round(heightDip * m.Scale))`.

**PixelRect state and signals**

`int Right` [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L7), `int Bottom` [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L8), `int CenterX` [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L9), `int CenterY` [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L10).

**Placement state and signals**

`int MarginDip (MarginDip = 12)` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Desktop/Placement.cs#L30).


#### Buddy.Core/Gemini/GeminiLiveTransport.cs

Owns one ClientWebSocket and its setup, close, receive, serialized send and error handling. Translates the remote socket boundary into the ILiveTransport contract. [GeminiLiveTransport.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs).

- **`class GeminiLiveTransport`** [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L11). One Gemini Live WebSocket connection. Sends are serialized; the receive loop turns server frames into events. The API key is only placed in the connection URI and is never logged. Interfaces or base types `ILiveTransport`.
- `GeminiLiveTransport(Func<string?> apiKey, TimeSpan? connectTimeout = null)` [31](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L31). Calls `TimeSpan.FromSeconds`. Writes `_apiKey`, `_connectTimeout`.
- `Task ConnectAsync(LiveSessionConfig config, CancellationToken ct)` [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L40). Creates the socket, sends the setup envelope, starts receiving and waits for setup acknowledgement with a timeout. Calls `_apiKey`, `IsNullOrWhiteSpace`, `CancellationTokenSource.CreateLinkedTokenSource`, `timeout.CancelAfter`, `TimeSpan.FromSeconds`. Checks `string.IsNullOrWhiteSpace(key)`. Writes `socket.Options.KeepAliveInterval`, `socket.Options.CollectHttpResponseDetails`, `_socket`, `_receiveLoop`.
- `ValueTask SendAudioAsync(ReadOnlyMemory<byte> pcm16k, CancellationToken ct)` [85](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L85). Calls `SendRawAsync`, `LiveMessageWriter.Audio`. Expression `SendRawAsync(LiveMessageWriter.Audio(pcm16k), ct)`.
- `ValueTask SendActivityStartAsync(CancellationToken ct)` [86](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L86). Calls `SendRawAsync`, `LiveMessageWriter.ActivityStart`. Expression `SendRawAsync(LiveMessageWriter.ActivityStart(), ct)`.
- `ValueTask SendActivityEndAsync(CancellationToken ct)` [87](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L87). Calls `SendRawAsync`, `LiveMessageWriter.ActivityEnd`. Expression `SendRawAsync(LiveMessageWriter.ActivityEnd(), ct)`.
- `ValueTask SendAudioStreamEndAsync(CancellationToken ct)` [88](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L88). Calls `SendRawAsync`, `LiveMessageWriter.AudioStreamEnd`. Expression `SendRawAsync(LiveMessageWriter.AudioStreamEnd(), ct)`.
- `ValueTask SendTextAsync(string text, CancellationToken ct)` [89](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L89). Calls `SendRawAsync`, `LiveMessageWriter.Text`. Expression `SendRawAsync(LiveMessageWriter.Text(text), ct)`.
- `ValueTask SendVideoFrameAsync(ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct)` [90](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L90). Calls `SendRawAsync`, `LiveMessageWriter.Video`. Expression `SendRawAsync(LiveMessageWriter.Video(image, mimeType), ct)`.
- `ValueTask SendTextWithImageAsync(string text, ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct)` [92](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L92). Calls `SendRawAsync`, `LiveMessageWriter.TextWithImage`. Expression `SendRawAsync(LiveMessageWriter.TextWithImage(text, image, mimeType), ct)`.
- `ValueTask SendRawJsonAsync(byte[] json, CancellationToken ct)` [95](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L95). Sends an already-serialized client message (protocol probes in tools/Buddy.LiveCheck). Calls `SendRawAsync`. Expression `SendRawAsync(json, ct)`.
- `ValueTask SendToolResponseAsync(IReadOnlyList<FunctionResponse> responses, CancellationToken ct)` [96](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L96). Calls `SendRawAsync`, `LiveMessageWriter.ToolResponse`. Expression `SendRawAsync(LiveMessageWriter.ToolResponse(responses), ct)`.
- `ValueTask SendRawAsync(byte[] payload, CancellationToken ct)` [98](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L98). Calls `ConfigureAwait`, `_sendLock.WaitAsync`, `socket.SendAsync`, `Sanitizer.Clean`, `_sendLock.Release`. Checks `socket is null || socket.State != WebSocketState.Open`.
- `Task ReceiveLoopAsync()` [118](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L118). Calls `message.SetLength`, `ConfigureAwait`, `socket.ReceiveAsync`, `buffer.AsMemory`, `message.Write`. Checks `result.MessageType == WebSocketMessageType.Close`, `message.Length > MaxMessageBytes`. Writes `result`, `error`.
- `Task CloseAsync()` [173](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L173). Calls `Interlocked.Exchange`, `TimeSpan.FromSeconds`, `ConfigureAwait`, `socket.CloseOutputAsync`, `_lifetime.Cancel`. Checks `Interlocked.Exchange(ref _closed, 1) == 1`, `socket is { State: WebSocketState.Open or WebSocketState.CloseReceived }`.
- `ValueTask DisposeAsync()` [192](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L192). Calls `ConfigureAwait`, `CloseAsync`, `Dispose`, `_lifetime.Dispose`, `_sendLock.Dispose`.

**GeminiLiveTransport state and signals**

`string Endpoint` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L13), `int MaxMessageBytes (MaxMessageBytes = 8 * 1024 * 1024)` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L14), `Func<string?> _apiKey` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L16), `TimeSpan _connectTimeout` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L17), `Channel<LiveEvent> _events` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L18), `SemaphoreSlim _sendLock (_sendLock = new(1, 1))` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L24), `CancellationTokenSource _lifetime (_lifetime = new())` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L25).

`TaskCompletionSource _setup (_setup = new(TaskCreationOptions.RunContinuationsAsynchronously))` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L26), `ClientWebSocket? _socket` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L27), `Task? _receiveLoop` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L28), `int _closed` [29](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L29), `bool IsSimulated` [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L37), `ChannelReader<LiveEvent> Events` [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/GeminiLiveTransport.cs#L38).


#### Buddy.Core/Gemini/LiveContracts.cs

Defines session configuration, event and function records, transport interface, error categories and exponential reconnect policy. Keeps the live protocol and controller loosely bound. [LiveContracts.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs).

- **`enum LiveErrorKind`** [6](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L6). Values `InvalidCredentials`, `ModelUnavailable`, `Quota`, `Network`, `Timeout`, `Protocol`, `Server`, `MissingKey`.
- **`record LiveError(LiveErrorKind Kind, string Message)`** [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L8). Carries the values in its declaration.
- **`class LiveException(LiveError error)`** [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L26). Interfaces or base types `Exception(error.Message)`.
- **`record FunctionCall(string Id, string Name, JsonElement Args)`** [31](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L31). Carries the values in its declaration.
- **`record FunctionResponse(string Id, string Name, object Response, byte[]? Image = null, string? ImageMime = null)`** [33](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L33). A tool result; Image is attached as an inline part (verified to reach gemini-3.8-live). Carries the values in its declaration.
- **`record UsageInfo(int PromptTokens, int ResponseTokens, int TotalTokens, int ToolUsePromptTokens, int ThoughtsTokens)`** [35](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L35). Carries the values in its declaration.
- **`record LiveEvent`** [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L37). Carries the values in its declaration.
- **`record SetupCompleteEvent`** [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L38). Interfaces or base types `LiveEvent`.
- **`record AudioEvent(byte[] Pcm24k)`** [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L39). Interfaces or base types `LiveEvent`.
- **`record InputTranscriptEvent(string Text)`** [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L40). Interfaces or base types `LiveEvent`.
- **`record OutputTranscriptEvent(string Text)`** [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L41). Interfaces or base types `LiveEvent`.
- **`record ToolCallEvent(IReadOnlyList<FunctionCall> Calls)`** [42](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L42). Interfaces or base types `LiveEvent`.
- **`record ToolCallCancellationEvent(IReadOnlyList<string> Ids)`** [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L43). Interfaces or base types `LiveEvent`.
- **`record InterruptedEvent`** [44](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L44). Interfaces or base types `LiveEvent`.
- **`record GenerationCompleteEvent`** [45](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L45). Interfaces or base types `LiveEvent`.
- **`record TurnCompleteEvent`** [46](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L46). Interfaces or base types `LiveEvent`.
- **`record GoAwayEvent(TimeSpan TimeLeft)`** [47](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L47). Interfaces or base types `LiveEvent`.
- **`record ResumptionUpdateEvent(string? Handle, bool Resumable)`** [48](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L48). Interfaces or base types `LiveEvent`.
- **`record UsageEvent(UsageInfo Usage)`** [49](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L49). Interfaces or base types `LiveEvent`.
- **`record ClosedEvent(LiveError? Error)`** [51](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L51). Terminal event: the connection ended. Error is null for a clean close. Interfaces or base types `LiveEvent`.
- **`record LiveSessionConfig( string Model, string SystemInstruction, string Voice, bool ManualActivity, string ToolsJson, string? ResumptionHandle, bool Turn…`** [53](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L53). Carries the values in its declaration.
- **`interface ILiveTransport`** [63](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L63). One live connection. Create a new instance per connection; connections are not assumed to last. Interfaces or base types `IAsyncDisposable`.
- `Task ConnectAsync(LiveSessionConfig config, CancellationToken ct)` [68](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L68). Connects and sends setup. Completes when the server acknowledges setup; throws LiveException.
- `ValueTask SendAudioAsync(ReadOnlyMemory<byte> pcm16k, CancellationToken ct)` [69](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L69). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `ValueTask SendActivityStartAsync(CancellationToken ct)` [70](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L70). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `ValueTask SendActivityEndAsync(CancellationToken ct)` [71](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L71). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `ValueTask SendAudioStreamEndAsync(CancellationToken ct)` [72](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L72). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `ValueTask SendTextAsync(string text, CancellationToken ct)` [73](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L73). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `ValueTask SendVideoFrameAsync(ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct)` [75](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L75). One screen frame (JPEG/PNG), used inside a voice activity. The Live API accepts at most one frame per second.
- `ValueTask SendTextWithImageAsync(string text, ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct)` [77](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L77). A typed message with a screenshot in the same user turn (frames sent loosely before typed text are ignored).
- `ValueTask SendToolResponseAsync(IReadOnlyList<FunctionResponse> responses, CancellationToken ct)` [78](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L78). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Task CloseAsync()` [79](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L79). Closes session resources cooperatively.
- **`class ReconnectPolicy(int maxAttempts = 5, double baseSeconds = 0.5, double maxSeconds = 20)`** [83](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L83). Exponential backoff for unplanned disconnects during an active conversation.
- `TimeSpan NextDelay()` [88](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L88). Calls `Math.Min`, `Math.Pow`, `TimeSpan.FromSeconds`.
- `void Reset()` [95](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L95). Writes `Attempts`. Expression `Attempts = 0`.

**LiveError state and signals**

`bool IsPermanent` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L11), `string UserMessage` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L13).

**LiveException state and signals**

`LiveError Error = error` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L28).

**ILiveTransport state and signals**

`bool IsSimulated` [65](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L65), `ChannelReader<LiveEvent> Events` [66](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L66).

**ReconnectPolicy state and signals**

`int Attempts` [85](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L85), `bool CanRetry` [86](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveContracts.cs#L86).


#### Buddy.Core/Gemini/LiveProtocol.cs

Constructs client messages with a JSON writer and parses provider messages into typed events. Centralizes exact keys, media types, event ordering and setup fields. [LiveProtocol.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs).

- **`class LiveMessageWriter`** [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L12). Builds client messages for the Gemini Live WebSocket API (BidiGenerateContent, v1beta). Reference: https://ai.google.dev/api/live.
- `byte[] Setup(LiveSessionConfig config)` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L14). Calls `Write`, `w.WriteStartObject`, `w.WriteString`, `config.Model.StartsWith`, `w.WriteStartArray`. Checks `!string.IsNullOrEmpty(config.ToolsJson)`, `!config.ManualActivity`.
- `byte[] Audio(ReadOnlyMemory<byte> pcm16k)` [82](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L82). Calls `Write`, `w.WriteStartObject`, `w.WriteBase64String`, `w.WriteString`, `w.WriteEndObject`.
- `byte[] Video(ReadOnlyMemory<byte> image, string mimeType)` [92](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L92). Calls `Write`, `w.WriteStartObject`, `w.WriteBase64String`, `w.WriteString`, `w.WriteEndObject`.
- `byte[] TextWithImage(string text, ReadOnlyMemory<byte> image, string mimeType)` [102](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L102). Calls `Write`, `w.WriteStartObject`, `w.WriteStartArray`, `w.WriteString`, `w.WriteBase64String`.
- `byte[] ActivityStart()` [125](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L125). Calls `RealtimeMarker`. Expression `RealtimeMarker("activityStart")`.
- `byte[] ActivityEnd()` [126](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L126). Calls `RealtimeMarker`. Expression `RealtimeMarker("activityEnd")`.
- `byte[] AudioStreamEnd()` [128](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L128). Calls `Write`, `w.WriteStartObject`, `w.WriteBoolean`, `w.WriteEndObject`. Expression `Write(w => { w.WriteStartObject("realtimeInput"); w.WriteBoolean("audioStreamEnd", true); w.WriteEndObject(); })`.
- `byte[] Text(string text)` [135](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L135). Calls `Write`, `w.WriteStartObject`, `w.WriteString`, `w.WriteEndObject`. Expression `Write(w => { w.WriteStartObject("realtimeInput"); w.WriteString("text", text); w.WriteEndObject(); })`.
- `byte[] ToolResponse(IReadOnlyList<FunctionResponse> responses)` [142](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L142). Calls `Write`, `w.WriteStartObject`, `w.WriteStartArray`, `w.WriteString`, `w.WritePropertyName`. Checks `r.Image is { Length: > 0 } image`.
- `byte[] RealtimeMarker(string name)` [170](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L170). Calls `Write`, `w.WriteStartObject`, `w.WriteEndObject`. Expression `Write(w => { w.WriteStartObject("realtimeInput"); w.WriteStartObject(name); w.WriteEndObject(); w.WriteEndObject(); })`.
- `byte[] Write(Action<Utf8JsonWriter> body)` [178](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L178). Calls `w.WriteStartObject`, `body`, `w.WriteEndObject`, `buffer.WrittenSpan.ToArray`.
- **`class LiveMessageParser`** [192](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L192). Parses BidiGenerateContentServerMessage JSON into LiveEvents. Unknown fields are ignored.
- `List<LiveEvent> Parse(ReadOnlySpan<byte> json)` [194](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L194). Calls `JsonDocument.Parse`, `json.ToArray`, `root.TryGetProperty`, `events.Add`, `sc.TryGetProperty`. Checks `root.ValueKind != JsonValueKind.Object`, `root.TryGetProperty("setupComplete", out _)`.
- `string? Text(JsonElement parent, string name)` [267](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L267). Calls `parent.TryGetProperty`, `el.TryGetProperty`, `t.GetString`.
- `int Int(JsonElement el, string name)` [272](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L272). Calls `el.TryGetProperty`, `v.TryGetInt32`. Expression `el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0`.
- `TimeSpan ParseDuration(string? value)` [276](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L276). Parses protobuf JSON durations such as "9.5s". Calls `IsNullOrEmpty`, `value.EndsWith`, `TryParse`, `TimeSpan.FromSeconds`. Checks `string.IsNullOrEmpty(value)`.
- **`class LiveErrors`** [284](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L284).
- `LiveError FromText(string text, LiveErrorKind fallback = LiveErrorKind.Server)` [286](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L286). Calls `text.ToLowerInvariant`, `t.Contains`. Checks `t.Contains("api key") || t.Contains("api_key") || t.Contains("unauthenticated") || t…`, `t.Contains("quota") || t.Contains("resource_exhausted") || t.Contains("rate limit")…`.
- `LiveError FromClose(WebSocketCloseStatus? status, string? description)` [300](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L300). Calls `FromText`. Checks `desc.Length > 0`, `mapped.Kind != LiveErrorKind.Server`.
- `LiveError FromHttpStatus(int status, string message)` [317](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/LiveProtocol.cs#L317). Branches on `400 or 401 or 403`, `404`.

#### Buddy.Core/Gemini/SimulatedLiveTransport.cs

Supplies scripted transcripts, synthetic audio and tool interactions locally. Both practice and companion behavior can use it through the same transport interface. [SimulatedLiveTransport.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs).

- **`class SimulatedLiveTransport(bool interview = false)`** [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L14). Offline stand-in for Gemini Live, for development and demos without an API key. It is NOT a model: it uses the same local rules as LocalMemoryCommands to emit memory tool calls, then speaks a synthetic tone. Every caption it produces starts with "(simulated)". Interfaces or base types `ILiveTransport`.
- `Task ConnectAsync(LiveSessionConfig config, CancellationToken ct)` [29](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L29). Calls `ConfigureAwait`, `Task.Delay`, `_events.Writer.TryWrite`.
- `ValueTask SendAudioAsync(ReadOnlyMemory<byte> pcm16k, CancellationToken ct)` [36](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L36). Returns `ValueTask.CompletedTask`.
- `ValueTask SendActivityStartAsync(CancellationToken ct)` [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L43). Writes `_audioBytes`. Returns `ValueTask.CompletedTask`.
- `ValueTask SendActivityEndAsync(CancellationToken ct)` [49](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L49). Calls `RespondAsync`. Writes `_`.
- `ValueTask SendAudioStreamEndAsync(CancellationToken ct)` [56](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L56). Calls `SendActivityEndAsync`. Expression `SendActivityEndAsync(ct)`.
- `ValueTask SendVideoFrameAsync(ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct)` [60](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L60). Returns `ValueTask.CompletedTask`.
- `ValueTask SendTextWithImageAsync(string text, ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct)` [66](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L66). Calls `RespondAsync`. Writes `_`.
- `ValueTask SendTextAsync(string text, CancellationToken ct)` [73](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L73). Calls `RespondAsync`. Writes `_`.
- `ValueTask SendToolResponseAsync(IReadOnlyList<FunctionResponse> responses, CancellationToken ct)` [79](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L79). Calls `TrySetResult`, `JsonSerializer.SerializeToElement`, `r.Response.GetType`. Checks `r.Id == _pendingToolId`.
- `Task RespondAsync(string? text, double audioSeconds)` [86](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L86). Calls `Interlocked.Exchange`, `CancellationTokenSource.CreateLinkedTokenSource`, `previous.Cancel`, `_events.Writer.TryWrite`, `ConfigureAwait`. Checks `previous is not null && !previous.IsCancellationRequested`, `interview`. Writes `reply`.
- `Task<string> ReplyToTextAsync(string text)` [132](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L132). Calls `LocalMemoryCommands.Parse`, `Status`, `CallAsync`, `recall.TryGetProperty`, `data.TryGetProperty`. Checks `recall.TryGetProperty("data", out var data) && data.TryGetProperty("profile", out va…`, `name is not null && pref is not null && !string.Equals(name, pref, StringComparison.…`.
- `Task<JsonElement> CallAsync(string name, object args)` [181](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L181). Calls `_events.Writer.TryWrite`, `JsonSerializer.SerializeToElement`, `ConfigureAwait`, `_pendingTool.Task.WaitAsync`, `TimeSpan.FromSeconds`. Writes `_pendingToolId`, `_pendingTool`.
- `string? Status(JsonElement response)` [190](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L190). Calls `response.TryGetProperty`, `s.GetString`. Expression `response.ValueKind == JsonValueKind.Object && response.TryGetProperty("status", out var s) ? s.GetString() : null`.
- `byte[] Tone(int letters)` [194](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L194). A short, soft 24 kHz tone burst per word so playback and the mouth animation can be exercised. Calls `Math.Clamp`, `Math.Sin`, `BinaryPrimitives.WriteInt16LittleEndian`, `pcm.AsSpan`.
- `Task CloseAsync()` [208](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L208). Calls `_lifetime.Cancel`, `_events.Writer.TryWrite`, `_events.Writer.TryComplete`.
- `ValueTask DisposeAsync()` [216](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L216). Calls `CloseAsync`. Writes `_`.

**SimulatedLiveTransport state and signals**

`Channel<LiveEvent> _events` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L16), `CancellationTokenSource _lifetime (_lifetime = new())` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L17), `CancellationTokenSource? _responseCts` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L18), `TaskCompletionSource<JsonElement>? _pendingTool` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L19), `string? _pendingToolId` [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L20), `int _audioBytes` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L21), `int _callCounter` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L22).

`bool IsSimulated` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L24), `ChannelReader<LiveEvent> Events` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L25), `int SetupCount` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L26), `int AudioChunksReceived` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L27), `int VideoFramesReceived` [58](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/SimulatedLiveTransport.cs#L58).


#### Buddy.Core/Gemini/ToolCatalog.cs

Builds the available function declarations for screen, knowledge and memory operations. The session advertises capabilities that are available to that controller instance. [ToolCatalog.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/ToolCatalog.cs).

- **`class ToolCatalog`** [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/ToolCatalog.cs#L7). Builds the session's function declarations: only the tools enabled for the session.
- `string Build(bool screen, bool knowledge, bool memory = true)` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/ToolCatalog.cs#L39). Calls `AsArray`, `JsonNode.Parse`, `declarations.Add`, `root.ToJsonString`. Checks `!screen && !knowledge && !memory`, `screen`. Writes `["functionDeclarations"]`.

**ToolCatalog state and signals**

`string LookAtScreen (LookAtScreen = "look_at_screen")` [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/ToolCatalog.cs#L9), `string SearchKnowledge (SearchKnowledge = "search_knowledge")` [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/ToolCatalog.cs#L10), `string LookAtScreenJson` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/ToolCatalog.cs#L12), `string SearchKnowledgeJson` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Gemini/ToolCatalog.cs#L25).


#### Buddy.Core/Knowledge/KnowledgeIndex.cs

Owns the local document database, file discovery, extraction, redaction, chunking, incremental FTS5 indexing, ranked snippet retrieval and purge. [KnowledgeIndex.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs).

- **`record KnowledgeStats(string? Folder, int Files, long TextBytes, long CapBytes, int Skipped, bool CapReached, DateTimeOffset? LastIndexed)`** [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L12). Carries the values in its declaration.
- **`record KnowledgeHit(string File, string Excerpt)`** [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L14). Carries the values in its declaration.
- **`record IndexResult(int Added, int Updated, int Removed, int Unchanged, int Skipped, bool CapReached, long TextBytes)`** [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L16). Carries the values in its declaration.
- **`class KnowledgeIndex`** [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L24). Local, bounded full-text index of ONE folder the user chose (SQLite FTS5, no embeddings, nothing leaves the PC except excerpts returned for a question). Restrictions: only allow-listed text formats, files ≤ 5 MB, no hidden, build or dependency folders, sensitive file names skipped, secret-looking strings redacted, and a hard cap on the amount of text stored. Interfaces or base types `IDisposable`.
- `Regex SensitiveFileName()` [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L43). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `KnowledgeIndex(string path)` [49](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L49). Calls `Directory.CreateDirectory`, `Path.GetDirectoryName`, `Path.GetFullPath`, `ToString`, `_db.Open`. Writes `_db`, `DataSource`, `Pooling`.
- `IndexResult Index(string folder, long capBytes, CancellationToken ct = default, IProgress<string>? progress = null)` [65](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L65). Reconciles source folders, removes gone files, skips unchanged files, extracts safe text and atomically replaces the chunks and metadata for each updated file. Calls `Directory.Exists`, `Path.GetFullPath`, `Equals`, `Meta`, `ClearLocked`. Checks `!Directory.Exists(folder)`, `!string.Equals(Meta("folder"), folder, StringComparison.OrdinalIgnoreCase)`. Writes `folder`, `known[r.GetString(0)]`, `text`, `capReached`.
- `IReadOnlyList<KnowledgeHit> Search(string query, int limit = 5, int charBudget = 1800)` [139](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L139). Uses BM25 and FTS snippets, then applies response budgets and changes full local paths to relative source paths. Calls `MemoryStore.BuildMatch`, `Command`, `cmd.ExecuteReader`, `Meta`, `r.Read`. Checks `match is null`, `used + excerpt.Length > charBudget`.
- `KnowledgeStats Stats()` [164](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L164). Calls `Convert.ToInt64`, `Scalar`, `TryParse`, `Meta`, `DateTimeOffset.FromUnixTimeMilliseconds`.
- `void Clear()` [176](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L176). Calls `ClearLocked`.
- `void ClearLocked()` [181](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L181). Calls `Exec`.
- `IEnumerable<FileInfo> EnumerateFiles(string root, out int skipped)` [189](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L189). Calls `stack.Push`, `stack.Pop`, `dir.EnumerateFileSystemInfos`, `SkippedDirectories.Contains`, `TextExtensions.Contains`. Checks `(entry.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.…`, `entry is DirectoryInfo sub`. Writes `entries`, `skipped`.
- `string? Extract(FileInfo file)` [219](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L219). Calls `file.Extension.ToLowerInvariant`, `ExtractDocx`, `File.ReadAllText`, `text.Contains`, `Regex.Replace`. Checks `ext == ".docx"`, `text.Contains('\0')`. Writes `text`.
- `string ExtractDocx(string path)` [233](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L233). Calls `ZipFile.OpenRead`, `zip.GetEntry`, `entry.Open`, `XmlReader.Create`, `reader.Read`. Checks `reader.NodeType == XmlNodeType.Element && reader.LocalName == "t"`, `reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "p"`. Writes `DtdProcessing`, `XmlResolver`.
- `IEnumerable<string> Chunk(string text)` [249](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L249). Calls `Regex.Split`, `text.Replace`, `raw.Trim`, `p.Substring`, `Math.Min`. Checks `p.Length == 0`, `current.Length + piece.Length > ChunkChars && current.Length > 0`.
- `void RemoveFile(string path)` [273](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L273). Calls `Exec`.
- `string? Meta(string key)` [279](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L279). Calls `Scalar`. Expression `Scalar("SELECT value FROM meta WHERE key = $k", ("$k", key)) as string`.
- `void SetMeta(string key, string value)` [281](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L281). Calls `Exec`.
- `SqliteCommand Command(string sql, SqliteTransaction? tx = null, params (string, object?)[] args)` [284](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L284). Calls `_db.CreateCommand`, `cmd.Parameters.AddWithValue`. Writes `cmd.CommandText`, `cmd.Transaction`.
- `void Exec(string sql, SqliteTransaction? tx = null, params (string, object?)[] args)` [293](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L293). Calls `Command`, `cmd.ExecuteNonQuery`.
- `object? Scalar(string sql, params (string, object?)[] args)` [299](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L299). Calls `Command`, `cmd.ExecuteScalar`.
- `void Dispose()` [306](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L306). Calls `_db.Dispose`.

**KnowledgeIndex state and signals**

`long MaxFileBytes (MaxFileBytes = 5 * 1024 * 1024)` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L26), `int ChunkChars (ChunkChars = 1200)` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L27), `int MaxFiles (MaxFiles = 20000)` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L28), `HashSet<string> TextExtensions` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L30), `HashSet<string> SkippedDirectories` [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L37), `object _gate (_gate = new())` [46](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L46), `SqliteConnection _db` [47](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L47).

`bool HasContent` [62](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Knowledge/KnowledgeIndex.cs#L62).


#### Buddy.Core/Memory/LocalMemoryCommands.cs

Parses deterministic conversational memory intents and normalized names. Local handling supports fast or offline answers and a narrow fallback extractor. [LocalMemoryCommands.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs).

- **`record LocalIntent`** [6](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L6). Carries the values in its declaration.
- **`record AskNameIntent`** [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L7). Interfaces or base types `LocalIntent`.
- **`record AskMemoriesIntent`** [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L8). Interfaces or base types `LocalIntent`.
- **`record SetNameIntent(string Name)`** [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L9). Interfaces or base types `LocalIntent`.
- **`record SetPreferredNameIntent(string Name)`** [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L10). Interfaces or base types `LocalIntent`.
- **`record SetResponseLengthIntent(string Length)`** [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L11). Interfaces or base types `LocalIntent`.
- **`record RememberNoteIntent(string Note)`** [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L12). Interfaces or base types `LocalIntent`.
- **`record ForgetNameIntent`** [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L13). Interfaces or base types `LocalIntent`.
- **`record ForgetTopicIntent(string Topic)`** [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L14). Interfaces or base types `LocalIntent`.
- **`record ClearAllIntent`** [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L15). Interfaces or base types `LocalIntent`.
- **`class LocalMemoryCommands`** [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L21). Narrow, high-precision rules for memory commands. Used for offline answers, simulated mode, and as a fallback extractor when the model did not call a memory tool for a turn. Anything ambiguous returns null.
- `Regex AskName()` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L39). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex AskMemories()` [42](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L42). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex ClearAll()` [45](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L45). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex ForgetName()` [48](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L48). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex ForgetTopic()` [51](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L51). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex SetName()` [54](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L54). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex SetPreferred()` [57](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L57). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex ResponseLength()` [60](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L60). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex Remember()` [63](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L63). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `LocalIntent? Parse(string utterance)` [66](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L66). Calls `utterance.Trim`, `IsMatch`, `AskName`, `AskMemories`, `ClearAll`. Checks `text.Length == 0 || text.Length > 400`, `AskName().IsMatch(text)`.
- `Regex Spelled()` [95](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L95). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `LocalIntent? ParseStatement(string text)` [98](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L98). Calls `Match`, `Spelled`, `ToArray`, `sp.Groups["s"].Value.Where`, `ToDisplayCase`. Checks `Spelled().Match(text) is { Success: true } sp`, `SetPreferred().Match(text) is { Success: true } pm && CleanName(FirstGroup(pm, "n"),…`.
- `string FirstGroup(Match m, string name)` [118](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L118). Checks `g.Name == name && g.Success`.
- `string? CleanName(string raw, string fullText)` [126](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L126). Trims trailing filler and validates the candidate looks like a name used for the user. Calls `ToList`, `raw.Split`, `words.FindIndex`, `NameTrailers.Contains`, `w.Trim`. Checks `cut >= 0`, `words.Count == 0 || NotNames.Contains(words[0])`. Writes `words`.
- `bool IsNameLike(string value)` [139](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L139). Calls `value.Trim`, `v.Split`, `words.All`, `w.All`, `IsLetter`. Checks `v.Length is < 1 or > 60`, `words.Length > 4`.
- `string ToDisplayCase(string value)` [149](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L149). Capitalizes words that came in lower case (speech transcripts), keeping mixed-case input as typed. Calls `value.Count`, `All`, `value.Where`, `value.Any`, `CultureInfo.InvariantCulture.TextInfo.ToTitleCase`. Checks `value.Any(char.IsUpper) && !allUpper`.
- `string NormalizeLength(string raw)` [156](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L156). Calls `raw.ToLowerInvariant`. Branches on `"short" or "shorter" or "brief" or "briefer" or "concise" or "quick"`, `"long" or "longer" or "detailed" or "in-depth"`.

**LocalMemoryCommands state and signals**

`string NamePattern` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L23), `HashSet<string> NotNames` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L25), `HashSet<string> NameTrailers` [33](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/LocalMemoryCommands.cs#L33).


#### Buddy.Core/Memory/MemoryModels.cs

Defines profile keys, subjects, sources, records, normalized values, prompt formatting, hashes and approximate token estimates shared by the memory layer. [MemoryModels.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs).

- **`class ProfileKeys`** [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L8). Fixed keys for the structured profile layer. Anything else is a long-term fact.
- `bool IsNameKey(string key)` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L24). Expression `key is Name or PreferredName`.
- `string Label(string key)` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L26). Calls `key.Replace`. Branches on `Name`, `PreferredName`.
- **`class MemorySources`** [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L38).
- **`class Subjects`** [47](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L47).
- `string Person(string who)` [50](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L50). Calls `MemoryText.NormalizeKey`. Expression `"person:" + MemoryText.NormalizeKey(who, 40)`.
- `bool IsUser(string subject)` [51](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L51). Expression `subject == User`.
- **`record ProfileEntry(string Key, string Value, string Source, DateTimeOffset UpdatedAt)`** [54](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L54). Carries the values in its declaration.
- **`record MemoryFact( long Id, string Subject, string Key, string Value, string Category, string Source, string Status, double Confidence, DateTimeOffset Cre…`** [56](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L56). Carries the values in its declaration.
- **`record FactInput( string Subject, string Key, string Value, string Category, string Source, double Confidence = 1.0, DateTimeOffset? ExpiresAt = null)`** [69](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L69). Carries the values in its declaration.
- **`enum WriteOutcome`** [78](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L78). Values `Created`, `Updated`, `Unchanged`.
- **`record FactWriteResult(WriteOutcome Outcome, long Id, IReadOnlyList<long> Superseded)`** [80](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L80). Carries the values in its declaration.
- **`record ProfileWriteResult(WriteOutcome Outcome, string? PreviousValue)`** [82](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L82). Carries the values in its declaration.
- **`record RecentTurn(string Role, string Text, DateTimeOffset At)`** [84](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L84). Carries the values in its declaration.
- **`class MemoryText`** [86](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L86).
- `Regex Whitespace()` [95](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L95). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex NonKeyChars()` [98](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L98). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `string NormalizeValue(string value)` [101](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L101). Calls `TrimEnd`, `Replace`, `Whitespace`, `ToLowerInvariant`, `value.Trim`. Expression `Whitespace().Replace(value.Trim().ToLowerInvariant(), " ").TrimEnd('.', '!', '?', ',', ';')`.
- `string NormalizeKey(string key, int maxLength = 40)` [104](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L104). Calls `Replace`, `NonKeyChars`, `Whitespace`, `ToLowerInvariant`, `key.Trim`. Writes `k`.
- `string ForPrompt(string value, int maxLength = 120)` [113](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L113). Single-line, bounded, delimiter-safe text for injection into prompts as data. Calls `Trim`, `Replace`, `Whitespace`.
- `string Hash(string value)` [119](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L119). Calls `Convert.ToHexString`, `SHA256.HashData`, `Encoding.UTF8.GetBytes`, `NormalizeValue`. Expression `Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(NormalizeValue(value))))[..24]`.
- `int EstimateTokens(string text)` [122](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L122). Expression `(text.Length + 3) / 4`.

**ProfileKeys state and signals**

`string Name (Name = "name")` [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L10), `string PreferredName (PreferredName = "preferred_name")` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L11), `string Language (Language = "preferred_language")` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L12), `string ResponseLength (ResponseLength = "response_length")` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L13), `string CompanionName (CompanionName = "companion_name")` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L14), `string CompanionPersonality (CompanionPersonality = "companion_personality")` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L15), `IReadOnlySet<string> All` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L17).

`IReadOnlySet<string> CompanionKeys` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L22).

**MemorySources state and signals**

`string UserStatement (UserStatement = "user_statement")` [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L40), `string UserExplicit (UserExplicit = "user_explicit_request")` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L41), `string UserCorrection (UserCorrection = "user_correction")` [42](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L42), `string SettingsUi (SettingsUi = "settings_ui")` [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L43), `string LocalRule (LocalRule = "local_rule")` [44](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L44).

**Subjects state and signals**

`string User (User = "user")` [49](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L49).

**MemoryText state and signals**

`IReadOnlySet<string> MultiValuedKeys` [89](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryModels.cs#L89).


#### Buddy.Core/Memory/MemoryService.cs

Checks memory tool proposals, applies evidence and sensitive-data rules, changes local records, builds bounded prompts and emits edit/deletion notifications. [MemoryService.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs).

- **`enum MemoryChangeKind`** [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L9). Values `Updated`, `Deleted`.
- **`record MemoryChange(MemoryChangeKind Kind, string Description)`** [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L11). Carries the values in its declaration.
- **`record Evidence(string CurrentTurn, IReadOnlyList<string> Previous)`** [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L14). What the user actually said, used to verify that a proposed memory came from them. Carries the values in its declaration.
- **`record SaveRequest(string Subject, string Key, string Value, string Kind, string Quote, int? ExpiresInDays)`** [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L21). Carries the values in its declaration.
- **`record MemoryResult(bool Ok, string Status, string Message, object? Data = null)`** [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L26). Carries the values in its declaration.
- `object ToToolResponse()` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L28). Writes `["status"]`, `["message"]`, `["data"]`.
- **`class MemoryService`** [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L37). Memory capture, validation, retrieval and deletion. Every model-proposed operation is validated here before it reaches MemoryStore. Thread-safe (the store serializes access).
- `MemoryService(MemoryStore store, Func<AppSettings> settings)` [65](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L65). Writes `Store`, `_settings`.
- `void NoteUserUtterance()` [79](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L79). Counts user utterances; a "clear all" confirmation must come from a later utterance than the request. Calls `Interlocked.Increment`. Expression `Interlocked.Increment(ref _utteranceCount)`.
- `MemoryResult HandleToolCall(string name, JsonElement args, Evidence evidence)` [85](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L85). Calls `Reject`, `ParseSave`, `Save`, `HandleForget`, `Str`. Checks `args.ValueKind != JsonValueKind.Object`.
- `(SaveRequest? Request, MemoryResult? Error)? ParseSave(JsonElement args)` [106](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L106). Calls `Str`, `ToLowerInvariant`, `Trim`, `Reject`, `IsNullOrWhiteSpace`. Checks `subjectRaw is null || key is null || value is null || kind is null || quote is null`, `value.Length > MaxValueLength`. Writes `subject`, `days`.
- `MemoryResult Save(SaveRequest request, Evidence evidence)` [143](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L143). Calls `Validate`, `Commit`. Checks `validation.Result is not null`.
- `MemoryResult SaveFromUi(string subject, string key, string value)` [158](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L158). Saves from the memory window (the user is editing directly, so no conversational evidence is needed). Calls `NormalizeKey`, `IsNullOrWhiteSpace`, `Reject`, `SecretDetector.LooksSensitive`, `value.Trim`. Checks `normalizedKey.Length == 0 || string.IsNullOrWhiteSpace(value) || value.Length > MaxV…`, `SecretDetector.LooksSensitive(normalizedKey, value)`.
- `MemoryResult Commit(SaveRequest req, string source, double confidence)` [169](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L169). Routes a defined user attribute into the profile or creates a fact with source, confidence and optional expiry. Calls `Store.SetProfile`, `ProfileKeys.Label`, `MemoryText.ForPrompt`, `DateTimeOffset.UtcNow.AddDays`, `Subjects.IsUser`. Checks `req.IsProfile`, `result.Outcome != WriteOutcome.Unchanged`.
- `(SaveRequest? Request, MemoryResult? Result, double Confidence) Validate(SaveRequest raw, Evidence evidence)` [196](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L196). Calls `_settings`, `NormalizeKey`, `Fail`, `Kinds.Contains`, `raw.Value.Any`. Checks `key.Length == 0`, `!Kinds.Contains(raw.Kind)`. Writes `confidence`, `key`, `value`, `Subject`.
- `(SaveRequest?, MemoryResult?, double) Fail(string status, string message)` [286](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L286). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `MemoryResult HandleForget(JsonElement args, Evidence evidence)` [297](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L297). Calls `Str`, `ToLowerInvariant`, `Trim`, `Reject`, `evidence.All.Any`. Checks `target is null || quote is null`, `evidence.HasCurrent && !evidence.All.Any(u => Supports(u, quote))`.
- `MemoryResult ForgetKey(string rawKey)` [321](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L321). Calls `NormalizeKey`, `Reject`, `ProfileKeys.All.Contains`, `Store.DeleteProfile`, `removedValues.Add`. Checks `key.Length == 0`, `ProfileKeys.All.Contains(k)`.
- `MemoryResult ForgetTopic(string topic)` [342](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L342). Calls `TopicTerms`, `Reject`, `ToList`, `Store.SearchFacts`, `matches.AddRange`. Checks `terms.Count == 0`, `ProfileKeys.CompanionKeys.Contains(key)`.
- `MemoryResult RequestClearAll(bool confirmed)` [362](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L362). Calls `Interlocked.Read`, `TimeSpan.FromMinutes`, `ClearAll`. Checks `confirmed && _pendingClearAll is { } pending && now - pending.At < TimeSpan.FromMinu…`. Writes `_pendingClearAll`.
- `void ClearAll()` [380](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L380). Clears everything about the user (memory window or a confirmed spoken request). Calls `Store.ClearAll`.
- `MemoryResult DeleteFactFromUi(long id)` [386](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L386). Calls `Store.DeleteFacts`, `Reject`, `PurgeDerivedContext`, `removed.Select`. Checks `removed.Count == 0`.
- `MemoryResult UpdateFactFromUi(long id, string value)` [396](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L396). Edits a current fact. The old value is treated like a deletion so stale context cannot bring it back. Calls `value.Trim`, `Reject`, `Store.GetFact`, `SecretDetector.LooksSensitive`, `Store.UpdateFactValue`. Checks `value.Length == 0 || value.Length > MaxValueLength`, `old is null || old.Status != "active"`. Writes `value`.
- `MemoryResult DeleteProfileFromUi(string key)` [409](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L409). Calls `Store.DeleteProfile`, `Reject`, `PurgeDerivedContext`. Checks `Store.DeleteProfile(key) is not { } entry`.
- `int PurgeDerivedContext(IEnumerable<string> values)` [421](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L421). Removes related text from recent and historical context and clears the summary so forgotten values stop influencing setup. Calls `ToList`, `Distinct`, `values.Where`, `IsNullOrWhiteSpace`, `v.Trim`.
- `MemoryResult Recall(string query)` [433](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L433). Calls `query.Trim`, `Regex.IsMatch`, `Store.GetProfile`, `TopicTerms`, `terms.Any`. Checks `hit`, `used + value.Length + f.Key.Length > budget`. Writes `profileHits[key]`, `["about"]`, `["topic"]`, `["value"]`.
- `string BuildSessionContext(int tokenBudget)` [477](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L477). Prioritizes profile and selected current facts, then adds a bounded summary and recent text as prompt data. Calls `Math.Clamp`, `Store.GetProfile`, `sb.AppendLine`, `profile.TryGetValue`, `ProfileKeys.Label`. Checks `profile.TryGetValue(key, out var e)`, `interests.Count > 0`.
- `void RecordTurn(string role, string text)` [520](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L520). Adds a finished turn to bounded short-term context; evicted user turns condense into a short local summary. Calls `_settings`, `MemoryText.ForPrompt`, `Store.AddHistory`, `Store.GetRecentTurns`, `Trim`. Checks `clean.Length == 0`, `settings.KeepConversationHistory`. Writes `summary`.
- `string? AnswerLocally(string utterance, bool confirmDestructive = false)` [545](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L545). Answers memory questions/commands without Gemini. Returns null when the utterance is not a memory command. Calls `LocalMemoryCommands.Parse`, `Store.GetProfileValue`, `Equals`, `DescribeMemories`, `Save`. Checks `name is null && preferred is null`, `name is not null && preferred is not null && !string.Equals(name, preferred, StringC…`.
- `string? ExtractFromUtterance(string utterance)` [589](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L589). Fallback for a finished turn in which the model made no memory call: applies only the narrow local rules (name, preferred name, response length, explicit "remember that…"). Returns what was saved, if anything. Calls `LocalMemoryCommands.Parse`, `Save`, `Log.Info`. Checks `req is null`, `!result.Ok || result.Status == "already_known"`.
- `string DescribeMemories()` [608](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L608). Calls `Store.GetProfile`, `Store.ListFacts`, `profile.Where`, `ProfileKeys.CompanionKeys.Contains`, `parts.Add`. Checks `profile.Count == 0 && facts.Count == 0`.
- `string NormalizeKey(string raw)` [626](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L626). Calls `MemoryText.NormalizeKey`, `KeyAliases.TryGetValue`.
- `List<string> TopicTerms(string topic)` [632](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L632). Calls `ToList`, `Distinct`, `Where`, `Select`, `Regex.Matches`.
- `bool Supports(string utterance, string quote)` [640](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L640). True when most words of quote appear in utterance (tolerates ASR punctuation). Calls `Words`, `q.Count`, `Math.Max`, `Math.Ceiling`. Checks `q.Count == 0 || u.Count == 0`.
- `HashSet<string> Words(string s)` [649](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L649). Calls `ToHashSet`, `Select`, `Regex.Matches`, `s.ToLowerInvariant`, `m.Value.Replace`. Expression `Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}']+").Select(m => m.Value.Replace("'", "")).ToHashSet()`.
- `string? Str(JsonElement obj, string name, int maxLength)` [652](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L652). Calls `obj.TryGetProperty`, `el.GetString`. Checks `!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String`.
- `MemoryResult Reject(string status, string message)` [659](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L659). Expression `new(false, status, message)`.
- `Regex SelfReference()` [661](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L661). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex CallMe()` [664](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L664). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex MyNameIs()` [667](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L667). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.

**Evidence state and signals**

`Evidence None (None = new("", []))` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L16), `bool HasCurrent` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L17), `IEnumerable<string> All` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L18).

**SaveRequest state and signals**

`bool IsProfile` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L23).

**MemoryService state and signals**

`int MaxValueLength (MaxValueLength = 200)` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L39), `int MaxQuoteLength (MaxQuoteLength = 500)` [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L40), `int RecallResultLimit (RecallResultLimit = 5)` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L41), `int RecallCharBudget (RecallCharBudget = 900)` [42](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L42), `int SummaryCharLimit (SummaryCharLimit = 600)` [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L43), `Dictionary<string, string> KeyAliases` [45](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L45), `HashSet<string> Kinds` [58](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L58).

`Func<AppSettings> _settings` [60](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L60), `(DateTimeOffset At, long Utterance)? _pendingClearAll` [61](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L61), `long _utteranceCount` [62](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L62), `object _gate (_gate = new())` [63](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L63), `MemoryStore Store` [71](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L71), `event Action<MemoryChange>? Changed` [74](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L74), `string ToolsJson` [76](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryService.cs#L76).


#### Buddy.Core/Memory/MemoryStore.cs

Owns SQLite connection, v1 schema and migrations, fact and profile CRUD, FTS, history, recent turns, tombstones, and usage counters. Transactions protect multi-step data changes. [MemoryStore.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs).

- **`class MemoryStore`** [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L11). SQLite persistence for the three memory layers plus optional history and usage accounting. One connection, guarded by a lock; every statement is parameterized (model output never becomes SQL). The file is NOT encrypted: it relies on the Windows user profile ACLs. secure_delete overwrites deleted content. Interfaces or base types `IDisposable`.
- `MemoryStore(string path, Func<DateTimeOffset>? clock = null)` [99](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L99). Calls `Directory.CreateDirectory`, `Path.GetDirectoryName`, `Path.GetFullPath`, `ToString`, `_db.Open`. Writes `_clock`, `_db`, `DataSource`, `Pooling`.
- `void Migrate()` [116](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L116). Applies pending SQL in version order and updates the stored schema version transactionally. Calls `Convert.ToInt32`, `Scalar`, `_db.BeginTransaction`, `Exec`, `tx.Commit`. Checks `version > Migrations.Length`.
- `int GetSchemaVersion()` [130](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L130). Calls `Convert.ToInt32`, `Scalar`.
- `string IntegrityCheck()` [132](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L132). Calls `Convert.ToString`, `Scalar`.
- `IReadOnlyDictionary<string, ProfileEntry> GetProfile()` [136](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L136). Calls `Command`, `cmd.ExecuteReader`, `r.Read`, `r.GetString`, `FromMs`. Writes `result[r.GetString(0)]`.
- `string? GetProfileValue(string key)` [149](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L149). Calls `Scalar`.
- `ProfileWriteResult SetProfile(string key, string value, string source)` [154](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L154). Calls `Scalar`, `MemoryText.NormalizeValue`, `Exec`. Checks `old is not null && MemoryText.NormalizeValue(old) == MemoryText.NormalizeValue(value…`.
- `ProfileEntry? DeleteProfile(string key)` [169](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L169). Calls `_db.BeginTransaction`, `Command`, `cmd.ExecuteReader`, `r.Read`, `r.GetString`. Checks `r.Read()`, `entry is null`. Writes `entry`.
- `FactWriteResult UpsertFact(FactInput input)` [188](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L188). Refreshes a repeated active fact or inserts a new row. A different single-valued fact replaces the prior current value and records the link in the same transaction. Calls `MemoryText.NormalizeValue`, `MemoryText.MultiValuedKeys.Contains`, `_db.BeginTransaction`, `Scalar`, `Exec`. Checks `existing is long existingId`, `!multi`.
- `bool UpdateFactValue(long id, string value, string source)` [233](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L233). Calls `MemoryText.NormalizeValue`, `Exec`.
- `MemoryFact? GetFact(long id)` [250](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L250). Calls `FirstOrDefault`, `QueryFacts`.
- `IReadOnlyList<MemoryFact> ListFacts(bool includeSuperseded = false, int limit = 500)` [255](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L255). Calls `QueryFacts`.
- `IReadOnlyList<MemoryFact> FindFacts(string subject, string key, bool includeSuperseded = false)` [266](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L266). Calls `QueryFacts`.
- `int CountActiveFacts()` [277](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L277). Calls `Convert.ToInt32`, `Scalar`.
- `IReadOnlyList<MemoryFact> SearchFacts(string query, int limit, bool includeSuperseded = false)` [280](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L280). Builds a parameterized FTS5 query, ranks hits and joins index matches to active, unexpired fact rows. Calls `BuildMatch`, `QueryFacts`. Checks `match is null`.
- `IReadOnlyList<MemoryFact> DeleteFacts(IEnumerable<long> ids)` [296](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L296). Hard-deletes facts (active or superseded) and records tombstones so they are not re-extracted. Calls `_db.BeginTransaction`, `ids.Distinct`, `FirstOrDefault`, `QueryFacts`, `Exec`. Checks `fact is null`.
- `int PurgeExpired()` [315](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L315). Calls `Exec`.
- `bool IsTombstoned(string subject, string key, string value)` [322](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L322). Calls `Scalar`, `MemoryText.Hash`.
- `DateTimeOffset? LastDeletionTime()` [329](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L329). Calls `Scalar`, `FromMs`.
- `void ClearTombstone(string subject, string key, string value)` [334](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L334). Calls `Exec`, `MemoryText.Hash`.
- `void AddTombstone(string subject, string key, string value, SqliteTransaction tx)` [341](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L341). Calls `Exec`, `MemoryText.Hash`.
- `void AddTurn(string role, string text)` [347](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L347). Calls `_db.BeginTransaction`, `Exec`, `tx.Commit`.
- `IReadOnlyList<RecentTurn> GetRecentTurns()` [358](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L358). Calls `Command`, `cmd.ExecuteReader`, `r.Read`, `list.Add`, `r.GetString`.
- `int PurgeTurnsMatching(IReadOnlyCollection<string> terms)` [370](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L370). Calls `PurgeMatching`. Expression `PurgeMatching("recent_turns", terms)`.
- `int PurgeHistoryMatching(IReadOnlyCollection<string> terms)` [371](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L371). Calls `PurgeMatching`. Expression `PurgeMatching("history", terms)`.
- `void ClearTurns()` [373](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L373). Calls `Exec`.
- `string? GetSummary()` [375](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L375). Calls `Scalar`.
- `void SetSummary(string? text)` [377](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L377). Calls `IsNullOrWhiteSpace`, `Exec`. Checks `string.IsNullOrWhiteSpace(text)`.
- `void AddHistory(string role, string text)` [389](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L389). Calls `Exec`.
- `int CountHistory()` [398](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L398). Calls `Convert.ToInt32`, `Scalar`.
- `void ClearHistory()` [399](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L399). Calls `Exec`.
- `void AddUsage(string kind, int prompt, int response, int total)` [403](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L403). Calls `Exec`.
- `IReadOnlyDictionary<string, (long Events, long Tokens)> UsageSince(DateTimeOffset since)` [410](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L410). Calls `Command`, `since.ToUnixTimeMilliseconds`, `cmd.ExecuteReader`, `r.Read`, `r.GetString`. Writes `result[r.GetString(0)]`.
- `void ClearAll(bool keepCompanionPreferences = true)` [426](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L426). Records tombstones, deletes selected user memory and derived context, rebuilds search state, checkpoints the WAL and compacts the file. Calls `_db.BeginTransaction`, `QueryFacts`, `AddTombstone`, `Command`, `cmd.ExecuteReader`. Checks `!keepCompanionPreferences || !ProfileKeys.CompanionKeys.Contains(k)`.
- `Regex Word()` [456](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L456). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `string? BuildMatch(string query)` [466](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L466). Turns free text into a safe FTS5 MATCH expression of quoted prefix terms, or null if nothing searchable. Calls `ToList`, `Select`, `Take`, `Distinct`, `Where`.
- `int PurgeMatching(string table, IReadOnlyCollection<string> terms)` [478](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L478). Calls `ToList`, `Distinct`, `Select`, `terms.Where`, `IsNullOrWhiteSpace`. Checks `clean.Count == 0`.
- `List<MemoryFact> QueryFacts(string sql, params (string, object?)[] args)` [493](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L493). Calls `QueryFacts`. Expression `QueryFacts(sql, null, args)`.
- `List<MemoryFact> QueryFacts(string sql, SqliteTransaction? tx, params (string, object?)[] args)` [495](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L495). Calls `Command`, `cmd.ExecuteReader`, `r.GetOrdinal`, `r.Read`, `list.Add`.
- `SqliteCommand Command(string sql, params (string, object?)[] args)` [509](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L509). Calls `Command`. Expression `Command(sql, null, args)`.
- `SqliteCommand Command(string sql, SqliteTransaction? tx, params (string, object?)[] args)` [511](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L511). Calls `_db.CreateCommand`, `cmd.Parameters.AddWithValue`. Writes `cmd.CommandText`, `cmd.Transaction`.
- `int Exec(string sql, SqliteTransaction? tx = null, params (string, object?)[] args)` [520](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L520). Calls `Command`, `cmd.ExecuteNonQuery`.
- `object? Scalar(string sql, params (string, object?)[] args)` [526](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L526). Calls `Scalar`. Expression `Scalar(sql, null, args)`.
- `object? Scalar(string sql, SqliteTransaction? tx, params (string, object?)[] args)` [528](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L528). Calls `Command`, `cmd.ExecuteScalar`.
- `DateTimeOffset FromMs(long ms)` [535](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L535). Calls `DateTimeOffset.FromUnixTimeMilliseconds`. Expression `DateTimeOffset.FromUnixTimeMilliseconds(ms)`.
- `long? ToMs(DateTimeOffset? t)` [536](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L536). Calls `ToUnixTimeMilliseconds`. Expression `t?.ToUnixTimeMilliseconds()`.
- `void Dispose()` [538](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L538). Calls `Exec`, `_db.Dispose`, `SqliteConnection.ClearAllPools`.

**MemoryStore state and signals**

`int SchemaVersion (SchemaVersion = 1)` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L13), `int RecentTurnLimit (RecentTurnLimit = 12)` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L14), `int HistoryLimit (HistoryLimit = 5000)` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L15), `string[] Migrations` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L17), `object _gate (_gate = new())` [95](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L95), `SqliteConnection _db` [96](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L96), `Func<DateTimeOffset> _clock` [97](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L97).

`string DatabasePath` [110](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L110), `long Now` [112](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L112), `HashSet<string> StopWords` [459](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryStore.cs#L459).


#### Buddy.Core/Memory/MemoryTools.cs

Declares three remote memory function names and JSON arguments. Function declarations constrain what Gemini can request, with C# validation still applied at execution. [MemoryTools.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryTools.cs).

- **`class MemoryTools`** [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryTools.cs#L7). The only way the model can touch memory: three narrow function declarations with typed arguments. Arguments are validated by MemoryService; nothing here is ever interpreted as SQL.

**MemoryTools state and signals**

`string Save (Save = "save_memory")` [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryTools.cs#L9), `string Forget (Forget = "forget_memory")` [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryTools.cs#L10), `string Recall (Recall = "recall_memory")` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryTools.cs#L11), `string DeclarationsJson` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/MemoryTools.cs#L13).


#### Buddy.Core/Memory/StatementClassifier.cs

Contains heuristics for self-statements, other-person references, negation, questions and sensitive values. Also supplies redaction used for text indexing. [StatementClassifier.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs).

- **`record StatementAnalysis( bool IsQuestion, bool IsHypothetical, bool IsReported, string? OtherPersonRelation, bool HasFirstPerson)`** [5](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L5). Carries the values in its declaration.
- **`class StatementClassifier`** [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L16). Deterministic, conservative checks applied to the user's own words before anything is stored. It does not try to understand language fully; it only blocks the common ways a sentence is not a fact about the user.
- `Regex QuestionStart()` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L23). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex Hypothetical()` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L26). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex Reported()` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L30). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex QuotedSpan()` [33](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L33). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex OtherPerson()` [36](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L36). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex FirstPerson()` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L39). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex NegationWord()` [42](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L42). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `StatementAnalysis Analyze(string text)` [45](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L45). Calls `text.Trim`, `t.EndsWith`, `IsMatch`, `QuestionStart`, `t.StartsWith`.
- `bool ValueIsAboutOtherPerson(string quote, string value)` [59](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L59). True when the clause that contains value is about another person (e.g. "my friend's name is Rahul") rather than about the user. Calls `Clauses`, `ContainsWords`, `Match`, `OtherPerson`, `clause.IndexOf`. Checks `!ContainsWords(clause, value)`, `!rel.Success`.
- `bool ValueIsNegated(string quote, string value)` [77](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L77). True when the value appears under a negation in its clause ("my name is not Rahul", "don't call me Mo"). Calls `Clauses`, `clause.IndexOf`, `before.Split`, `Join`, `words.TakeLast`. Checks `idx < 0`, `NegationWord().IsMatch(window)`.
- `bool ValueIsNonFactual(string quote, string value)` [92](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L92). True when the clause holding value is a question, hypothetical or reported speech. Calls `FirstOrDefault`, `Clauses`, `ContainsWords`, `Analyze`.
- `IEnumerable<string> Clauses(string text)` [100](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L100). Calls `Where`, `Select`, `Regex.Split`, `c.Trim`.
- `bool ContainsSpelled(string text, string value)` [106](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L106). True when text spells the value letter by letter ("T-O-U-S-I-F", "t o u s i f"). Calls `ToArray`, `value.Where`, `Regex.Matches`, `m.Value.Where`, `letters.Equals`. Checks `target.Length < 2`, `letters.Equals(target, StringComparison.OrdinalIgnoreCase)`.
- `bool ContainsWords(string haystack, string needle)` [118](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L118). Calls `IsNullOrWhiteSpace`, `Regex.IsMatch`, `Regex.Escape`, `needle.Trim`. Checks `string.IsNullOrWhiteSpace(needle)`.
- **`class SecretDetector`** [126](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L126). Blocks secrets from ever becoming conversational memories.
- `Regex SensitiveTopic()` [128](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L128). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex KnownSecretFormat()` [131](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L131). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex UsSsn()` [134](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L134). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex Iban()` [137](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L137). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex DigitRun()` [140](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L140). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex LongToken()` [143](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L143). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `bool LooksSensitive(string key, string value, string? quote = null)` [146](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L146). Calls `IsMatch`, `SensitiveTopic`, `key.Replace`, `IsNullOrEmpty`, `ContainsSecretValue`. Checks `SensitiveTopic().IsMatch(key.Replace('_', ' '))`, `SensitiveTopic().IsMatch(value)`.
- `string Redact(string text)` [155](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L155). Replaces secret-looking substrings (API keys, tokens, card numbers, SSNs, IBANs) with "[redacted]". Calls `Replace`, `KnownSecretFormat`, `UsSsn`, `Iban`, `DigitRun`. Writes `t`.
- `bool ContainsSecretValue(string text)` [168](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L168). Calls `IsMatch`, `KnownSecretFormat`, `UsSsn`, `Iban`, `Matches`. Checks `KnownSecretFormat().IsMatch(text) || UsSsn().IsMatch(text) || Iban().IsMatch(text)`, `digits.Length is >= 13 and <= 19 && Luhn(digits)`.
- `bool Luhn(string digits)` [184](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L184). Checks `alt`, `d > 9`. Writes `alt`.
- `Regex InstructionLike()` [198](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L198). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `bool LooksLikeInstruction(string value)` [202](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L202). Memory values are data; values that read like prompt instructions are refused. Calls `IsMatch`, `InstructionLike`. Expression `InstructionLike().IsMatch(value)`.

**StatementClassifier state and signals**

`string Relations` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Memory/StatementClassifier.cs#L18).


#### Buddy.Core/Settings/AppSettings.cs

Defines setting defaults, saved placement and JSON serialization. Regular values are separate from the Credential Manager key. [AppSettings.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs).

- **`enum ConversationMode`** [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L7). Values `PushToTalk`, `HandsFree`.
- **`class AppSettings`** [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L10). Ordinary, non-secret settings persisted as JSON. The API key lives in Credential Manager instead.
- `double ClampScale(double scale)` [69](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L69). Calls `IsFinite`, `Math.Clamp`. Expression `double.IsFinite(scale) ? Math.Clamp(scale, 0.5, 2.0) : 1.0`.
- `AppSettings Clone()` [74](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L74). Calls `JsonSerializer.Deserialize`, `JsonSerializer.Serialize`. Expression `JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, SettingsStore.Options), SettingsStore.Options)!`.
- **`class PetPlacementSetting`** [77](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L77).
- **`class SettingsStore(string path)`** [88](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L88).
- `AppSettings Load()` [96](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L96). Calls `File.Exists`, `JsonDocument.Parse`, `File.ReadAllText`, `root.Deserialize`, `root.TryGetProperty`. Checks `!File.Exists(path)`, `root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("contentProtection",…`. Writes `settings.ContentProtection`.
- `void Save(AppSettings settings)` [117](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L117). Calls `File.WriteAllText`, `JsonSerializer.Serialize`, `File.Move`.

**AppSettings state and signals**

`string Model = "gemini-3.8-live"` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L13), `string Voice = "Kore"` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L14), `bool SimulatedMode` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L15), `string CompanionName = "Buddy"` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L18), `string Personality = "warm, curious, playful and concise"` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L19), `ConversationMode Mode = ConversationMode.PushToTalk` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L22), `string PushToTalkHotkey = "Ctrl+Alt+B"` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L23).

`bool MicMuted` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L24), `bool SpeakerMuted` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L25), `bool ShowCaptions = true` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L26), `bool ShowUserCaptions = true` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L27), `int IdleDisconnectSeconds = 60` [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L28), `int ResponseTimeoutSeconds = 20` [29](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L29), `string? InputDeviceId` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L30).

`string? OutputDeviceId` [31](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L31), `bool CaptureSystemAudio` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L32), `double EchoGateFactor = 4.0` [34](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L34), `bool AllowScreenTool = true` [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L38), `int LiveShareMinutes = 10` [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L40), `bool BlockPasswordManagers = true` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L41), `bool BlockBanking = true` [42](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L42).

`string? KnowledgeFolder` [45](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L45), `int KnowledgeCapMB = 50` [46](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L46), `bool AutoSaveMemories = true` [49](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L49), `bool PersistRecentContext = true` [50](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L50), `bool KeepConversationHistory` [51](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L51), `int MemoryTokenBudget = 400` [52](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L52), `bool LaunchAtSignIn` [55](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L55).

`bool GpuRendering` [60](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L60), `double PetScale = 1.0` [62](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L62), `bool Collapsed` [64](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L64), `bool ContentProtection = true` [66](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L66), `PetPlacementSetting? Placement` [70](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L70), `bool IsHandsFree` [72](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L72).

**PetPlacementSetting state and signals**

`string? MonitorId` [79](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L79), `int MonitorLeft` [80](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L80), `int MonitorTop` [81](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L81), `int MonitorWidth` [82](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L82), `int MonitorHeight` [83](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L83), `double RelX` [84](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L84), `double RelY` [85](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L85).

**SettingsStore state and signals**

`JsonSerializerOptions Options` [90](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/AppSettings.cs#L90).


#### Buddy.Core/Settings/CredentialStore.cs

Per-user generic credential read, write and delete. Windows APIs handle persisted key storage and managed/native temporary buffers are cleared on write. [CredentialStore.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs).

- **`interface ISecretStore`** [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L11). Stores the Gemini API key as a Windows Credential Manager generic credential (protected per user by Windows). The key is never written to settings.json or logs.
- `string? Read()` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L13). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `void Write(string secret)` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L14). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `void Delete()` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L15). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- **`class CredentialStore(string target = "BuddyBot:GeminiApiKey")`** [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L18). Interfaces or base types `ISecretStore`.
- `string? Read()` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L24). Calls `CredRead`, `Marshal.GetLastWin32Error`, `Marshal.PtrToStructure`, `Marshal.Copy`, `Encoding.Unicode.GetString`. Checks `!CredRead(target, CredTypeGeneric, 0, out var ptr)`, `err == ErrorNotFound`.
- `void Write(string secret)` [48](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L48). Calls `ArgumentException.ThrowIfNullOrWhiteSpace`, `Encoding.Unicode.GetBytes`, `secret.Trim`, `Marshal.AllocHGlobal`, `Marshal.Copy`. Checks `!CredWrite(ref cred, 0)`. Writes `Type`, `TargetName`, `CredentialBlobSize`, `CredentialBlob`.
- `void Delete()` [75](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L75). Calls `CredDelete`, `Marshal.GetLastWin32Error`. Checks `!CredDelete(target, CredTypeGeneric, 0)`, `err != ErrorNotFound`.
- **`struct Credential`** [84](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L84).
- `bool CredRead(string target, int type, int flags, out IntPtr credential)` [101](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L101). Declares a Windows API boundary or a generated native binding.
- `bool CredWrite(ref Credential credential, int flags)` [104](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L104). Declares a Windows API boundary or a generated native binding.
- `bool CredDelete(string target, int type, int flags)` [107](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L107). Declares a Windows API boundary or a generated native binding.
- `void CredFree(IntPtr buffer)` [110](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L110). Declares a Windows API boundary or a generated native binding.

**CredentialStore state and signals**

`int CredTypeGeneric (CredTypeGeneric = 1)` [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L20), `int CredPersistLocalMachine (CredPersistLocalMachine = 2)` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L21), `int ErrorNotFound (ErrorNotFound = 1168)` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L22).

**Credential state and signals**

`int Flags` [87](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L87), `int Type` [88](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L88), `string TargetName` [89](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L89), `string? Comment` [90](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L90), `long LastWritten` [91](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L91), `int CredentialBlobSize` [92](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L92), `IntPtr CredentialBlob` [93](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L93).

`int Persist` [94](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L94), `int AttributeCount` [95](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L95), `IntPtr Attributes` [96](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L96), `string? TargetAlias` [97](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L97), `string? UserName` [98](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Settings/CredentialStore.cs#L98).


#### Buddy.Core/Vision/ScreenContracts.cs

Defines the Core-side screen interface, frame/result records, policy checks and the thumbnail change detector. The controller can use a fake capture source in tests. [ScreenContracts.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs).

- **`record ScreenFrame(byte[] Jpeg, int Width, int Height, string SourceLabel, byte[] Thumbnail, DateTimeOffset CapturedAt)`** [6](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L6). One captured screen image ready to send (JPEG), plus a tiny grayscale thumbnail for change detection. Carries the values in its declaration.
- **`enum CaptureOutcome`** [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L11). Values `Captured`, `Cancelled`, `Blocked`, `TargetGone`, `Failed`.
- **`record CaptureResult(CaptureOutcome Outcome, ScreenFrame? Frame, string Message)`** [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L13). Carries the values in its declaration.
- `CaptureResult Ok(ScreenFrame f)` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L15). Expression `new(CaptureOutcome.Captured, f, "")`.
- `CaptureResult Cancelled()` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L16). Expression `new(CaptureOutcome.Cancelled, null, "The user cancelled the screen capture.")`.
- **`interface IScreenSource`** [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L23). Screen access, implemented by the desktop app. Every on-demand capture lets the user pick the window or screen; live sharing captures the target the user picked when sharing started. Sensitive windows are never captured.
- `Task<CaptureResult> PickAndCaptureAsync(string reason, CancellationToken ct)` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L26). Shows the picker and captures the chosen target (UI thread work is marshalled by the implementation).
- `CaptureResult CaptureShared()` [29](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L29). Captures the current live-share target without asking. Called off the UI thread, at most once per second.
- `void StopLiveShare()` [33](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L33). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- **`class CapturePolicy`** [37](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L37). Decides whether a window may be captured (password managers, banking/payment pages are refused).
- `Regex PasswordManagerTitle()` [45](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L45). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Regex BankingTitle()` [48](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L48). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `string? Check(string? processName, string? windowTitle)` [55](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L55). Returns a short reason when the window must not be captured, otherwise null. Calls `PasswordManagerProcesses.Contains`, `IsMatch`, `PasswordManagerTitle`, `BankingTitle`. Checks `BlockPasswordManagers && (PasswordManagerProcesses.Contains(process) || PasswordMana…`, `BlockBanking && BankingTitle().IsMatch(title)`.
- **`class FrameChangeDetector(double threshold = 6.0)`** [68](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L68). Skips sending frames that look the same as the last one sent (16×9 grayscale thumbnail comparison).
- `bool HasChanged(byte[] thumbnail)` [72](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L72). Calls `Math.Abs`. Checks `_last is null || _last.Length != thumbnail.Length`, `mean < threshold`. Writes `_last`.
- `void Reset()` [83](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L83). Writes `_last`. Expression `_last = null`.

**ScreenFrame state and signals**

`string MimeType (MimeType = "image/jpeg")` [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L8).

**IScreenSource state and signals**

`bool IsLiveSharing` [31](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L31), `string? LiveShareLabel` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L32).

**CapturePolicy state and signals**

`HashSet<string> PasswordManagerProcesses` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L39), `bool BlockPasswordManagers = true` [51](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L51), `bool BlockBanking = true` [52](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L52).

**FrameChangeDetector state and signals**

`byte[]? _last` [70](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Vision/ScreenContracts.cs#L70).


### Buddy.Tests

#### Buddy.Tests/AudioAndQueueTests.cs

Tests PCM conversion, resampling, capture chunks, voice detection, queue limits and playback behavior with generated samples. [AudioAndQueueTests.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioAndQueueTests.cs).

- **`class AudioAndQueueTests`** [5](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioAndQueueTests.cs#L5).
- `byte[] Chunk(byte tag)` [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioAndQueueTests.cs#L7). Expression `[tag, 0]`.
- `void Input_queue_is_bounded_and_drops_oldest_audio_but_never_markers()` [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioAndQueueTests.cs#L9). Checks that input queue is bounded and drops oldest audio but never markers. Calls `q.Enqueue`, `InputItem.Chunk`, `Chunk`, `Assert.Equal`, `q.TryDequeue`.
- `void Clearing_the_input_queue_rejects_chunks_from_before_the_clear()` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioAndQueueTests.cs#L24). Checks that clearing the input queue rejects chunks from before the clear. Calls `q.Enqueue`, `InputItem.Chunk`, `Chunk`, `q.Clear`, `Assert.False`.
- `Task Input_queue_reader_waits_and_wakes()` [36](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioAndQueueTests.cs#L36). Checks that input queue reader waits and wakes. Calls `AsTask`, `q.DequeueAsync`, `Assert.False`, `q.Enqueue`, `InputItem.Chunk`.
- `void Playback_buffer_is_bounded_and_clear_drops_everything()` [47](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioAndQueueTests.cs#L47). Checks that playback buffer is bounded and clear drops everything. Calls `TimeSpan.FromSeconds`, `PlaybackBuffer.BytesFor`, `p.Write`, `Assert.Equal`, `Assert.True`.
- `void Speaker_mute_outputs_silence_but_keeps_consuming()` [64](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioAndQueueTests.cs#L64). Checks that speaker mute outputs silence but keeps consuming. Calls `TimeSpan.FromSeconds`, `p.Write`, `Assert.Equal`, `p.Read`, `Assert.All`. Writes `loud[i]`, `loud[i + 1]`, `p.Muted`.
- `void Ring_buffer_wraps_without_corrupting_order()` [79](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioAndQueueTests.cs#L79). Checks that ring buffer wraps without corrupting order. Calls `TimeSpan.FromMilliseconds`, `ToArray`, `Select`, `Enumerable.Range`, `p.Write`.
- `void Resampler_preserves_speech_band_and_rejects_aliasing()` [96](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioAndQueueTests.cs#L96). Checks that resampler preserves speech band and rejects aliasing. Calls `Sine`, `rs.MaxOutputFor`, `rs.Process`, `input.AsSpan`, `output.AsSpan`. Checks `output[i - 1] < 0 && output[i] >= 0`.
- `float[] Sine(double hz, int rate, int n)` [99](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioAndQueueTests.cs#L99). Expression `Enumerable.Range(0, n).Select(i => (float)Math.Sin(2 * Math.PI * hz * i / rate)).ToArray()`.
- `void Capture_pipeline_emits_40ms_16k_pcm_chunks_from_48k_stereo_float()` [120](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioAndQueueTests.cs#L120). Checks that capture pipeline emits 40ms 16k pcm chunks from 48k stereo float. Calls `chunks.Add`, `pipeline.Process`, `mic.Start`, `mic.Feed`, `pipeline.Flush`.
- `void Energy_vad_uses_preroll_hangover_and_echo_gate()` [136](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioAndQueueTests.cs#L136). Checks that energy vad uses preroll hangover and echo gate. Calls `Assert.Empty`, `vad.Feed`, `Assert.True`, `Assert.Equal`, `Assert.False`. Writes `ended`.

#### Buddy.Tests/AudioLoopbackTests.cs

Tests absent default device, explicit selection, render switching, headless failure and rejection of callbacks from retired streams. [AudioLoopbackTests.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs).

- **`class AudioLoopbackTests`** [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L7).
- `Task Default_loopback_waits_for_an_endpoint_and_follows_windows_device_changes()` [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L9). Checks that default loopback waits for an endpoint and follows windows device changes. Calls `packets.Enqueue`, `service.Start`, `Assert.Single`, `Assert.Empty`, `endpoints.SetDefault`.
- `Task A_missing_explicit_endpoint_waits_without_capturing_the_default_device()` [43](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L43). Checks that a missing explicit endpoint waits without capturing the default device. Calls `endpoints.SetDefault`, `Interlocked.Increment`, `service.Start`, `Assert.Equal`, `Assert.Empty`.
- `void Loopback_without_a_Windows_audio_service_reports_unavailability_instead_of_throwing()` [60](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L60). Checks that loopback without a windows audio service reports unavailability instead of throwing. Calls `service.Start`, `Assert.Same`, `service.Stop`. Writes `reported`.
- **`class FakeEndpoints`** [73](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L73). Interfaces or base types `ILoopbackEndpoints`.
- `string? Resolve(string? requestedId)` [81](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L81). Expression `requestedId is null ? _defaultDevice : requestedId == _availableExplicitDevice ? requestedId : null`.
- `IAudioCaptureStream Open(string endpointId)` [84](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L84). Writes `Streams[endpointId]`. Expression `Streams[endpointId] = new FakeCapture()`.
- `bool IsStarted(string id)` [85](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L85). Calls `Streams.TryGetValue`. Expression `Streams.TryGetValue(id, out var capture) && capture.Started`.
- `void SetDefault(string? id)` [87](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L87). Writes `_defaultDevice`.
- `void EnableExplicit(string id)` [93](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L93). Writes `_availableExplicitDevice`.
- `void Dispose()` [99](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L99). Writes `Disposed`. Expression `Disposed = true`.
- **`class FakeCapture`** [102](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L102). Interfaces or base types `IAudioCaptureStream`.
- `void Start()` [108](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L108). Writes `_started`. Expression `_started = true`.
- `void Dispose()` [109](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L109). Writes `_started`. Expression `_started = false`.
- `void Emit(byte value)` [110](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L110). Expression `DataAvailable?.Invoke([value, 0], new AudioFormatInfo(16000, 1, 16, false))`.
- `void Fail()` [111](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L111). Expression `Faulted?.Invoke(new IOException("Endpoint invalidated"))`.

**FakeEndpoints state and signals**

`string? _defaultDevice` [75](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L75), `string? _availableExplicitDevice` [76](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L76), `bool Disposed` [77](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L77), `event Action? Changed` [78](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L78), `ConcurrentDictionary<string, FakeCapture> Streams = new()` [79](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L79).

**FakeCapture state and signals**

`bool _started` [104](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L104), `bool Started` [105](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L105), `event RawAudioHandler? DataAvailable` [106](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L106), `event Action<Exception?>? Faulted` [107](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/AudioLoopbackTests.cs#L107).


#### Buddy.Tests/ControllerTests.cs

Tests the main actor using fake audio, transport, clock and storage. Drives visibility, mute, device changes, session lifecycle, shutdown and Live event handling. [ControllerTests.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs).

- **`class ControllerHarness`** [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L10). Interfaces or base types `IAsyncDisposable`.
- `ControllerHarness(AppSettings? settings = null, MockInterview? interview = null, Func<IAudioLoopback>? loopbackFactory = null)` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L24). Calls `NextTransport`, `Transports.Add`, `Captions.Add`, `Notices.Add`. Writes `Memory`, `IdleDisconnectSeconds`, `Controller`, `Settings`.
- `Task Flush()` [52](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L52). Calls `Controller.FlushAsync`. Expression `Controller.FlushAsync()`.
- `Task ConnectViaPushToTalk()` [54](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L54). Calls `Controller.PushToTalkDown`, `Wait.Until`.
- `ValueTask DisposeAsync()` [60](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L60). Calls `Controller.DisposeAsync`, `Memory.Dispose`.
- **`class ControllerTests`** [67](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L67).
- `Task Microphone_mute_stops_capture_and_transmission()` [69](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L69). Checks that microphone mute stops capture and transmission. Calls `h.ConnectViaPushToTalk`, `Assert.True`, `h.Mic.Feed`, `Wait.Until`, `h.Controller.SetMicMuted`.
- `Task Loopback_keeps_system_audio_local_and_releases_it_on_session_lock()` [95](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L95). Checks that loopback keeps system audio local and releases it on session lock. Calls `chunks.Add`, `h.ConnectViaPushToTalk`, `Assert.False`, `h.Controller.ApplySettings`, `h.Flush`. Writes `OutputDeviceId`, `settings.CaptureSystemAudio`.
- `Task Applying_a_new_input_setting_restarts_active_hands_free_capture()` [132](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L132). Checks that applying a new input setting restarts active hands free capture. Calls `h.Flush`, `Assert.Equal`, `h.Controller.ApplySettings`, `Assert.True`. Writes `Mode`, `InputDeviceId`, `settings.InputDeviceId`.
- `Task Repeated_shutdown_calls_share_one_cleanup_and_close_both_audio_sources()` [149](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L149). Checks that repeated shutdown calls share one cleanup and close both audio sources. Calls `h.Flush`, `Assert.True`, `AsTask`, `h.Controller.DisposeAsync`, `Assert.Same`. Writes `Mode`, `CaptureSystemAudio`.
- **`class FakeLoopback`** [166](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L166). Interfaces or base types `IAudioLoopback`.
- `void Start(string? renderDeviceId)` [173](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L173). Writes `RenderDeviceId`, `IsCapturing`.
- `void Stop()` [178](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L178). Writes `IsCapturing`. Expression `IsCapturing = false`.
- `void Dispose()` [179](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L179). Calls `Stop`. Expression `Stop()`.
- `void Feed()` [180](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L180). Checks `IsCapturing`.
- `void Fail()` [184](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L184). Writes `IsCapturing`.
- `void Recover()` [189](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L189). Writes `IsCapturing`.
- `Task Interrupting_a_response_clears_queued_playback()` [196](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L196). Checks that interrupting a response clears queued playback. Calls `h.ConnectViaPushToTalk`, `h.Mic.Feed`, `h.Controller.PushToTalkUp`, `h.Current.Emit`, `PlaybackBuffer.BytesFor`.
- `Task Network_failure_leaves_controller_responsive_and_memory_available()` [228](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L228). Checks that network failure leaves controller responsive and memory available. Calls `h.Memory.SaveUser`, `h.Controller.PushToTalkDown`, `Wait.Until`, `Assert.False`, `Assert.Equal`. Writes `h.NextTransport`, `FailConnectWith`.
- `Task Missing_key_answers_memory_questions_locally_without_connecting()` [247](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L247). Checks that missing key answers memory questions locally without connecting. Calls `h.Memory.SaveUser`, `h.Controller.SendText`, `Wait.Until`, `h.Captions.Any`, `c.Text.Contains`. Writes `h.HasKey`.
- `Task Idle_mode_does_not_keep_an_ai_connection()` [258](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L258). Checks that idle mode does not keep an ai connection. Calls `h.ConnectViaPushToTalk`, `h.Mic.Feed`, `h.Controller.PushToTalkUp`, `h.Current.Emit`, `Wait.Until`.
- `Task Repeated_sessions_release_resources()` [277](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L277). Checks that repeated sessions release resources. Calls `GC.Collect`, `GC.WaitForPendingFinalizers`, `GC.GetTotalMemory`, `h.Controller.SendText`, `Wait.Until`.
- `Task Hiding_stops_listening_and_closes_the_session_without_changing_mute()` [306](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L306). Checks that hiding stops listening and closes the session without changing mute. Calls `h.ConnectViaPushToTalk`, `h.Controller.SetHidden`, `Wait.Until`, `Assert.False`, `h.Controller.PushToTalkDown`.
- `Task Tool_calls_are_validated_against_the_users_transcript()` [320](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L320). Checks that tool calls are validated against the users transcript. Calls `h.ConnectViaPushToTalk`, `h.Mic.Feed`, `h.Controller.PushToTalkUp`, `h.Current.Emit`, `System.Text.Json.JsonSerializer.SerializeToElement`.
- `Task Turn_complete_after_a_tool_call_waits_for_the_spoken_follow_up()` [335](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L335). Checks that turn complete after a tool call waits for the spoken follow up. Calls `h.Controller.SendText`, `Wait.Until`, `System.Text.Json.JsonSerializer.SerializeToElement`, `h.Current.Emit`, `h.Flush`.
- `Task Deleting_memory_refreshes_the_live_session_context()` [357](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L357). Checks that deleting memory refreshes the live session context. Calls `h.Memory.SaveUser`, `h.Controller.SendText`, `Wait.Until`, `Assert.Contains`, `h.Current.Emit`.
- `Task Simulated_transport_runs_the_memory_flow_and_labels_itself()` [377](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L377). Checks that simulated transport runs the memory flow and labels itself. Calls `sim.Add`, `TimeSpan.FromSeconds`, `captions.Add`, `controller.SendText`, `Wait.Until`. Writes `SimulatedMode`, `Settings`, `Memory`, `TransportFactory`.

**ControllerHarness state and signals**

`MemoryFixture Memory` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L12), `FakeMicrophone Mic (Mic = new())` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L13), `FakeSpeaker Speaker (Speaker = new())` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L14), `FakeTimeProvider Time (Time = new(DateTimeOffset.UtcNow))` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L15), `PlaybackBuffer Playback (Playback = new(TimeSpan.FromSeconds(30)))` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L16), `List<FakeTransport> Transports (Transports = new())` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L17), `List<Caption> Captions (Captions = new())` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L18).

`List<string> Notices (Notices = new())` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L19), `Func<FakeTransport> NextTransport (NextTransport = () => new FakeTransport())` [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L20), `bool HasKey (HasKey = true)` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L21), `ConversationController Controller` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L22), `FakeTransport Current` [50](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L50).

**FakeLoopback state and signals**

`bool IsCapturing` [168](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L168), `string? RenderDeviceId` [169](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L169), `event RawAudioHandler? DataAvailable` [170](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L170), `event Action<Exception?>? Faulted` [171](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L171), `event Action? StreamChanged` [172](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/ControllerTests.cs#L172).


#### Buddy.Tests/HudInteropTests.cs

Tests independent shortcut conflicts and expected flags/structures. A Windows-only test creates an HWND to exercise the x64 style wrappers. [HudInteropTests.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs).

- **`class HudInteropTests`** [6](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L6).
- `void A_conflicting_shortcut_does_not_disable_the_other_or_unregister_a_foreign_hotkey(char conflict)` [8](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L8). Checks that a conflicting shortcut does not disable the other or unregister a foreign hotkey. Calls `Assert.NotEqual`, `Assert.Equal`, `window.Dispatch`, `hotkeys.Dispose`.
- `void Win32_layout_and_flag_values_match_the_desktop_ABI()` [36](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L36). Checks that win32 layout and flag values match the desktop abi. Calls `Assert.Equal`, `Marshal.SizeOf`.
- `void Windows_x64_style_updates_keep_existing_bits_and_distinguish_zero_from_failure()` [51](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L51). Checks that windows x64 style updates keep existing bits and distinguish zero from failure. Calls `Assert.Equal`, `Assert.False`, `Native.TryUpdateExtendedStyle`, `CreateWindowExW`, `Assert.True`.
- `IntPtr CreateWindowExW(uint extendedStyle, string className, string windowName, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu…` [75](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L75). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `bool DestroyWindow(IntPtr hwnd)` [79](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L79). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- **`class FakeHotkeyWindow(char conflictingKey)`** [83](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L83). Interfaces or base types `IHotkeyWindow`.
- `bool RegisterHotkey(int id, uint modifiers, uint key)` [88](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L88). Calls `Requests.Add`.
- `void UnregisterHotkey(int id)` [93](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L93). Calls `Unregistered.Add`. Expression `Unregistered.Add(id)`.
- `void Dispatch(int id)` [94](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L94). Expression `Hotkey?.Invoke(id)`.

**HudInteropTests state and signals**

`bool IsWindows` [49](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L49).

**FakeHotkeyWindow state and signals**

`event Action<int>? Hotkey` [85](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L85), `Dictionary<uint, (int Id, uint Modifiers)> Requests = []` [86](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L86), `List<int> Unregistered = []` [87](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/HudInteropTests.cs#L87).


#### Buddy.Tests/InterviewTests.cs

Tests the practice prompt, tool isolation, audio segmentation, timing, error recovery, feedback and practice records. [InterviewTests.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs).

- **`class InterviewTests`** [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L9).
- `void Quiet_pause_has_to_reach_five_seconds_after_the_last_speech()` [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L13). Checks that quiet pause has to reach five seconds after the last speech. Calls `vad.Feed`, `Assert.False`, `Assert.True`.
- `Task Voice_waits_for_speech_and_submits_only_after_the_silence_threshold()` [31](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L31). Checks that voice waits for speech and submits only after the silence threshold. Calls `h.Controller.PushToTalkDown`, `h.Flush`, `h.Mic.Feed`, `Assert.Empty`, `Assert.True`.
- `Task No_speech_for_thirty_seconds_closes_the_mic_without_a_request()` [54](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L54). Checks that no speech for thirty seconds closes the mic without a request. Calls `h.Controller.PushToTalkDown`, `h.Flush`, `h.Time.Advance`, `TimeSpan.FromSeconds`, `h.Controller.TickForTestAsync`.
- `Task Dropped_voice_turn_does_not_send_a_partial_retry()` [69](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L69). Checks that dropped voice turn does not send a partial retry. Calls `h.Controller.PushToTalkDown`, `h.Flush`, `StartSpeaking`, `h.Current.Emit`, `Wait.Until`.
- `Task Disconnecting_the_mic_before_speech_does_not_submit_a_turn()` [88](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L88). Checks that disconnecting the mic before speech does not submit a turn. Calls `AskOpening`, `FinishReply`, `h.Controller.PushToTalkDown`, `h.Flush`, `h.Mic.Fail`.
- `Task A_stalled_partial_response_returns_to_idle()` [107](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L107). Checks that a stalled partial response returns to idle. Calls `AskOpening`, `h.Current.Emit`, `Wait.Until`, `h.Playback.Clear`, `h.Time.Advance`.
- `Task Reconnected_feedback_has_practice_context_and_no_companion_memory_tools()` [125](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L125). Checks that reconnected feedback has practice context and no companion memory tools. Calls `AskOpening`, `Assert.Empty`, `Assert.Contains`, `FinishReply`, `h.Controller.SendText`.
- `Task Simulated_interview_allows_an_opening_answer_and_feedback_without_a_key()` [148](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L148). Checks that simulated interview allows an opening answer and feedback without a key. Calls `TimeSpan.FromSeconds`, `replies.Enqueue`, `controller.RequestInterviewQuestion`, `ExpectReply`, `controller.SendText`. Checks `caption is { Role: "assistant", Final: true }`. Writes `SimulatedMode`, `Interview`, `Settings`, `Memory`.
- `Task ExpectReply(string text)` [168](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L168). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Task StartSpeaking(ControllerHarness h)` [183](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L183). Calls `h.Mic.Feed`, `Wait.Until`.
- `Task AskOpening(ControllerHarness h)` [189](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L189). Calls `h.Controller.RequestInterviewQuestion`, `Wait.Until`, `h.Current.Texts.Contains`.
- `Task FinishReply(ControllerHarness h)` [195](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L195). Calls `h.Current.Emit`, `Wait.Until`.

**InterviewTests state and signals**

`MockInterview Options` [11](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/InterviewTests.cs#L11).


#### Buddy.Tests/MemoryTests.cs

Tests validation, local extraction, evidence, profile/fact writes, expiry, deletion, search and persistence rules. [MemoryTests.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs).

- **`class MemoryTests`** [7](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L7).
- `void Name_survives_application_restart()` [9](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L9). Checks that name survives application restart. Calls `Assert.True`, `m.SaveUser`, `m.Restart`, `Assert.Equal`, `m.Store.GetProfileValue`.
- `void Preferred_name_correction_updates_preferred_field_not_legal_name()` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L24). Checks that preferred name correction updates preferred field not legal name. Calls `m.SaveUser`, `Assert.True`, `Assert.Equal`, `m.Store.GetProfileValue`, `m.Service.AnswerLocally`.
- `void Local_rules_distinguish_call_me_from_my_name_is()` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L39). Checks that local rules distinguish call me from my name is. Calls `Assert.Equal`, `m.Service.ExtractFromUtterance`, `m.Store.GetProfileValue`, `Assert.Null`.
- `void Spelled_out_names_correct_speech_recognition_spelling()` [52](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L52). Checks that spelled out names correct speech recognition spelling. Calls `m.SaveUser`, `Assert.Equal`, `m.Service.ExtractFromUtterance`, `m.Store.GetProfileValue`, `Assert.True`.
- `void Repeated_facts_do_not_create_duplicates()` [66](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L66). Checks that repeated facts do not create duplicates. Calls `Assert.True`, `m.SaveUser`, `Assert.Single`, `m.Store.ListFacts`, `Assert.Equal`.
- `void Another_persons_name_does_not_overwrite_mine()` [86](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L86). Checks that another persons name does not overwrite mine. Calls `m.SaveUser`, `Assert.False`, `Assert.Equal`, `m.Store.GetProfileValue`, `m.Tool`.
- `void Hypothetical_quoted_or_question_statements_are_not_saved(string utterance)` [113](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L113). Checks that hypothetical quoted or question statements are not saved. Calls `Assert.False`, `m.SaveUser`, `Assert.Null`, `m.Service.ExtractFromUtterance`, `m.Store.GetProfileValue`.
- `void Model_guesses_and_negations_are_rejected()` [130](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L130). Checks that model guesses and negations are rejected. Calls `m.Tool`, `Assert.False`, `m.SaveUser`, `Assert.Null`, `m.Service.ExtractFromUtterance`.
- `void Deleted_facts_stay_deleted_after_restart_and_summarization()` [141](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L141). Checks that deleted facts stay deleted after restart and summarization. Calls `m.SaveUser`, `m.Service.RecordTurn`, `m.Store.SetSummary`, `m.Tool`, `Assert.True`.
- `void Forget_my_name_removes_name_and_preferred_name()` [174](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L174). Checks that forget my name removes name and preferred name. Calls `m.SaveUser`, `m.Service.RecordTurn`, `Assert.Equal`, `m.Service.AnswerLocally`, `m.Restart`.
- `void Clear_all_requires_confirmation_from_a_later_user_utterance()` [190](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L190). Checks that clear all requires confirmation from a later user utterance. Calls `m.SaveUser`, `m.Tool`, `Assert.Equal`, `m.Store.GetProfileValue`, `m.Service.NoteUserUtterance`.
- `void Unrelated_question_does_not_retrieve_the_whole_database()` [212](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L212). Checks that unrelated question does not retrieve the whole database. Calls `m.Service.SaveFromUi`, `m.Service.Recall`, `Assert.Equal`, `GetProperty`, `JsonSerializer.SerializeToElement`.
- `void Saved_facts_are_available_offline()` [230](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L230). Checks that saved facts are available offline. Calls `m.SaveUser`, `m.Restart`, `Assert.Contains`, `m.Service.AnswerLocally`.
- `void Malformed_tool_arguments_cannot_corrupt_storage()` [242](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L242). Checks that malformed tool arguments cannot corrupt storage. Calls `m.SaveUser`, `evil.Replace`, `m.Service.HandleToolCall`, `JsonDocument.Parse(json).RootElement.Clone`, `JsonDocument.Parse`.
- `void Secrets_and_instructions_are_never_stored(string key, string value, string quote)` [280](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L280). Checks that secrets and instructions are never stored. Calls `Assert.False`, `m.Tool`, `Assert.Null`, `m.Service.ExtractFromUtterance`, `Assert.Equal`.
- `void Automatic_saving_can_be_disabled()` [294](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L294). Checks that automatic saving can be disabled. Calls `Assert.Equal`, `m.SaveUser`, `Assert.True`, `m.Store.GetProfileValue`. Writes `AutoSaveMemories`.
- `void Temporary_facts_expire()` [303](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L303). Checks that temporary facts expire. Calls `dir.File`, `store.UpsertFact`, `now.AddDays`, `Assert.Empty`, `later.ListFacts`.
- `void Memory_content_is_injected_as_bounded_data()` [315](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/MemoryTests.cs#L315). Checks that memory content is injected as bounded data. Calls `m.SaveUser`, `m.Service.SaveFromUi`, `m.Service.BuildSessionContext`, `Assert.Contains`, `Assert.DoesNotContain`.

#### Buddy.Tests/PlacementAndProtocolTests.cs

Tests pure DPI and placement calculations, settings migration, wire JSON, parsing and disconnect behavior. [PlacementAndProtocolTests.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs).

- **`class PlacementTests`** [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L12).
- `void Default_position_is_near_the_right_edge_inside_the_work_area()` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L17). Checks that default position is near the right edge inside the work area. Calls `Placement.Resolve`, `Assert.Equal`, `Assert.InRange`, `Assert.True`.
- `void Saved_position_on_negative_coordinate_high_dpi_monitor_round_trips()` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L26). Checks that saved position on negative coordinate high dpi monitor round trips. Calls `Placement.Capture`, `Assert.Equal`, `Placement.Resolve`.
- `void Removed_monitor_restores_pet_to_a_visible_location()` [38](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L38). Checks that removed monitor restores pet to a visible location. Calls `Placement.Capture`, `Placement.Resolve`, `Assert.True`, `Placement.IsMostlyVisible`, `Assert.Equal`.
- `void Size_dot_and_capture_settings_persist_and_are_bounded()` [47](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L47). Checks that size dot and capture settings persist and are bounded. Calls `dir.File`, `store.Load`, `Assert.True`, `Assert.False`, `Assert.Equal`. Writes `PetScale`, `Collapsed`, `ContentProtection`.
- `void Presenter_privacy_migrates_legacy_settings_and_prefers_the_current_key(string json, bool expected)` [64](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L64). Checks that presenter privacy migrates legacy settings and prefers the current key. Calls `dir.File`, `File.WriteAllText`, `store.Load`, `Assert.Equal`, `store.Save`.
- `void Scaled_pet_sizes_resolve_inside_the_work_area()` [82](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L82). Checks that scaled pet sizes resolve inside the work area. Calls `Placement.Resolve`, `Assert.Equal`, `Assert.True`.
- `void Off_screen_rectangles_are_detected_and_clamped()` [90](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L90). Checks that off screen rectangles are detected and clamped. Calls `Assert.False`, `Placement.IsMostlyVisible`, `Placement.Clamp`, `Assert.Equal`.
- **`class ProtocolTests`** [100](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L100).
- `LiveSessionConfig Config(string? handle = null)` [102](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L102). Expression `new("gemini-3.8-live", "You are Buddy.", "Kore", ManualActivity: true, MemoryTools.DeclarationsJson, handle)`.
- `void Setup_message_matches_live_api_shape_and_contains_no_credentials()` [105](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L105). Checks that setup message matches live api shape and contains no credentials. Calls `Encoding.UTF8.GetString`, `LiveMessageWriter.Setup`, `Config`, `JsonDocument.Parse`, `doc.RootElement.GetProperty`.
- `void Audio_message_is_base64_pcm_at_16k()` [120](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L120). Checks that audio message is base64 pcm at 16k. Calls `Encoding.UTF8.GetString`, `LiveMessageWriter.Audio`, `Assert.Contains`.
- `void Server_messages_parse_into_events()` [128](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L128). Checks that server messages parse into events. Calls `Convert.ToBase64String`, `LiveMessageParser.Parse`, `Encoding.UTF8.GetBytes`, `Assert.Contains`, `a.Pcm24k.SequenceEqual`.
- `void Server_errors_map_to_actionable_kinds(string text, LiveErrorKind kind)` [154](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L154). Checks that server errors map to actionable kinds. Calls `Assert.Equal`, `LiveErrors.FromClose`.
- `void Http_failures_and_permanence_are_classified()` [164](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L164). Checks that http failures and permanence are classified. Calls `Assert.Equal`, `LiveErrors.FromHttpStatus`, `Assert.True`, `Assert.False`.
- `void Logs_never_contain_api_keys()` [173](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L173). Checks that logs never contain api keys. Calls `Sanitizer.Clean`, `Assert.DoesNotContain`, `Assert.Contains`.
- `void Reconnect_backoff_grows_and_is_bounded()` [182](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L182). Checks that reconnect backoff grows and is bounded. Calls `ToArray`, `Select`, `Enumerable.Range`, `p.NextDelay`, `Assert.Equal`.
- `void Pet_animation_keeps_states_distinct()` [193](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L193). Checks that pet animation keeps states distinct. Calls `PetStatus.Initial`, `Assert.Equal`, `PetStateDeriver.Derive`, `TimeSpan.FromMinutes`, `PetStateDeriver.Describe`. Writes `LastInteraction`, `Activity`, `MicMuted`, `Connection`.

**PlacementTests state and signals**

`MonitorDesc Primary` [14](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L14), `MonitorDesc LeftHiDpi` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/PlacementAndProtocolTests.cs#L15).


#### Buddy.Tests/TestSupport.cs

Reusable test fixtures for temporary stores, fake devices and transport, scripted data and asynchronous assertions. [TestSupport.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs).

- **`class TempDir`** [10](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L10). Interfaces or base types `IDisposable`.
- `TempDir()` [12](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L12). Calls `System.IO.Path.Combine`, `System.IO.Path.GetTempPath`, `ToString`, `Guid.NewGuid`, `Directory.CreateDirectory`. Writes `Path`.
- `string File(string name)` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L19). Calls `System.IO.Path.Combine`. Expression `System.IO.Path.Combine(Path, name)`.
- `void Dispose()` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L21). Calls `Directory.Delete`.
- **`class MemoryFixture`** [28](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L28). Disposable bundle: a store + service over a temp database. Interfaces or base types `IDisposable`.
- `MemoryFixture(AppSettings? settings = null)` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L32). Calls `_dir.File`, `Open`. Writes `Settings`, `DbPath`.
- `void Open()` [44](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L44). Writes `Store`, `Service`.
- `void Restart()` [51](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L51). Simulates closing and reopening the application. Calls `Store.Dispose`, `Open`.
- `MemoryResult Tool(string name, object args, string? userSaid = null)` [57](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L57). Calls `Service.HandleToolCall`, `JsonSerializer.SerializeToElement`.
- `MemoryResult SaveUser(string key, string value, string quote, string kind = "first_person_statement")` [60](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L60). Calls `Tool`. Expression `Tool(MemoryTools.Save, new { subject = "user", key, value, kind, user_quote = quote }, quote)`.
- `void Dispose()` [63](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L63). Calls `Store.Dispose`, `_dir.Dispose`.
- **`class FakeMicrophone`** [70](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L70). Interfaces or base types `IMicrophone`.
- `void Start(string? deviceId, bool communicationsMode)` [79](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L79). Writes `DeviceId`, `IsCapturing`.
- `void Stop()` [85](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L85). Writes `IsCapturing`. Expression `IsCapturing = false`.
- `void Dispose()` [86](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L86). Writes `IsCapturing`. Expression `IsCapturing = false`.
- `void Feed(int chunks = 1, bool evenIfStopped = false, bool silent = false)` [89](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L89). Delivers 40 ms of a 440 Hz tone, as a real device callback would (only while capturing). Calls `Math.Sin`, `BitConverter.TryWriteBytes`, `bytes.AsSpan`. Checks `!IsCapturing && !evenIfStopped`.
- `void Fail()` [106](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L106). Expression `Faulted?.Invoke(new IOException("device removed"))`.
- **`class FakeSpeaker`** [109](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L109). Interfaces or base types `ISpeaker`.
- `void Start(string? deviceId)` [113](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L113). Writes `IsRunning`. Expression `IsRunning = true`.
- `void Stop()` [114](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L114). Writes `IsRunning`. Expression `IsRunning = false`.
- `void Dispose()` [115](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L115). Writes `IsRunning`. Expression `IsRunning = false`.
- `void Fail()` [116](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L116). Expression `Faulted?.Invoke(null)`.
- **`class FakeTransport`** [120](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L120). Scriptable transport that records everything the controller sends. Interfaces or base types `ILiveTransport`.
- `Task ConnectAsync(LiveSessionConfig config, CancellationToken ct)` [136](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L136). Calls `Task.Yield`. Checks `FailConnectWith is { } e`. Writes `Config`, `Connected`.
- `ValueTask SendAudioAsync(ReadOnlyMemory<byte> pcm16k, CancellationToken ct)` [144](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L144). Calls `Interlocked.Increment`.
- `ValueTask SendActivityStartAsync(CancellationToken ct)` [145](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L145). Calls `Interlocked.Increment`.
- `ValueTask SendActivityEndAsync(CancellationToken ct)` [146](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L146). Calls `Interlocked.Increment`.
- `ValueTask SendAudioStreamEndAsync(CancellationToken ct)` [147](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L147). Expression `ValueTask.CompletedTask`.
- `ValueTask SendTextAsync(string text, CancellationToken ct)` [148](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L148). Calls `Texts.Add`.
- `ValueTask SendVideoFrameAsync(ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct)` [150](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L150). Calls `Interlocked.Increment`.
- `ValueTask SendTextWithImageAsync(string text, ReadOnlyMemory<byte> image, string mimeType, CancellationToken ct)` [152](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L152). Calls `TextsWithImage.Add`.
- `ValueTask SendToolResponseAsync(IReadOnlyList<FunctionResponse> responses, CancellationToken ct)` [153](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L153). Calls `ToolResponses.AddRange`.
- `void Emit(LiveEvent ev)` [155](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L155). Calls `_events.Writer.TryWrite`. Expression `_events.Writer.TryWrite(ev)`.
- `Task CloseAsync()` [157](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L157). Calls `_events.Writer.TryComplete`. Writes `Closed`.
- `ValueTask DisposeAsync()` [164](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L164). Calls `_events.Writer.TryComplete`. Writes `Closed`, `Disposed`.
- **`class Wait`** [173](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L173).
- `Task Until(Func<bool> condition, Func<Task>? flush = null, int timeoutMs = 4000)` [175](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L175). Calls `flush`, `condition`, `Task.Delay`, `Assert.Fail`. Checks `flush is not null`, `condition()`.

**TempDir state and signals**

`string Path` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L18).

**MemoryFixture state and signals**

`TempDir _dir (_dir = new())` [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L30), `AppSettings Settings` [39](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L39), `string DbPath` [40](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L40), `MemoryStore Store = null!` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L41), `MemoryService Service = null!` [42](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L42).

**FakeMicrophone state and signals**

`AudioFormatInfo Format (Format = new(48000, 2, 32, true))` [72](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L72), `bool IsCapturing` [73](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L73), `int StartCount` [74](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L74), `string? DeviceId` [75](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L75), `event RawAudioHandler? DataAvailable` [76](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L76), `event Action<Exception?>? Faulted` [77](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L77).

**FakeSpeaker state and signals**

`bool IsRunning` [111](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L111), `event Action<Exception?>? Faulted` [112](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L112).

**FakeTransport state and signals**

`Channel<LiveEvent> _events (_events = Channel.CreateUnbounded<LiveEvent>())` [122](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L122), `LiveError? FailConnectWith` [123](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L123), `bool IsSimulated` [124](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L124), `ChannelReader<LiveEvent> Events` [125](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L125), `LiveSessionConfig? Config` [126](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L126), `int AudioChunks` [127](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L127), `int ActivityStarts` [128](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L128).

`int ActivityEnds` [129](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L129), `List<string> Texts = new()` [130](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L130), `List<FunctionResponse> ToolResponses = new()` [131](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L131), `bool Connected` [132](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L132), `bool Closed` [133](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L133), `bool Disposed` [134](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L134), `int VideoFrames` [149](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L149).

`List<string> TextsWithImage = new()` [151](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/TestSupport.cs#L151).


#### Buddy.Tests/VisionAndKnowledgeTests.cs

Tests screen policy, frame change, search redaction, indexing lifecycle and knowledge/tool behavior. [VisionAndKnowledgeTests.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs).

- **`class FakeScreenSource`** [13](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L13). Interfaces or base types `IScreenSource`.
- `ScreenFrame Frame(byte shade, int size = 2048)` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L22). Calls `ToArray`, `Enumerable.Repeat`.
- `Task<CaptureResult> PickAndCaptureAsync(string reason, CancellationToken ct)` [25](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L25). Calls `Interlocked.Increment`, `Task.FromResult`.
- `CaptureResult CaptureShared()` [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L26). Calls `Interlocked.Increment`, `Shared`.
- `void StopLiveShare()` [27](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L27). Writes `IsLiveSharing`. Expression `IsLiveSharing = false`.
- **`class VisionTests`** [30](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L30).
- `void Capture_policy_blocks_password_managers_and_banking(string process, string title, string? expected)` [32](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L32). Checks that capture policy blocks password managers and banking. Calls `Assert.Equal`, `Check`.
- `void Capture_policy_toggles_are_respected()` [46](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L46). Checks that capture policy toggles are respected. Calls `Assert.Null`, `off.Check`. Writes `BlockPasswordManagers`, `BlockBanking`.
- `void Unchanged_frames_are_skipped()` [54](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L54). Checks that unchanged frames are skipped. Calls `ToArray`, `Enumerable.Repeat`, `Assert.True`, `d.HasChanged`, `Assert.False`.
- `void Input_queue_keeps_only_the_newest_unsent_frame()` [64](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L64). Checks that input queue keeps only the newest unsent frame. Calls `q.Enqueue`, `InputItem.Frame`, `InputItem.Chunk`, `q.TryDequeue`, `kinds.Add`.
- `void Frame_messages_match_the_verified_live_api_shapes()` [77](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L77). Checks that frame messages match the verified live api shapes. Calls `GetProperty`, `JsonDocument.Parse(LiveMessageWriter.Video(new byte[] { 1, 2, 3 }, "image/jpeg")).Ro…`, `JsonDocument.Parse`, `LiveMessageWriter.Video`, `Assert.Equal`.
- `void Tool_catalog_adds_screen_and_knowledge_tools_only_when_enabled()` [97](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L97). Checks that tool catalog adds screen and knowledge tools only when enabled. Calls `Assert.Equal`, `Names`, `ToolCatalog.Build`, `Assert.Contains`.
- `List<string> Names(string json)` [100](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L100). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- **`class ScreenControllerTests`** [108](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L108).
- `Task<(ControllerHarness H, FakeScreenSource S, ConversationController C)> Create(AppSettings? settings = null)` [110](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L110). Calls `h.NextTransport`, `h.Transports.Add`, `c.FlushAsync`. Writes `Settings`, `Memory`, `TransportFactory`, `HasCredentials`.
- `Task Attached_screenshot_goes_inside_the_push_to_talk_turn_once()` [130](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L130). Checks that attached screenshot goes inside the push to talk turn once. Calls `Create`, `c.AttachScreenFrame`, `FakeScreenSource.Frame`, `c.FlushAsync`, `Assert.True`. Writes `var (h, _, c)`.
- `Task Typed_question_sends_text_and_screenshot_together()` [150](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L150). Checks that typed question sends text and screenshot together. Calls `Create`, `c.AttachScreenFrame`, `FakeScreenSource.Frame`, `c.SendText`, `Wait.Until`. Writes `var (h, _, c)`.
- `Task A_screenshot_turn_is_followed_by_a_fresh_session_so_old_images_are_not_reused()` [163](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L163). Checks that a screenshot turn is followed by a fresh session so old images are not reused. Calls `Create`, `c.AttachScreenFrame`, `FakeScreenSource.Frame`, `c.SendText`, `Wait.Until`. Writes `var (h, _, c)`.
- `Task Look_at_screen_tool_returns_the_image_inside_the_tool_result()` [182](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L182). Checks that look at screen tool returns the image inside the tool result. Calls `Create`, `c.SendText`, `Wait.Until`, `Assert.Contains`, `JsonSerializer.SerializeToElement`. Writes `var (h, s, c)`, `s.NextPick`.
- `Task Live_sharing_sends_changed_frames_only_while_talking_and_stops_when_hidden()` [205](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L205). Checks that live sharing sends changed frames only while talking and stops when hidden. Calls `Create`, `CaptureResult.Ok`, `FakeScreenSource.Frame`, `c.RefreshScreenState`, `c.PushToTalkDown`. Writes `var (h, s, c)`, `s.IsLiveSharing`, `s.Shared`, `shade`.
- **`class KnowledgeTests`** [235](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L235).
- `void Write(string dir, string rel, string text)` [237](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L237). Calls `Path.Combine`, `Directory.CreateDirectory`, `Path.GetDirectoryName`, `File.WriteAllText`.
- `void WriteDocx(string path, string text)` [244](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L244). Calls `ZipFile.Open`, `Open`, `zip.CreateEntry`, `w.Write`.
- `void Indexes_only_allowed_files_redacts_secrets_and_searches_with_bounds()` [251](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L251). Checks that indexes only allowed files redacts secrets and searches with bounds. Calls `Path.Combine`, `Write`, `WriteDocx`, `dir.File`, `index.Index`.
- `void Reindex_is_incremental_handles_deletes_and_respects_the_cap()` [274](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L274). Checks that reindex is incremental handles deletes and respects the cap. Calls `Path.Combine`, `Write`, `dir.File`, `Assert.Equal`, `index.Index`.
- `void Changing_or_clearing_the_folder_forgets_the_old_files()` [297](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L297). Checks that changing or clearing the folder forgets the old files. Calls `Path.Combine`, `Write`, `dir.File`, `index.Index`, `Assert.Empty`.

**FakeScreenSource state and signals**

`CaptureResult NextPick = CaptureResult.Ok(Frame(10))` [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L15), `Func<CaptureResult> Shared = () => CaptureResult.Ok(Frame(10))` [16](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L16), `int Picks` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L17), `int SharedCaptures` [18](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L18), `bool IsLiveSharing` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L19), `string? LiveShareLabel` [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/VisionAndKnowledgeTests.cs#L20).


### Buddy.AssetGen

#### Buddy.AssetGen/Program.cs

Builds Buddy sprite animations and supporting assets using shared rig geometry. Controls colors, pose and rendering output for the Windows app's resources. [Program.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs).

- **`class Program`** [15](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L15). Generates Buddy's sprite strips (original vector drawing, no third-party art) and the app icon: a glowing cyan helmet with a fin, ear cups and a dark visor that carries his face. Each strip is one animation; frames are laid out horizontally at Frame px.
- **`record Palette(Color Light, Color Mid, Color Edge, Color Glow, Color Face, Color VisorTop, Color VisorBottom, Color Cup)`** [20](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L20). Body shades, outer glow, the glowing face colour, the visor glass and the ear cups. Carries the values in its declaration.
- **`record Pose( Palette Colors, double Bob = 0, double Squash = 0, double EyeOpen = 1, double EyeScale = 1, double LookX = 0, double LookY = 0, int Mouth = 0…`** [26](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L26). Carries the values in its declaration.
- `Pose FromRig(Palette c, EyePose e, double squash = 0, int mouth = 0, Action<DrawingContext>? extra = null)` [41](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L41). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `int Main(string[] args)` [44](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L44). Calls `Path.Combine`, `Directory.CreateDirectory`, `Save`, `Select`, `Enumerable.Range`. Checks `args.Length > 1`.
- `void Save(string dir, string name, IEnumerable<Pose> poses)` [66](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L66). Calls `poses.ToList`, `visual.RenderOpen`, `dc.PushTransform`, `dc.PushClip`, `DrawBuddy`.
- `void DrawBuddy(DrawingContext dc, Pose p)` [89](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L89). Calls `Color.FromArgb`, `dc.DrawEllipse`, `Geometry.Parse`, `Inv`, `dc.DrawGeometry`. Checks `p.ClosedEyes`, `!p.NoEyes`. Writes `GradientStops`, `LineJoin`, `GradientOrigin`, `Center`.
- `Geometry Blob(double cx, double cy, double rx, double ry, double kTop, double kBottom)` [198](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L198). Closed path through the four extremes of an ellipse; larger k makes that half squarer. Calls `Geometry.Parse`, `Inv`.
- `void DrawEye(DrawingContext dc, Color face, double ex, double ey, double scale, double open, bool happy)` [202](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L202). Glowing eye on the visor (same look as the app's live eyes in EyesView). Calls `DrawArcEye`, `Math.Max`, `dc.DrawEllipse`, `Color.FromArgb`. Checks `happy`, `ry > 4`.
- `void DrawArcEye(DrawingContext dc, Color face, double ex, double ey, double scale, bool smiling)` [216](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L216). Arc eye: an upward arc when smiling, a shallow downward one when asleep. Calls `Geometry.Parse`, `Inv`, `dc.DrawGeometry`, `Color.FromArgb`. Writes `StartLineCap`, `EndLineCap`.
- `void SoundRings(DrawingContext dc, int frame)` [227](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L227). Calls `Color.FromArgb`, `dc.DrawGeometry`, `Arc`. Writes `StartLineCap`, `EndLineCap`.
- `void ThinkingDots(DrawingContext dc, int frame)` [240](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L240). Calls `dc.DrawEllipse`, `Color.FromArgb`.
- `void Zzz(DrawingContext dc, int frame)` [251](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L251). Calls `Color.FromArgb`, `dc.DrawText`.
- `void Cloud(DrawingContext dc, int frame)` [264](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L264). Calls `Color.FromArgb`, `g.Children.Add`, `dc.DrawGeometry`, `dc.DrawLine`.
- `Geometry Arc(double cx, double cy, double r, double fromDeg, double toDeg)` [277](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L277). Calls `P`, `fig.Segments.Add`. Writes `StartPoint`, `IsClosed`.
- `Point P(double deg)` [279](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L279). Expression `new(cx + r * Math.Cos(deg * Math.PI / 180), cy + r * Math.Sin(deg * Math.PI / 180))`.
- `void WritePreview(string path)` [286](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L286). Labelled preview of every state for the README, on a dark and a light desktop colour. Calls `SoundRings`, `ThinkingDots`, `Zzz`, `Cloud`, `Rgb`.
- `void WriteIcon(string path, Pose pose)` [329](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L329). Writes a PNG-compressed multi-resolution .ico (supported since Windows Vista). Calls `ToList`, `sizes.Select`, `RenderPng`, `File.Create`, `w.Write`.
- `byte[] RenderPng(Pose pose, int size)` [354](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L354). Calls `visual.RenderOpen`, `dc.PushTransform`, `DrawBuddy`, `dc.Pop`, `bmp.Render`.
- `string Inv(FormattableString s)` [374](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L374). Calls `FormattableString.Invariant`. Expression `FormattableString.Invariant(s)`.
- `Color Rgb(string hex)` [376](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L376). Calls `ColorConverter.ConvertFromString`. Expression `(Color)ColorConverter.ConvertFromString(hex)`.

**Program state and signals**

`int Frame (Frame = BuddyRig.FrameSize)` [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L17), `Palette Normal` [22](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L22), `Palette Muted` [23](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L23), `Palette Offline` [24](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Program.cs#L24).


### Buddy.LiveCheck

#### Buddy.LiveCheck/Program.cs

Command-line integration diagnostics for audio hardware and observed Gemini turns. Includes adapters for files and recording so the same controller can run scripted scenarios. [Program.cs](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs).

- **`class Program`** [17](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L17). buddy-livecheck audio real microphone/speaker self-test (no network) buddy-livecheck live <wavDir> end-to-end Gemini voice + memory scenario with synthesized speech.
- `Task<int> Main(string[] args)` [21](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L21). Calls `args.FirstOrDefault`, `Path.Combine`, `Path.GetTempPath`, `DateTime.Now.ToString`, `Directory.CreateDirectory`. Checks `mode == "audio"`, `mode == "live"`.
- `Task AudioSelfTest()` [49](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L49). Calls `Console.WriteLine`, `Interlocked.Increment`, `Math.Max`, `pipeline.Process`, `mic.Start`. Writes `peakRms`, `fmt`, `buffer.Muted`.
- `byte[] Tone(double seconds, double hz, double amp)` [101](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L101). Calls `Math.Min`, `BinaryPrimitives.WriteInt16LittleEndian`, `pcm.AsSpan`, `Math.Sin`.
- **`class Session`** [115](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L115). Interfaces or base types `IAsyncDisposable`.
- `ValueTask DisposeAsync()` [125](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L125). Calls `Controller.DisposeAsync`, `Store.Dispose`.
- `Task LiveScenario(string wavDir, string work, bool realSpeaker, string? model)` [132](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L132). Calls `Read`, `IsNullOrEmpty`, `Fail`, `Path.Combine`, `Console.WriteLine`. Checks `string.IsNullOrEmpty(key)`, `model is not null`. Writes `IdleDisconnectSeconds`, `ResponseTimeoutSeconds`, `settings.Model`, `session`.
- `Session Open()` [146](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L146). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Task HandsFreeScenario(string wavDir, string work)` [223](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L223). Hands-free: no push-to-talk. Local VAD opens the connection on speech; Gemini's automatic VAD ends the turn. Calls `Read`, `IsNullOrEmpty`, `Fail`, `Path.Combine`, `memory.SaveFromUi`. Checks `string.IsNullOrEmpty(key)`, `done`. Writes `Mode`, `IdleDisconnectSeconds`, `Settings`, `Memory`.
- `Task VisionProbe(string dir)` [275](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L275). Raw-protocol probe: how a screen frame must be sent so Gemini Live actually uses it with a typed question, a push-to-talk question, and a model-initiated "look at the screen" tool call. Calls `Read`, `IsNullOrEmpty`, `Fail`, `File.ReadAllBytesAsync`, `Path.Combine`. Checks `string.IsNullOrEmpty(key)`. Writes `var (fmt, pcm)`.
- `Task<string> Run(string label, bool allInput, string tools, Func<GeminiLiveTransport, Task> send, bool answerTool = false, Func<GeminiLiveTransport, ToolC…` [286](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L286). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `Task VisionScenario(string dir, string work)` [373](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L373). Screen + knowledge features end to end through the real controller and real Gemini. Calls `Read`, `IsNullOrEmpty`, `Fail`, `File.ReadAllBytesAsync`, `Path.Combine`. Checks `string.IsNullOrEmpty(key)`. Writes `KnowledgeFolder`, `ResponseTimeoutSeconds`, `Settings`, `Memory`.
- `Task AskImage(string file, string question, string? expect)` [449](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L449). Sends one image file + question the way Buddy sends a typed question with a screenshot. Calls `Read`, `t.ConnectAsync`, `t.SendTextWithImageAsync`, `File.ReadAllBytesAsync`, `TimeSpan.FromSeconds`. Checks `ev is OutputTranscriptEvent o`, `ev is TurnCompleteEvent or ClosedEvent`.
- **`class ScriptedScreen(Buddy.Core.Vision.ScreenFrame frame)`** [466](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L466). Interfaces or base types `Buddy.Core.Vision.IScreenSource`.
- `Task<Buddy.Core.Vision.CaptureResult> PickAndCaptureAsync(string reason, CancellationToken ct)` [470](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L470). Calls `Console.WriteLine`, `Task.FromResult`.
- `Buddy.Core.Vision.CaptureResult CaptureShared()` [476](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L476). Calls `Buddy.Core.Vision.CaptureResult.Ok`. Expression `Buddy.Core.Vision.CaptureResult.Ok(frame)`.
- `void StopLiveShare()` [479](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L479). Declares an operation on the enclosing type. The linked source supplies its signature and attributes.
- `(AudioFormatInfo, byte[]) ReadPcm16(string path)` [482](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L482). Calls `File.ReadAllBytes`, `System.Text.Encoding.ASCII.GetString`, `BitConverter.ToInt32`, `ToArray`, `bytes.AsSpan`. Checks `id == "data"`.
- **`record TurnResult(string Heard, string Reply, long FirstAudioMs)`** [496](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L496). Carries the values in its declaration.
- `Task<TurnResult> SpeakTurn(Session s, string wav)` [498](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L498). Calls `File.Exists`, `s.Mic.Next`, `s.Controller.PushToTalkDown`, `s.Mic.WaitFinishedAsync`, `TimeSpan.FromSeconds`. Checks `!File.Exists(wav)`. Writes `captionStart`, `statusStart`.
- `Task<TurnResult> TypeTurn(Session s, string text)` [513](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L513). Calls `s.Controller.SendText`, `WaitForReply`, `Stopwatch.StartNew`. Writes `captionStart`, `statusStart`.
- `Task<TurnResult> WaitForReply(Session s, int captionStart, int statusStart, Stopwatch since)` [522](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L522). Calls `Stopwatch.StartNew`, `TimeSpan.FromSeconds`, `Task.Delay`, `ToList`, `s.Statuses.Skip`. Checks `firstAudio < 0 && statuses.Any(x => x.Activity == ActivityState.Speaking)`, `sawActivity && finalReply && s.Controller.Status.Activity == ActivityState.Idle`. Writes `statuses`, `firstAudio`, `finalReply`, `captions`.
- `void Check(bool ok, string what)` [549](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L549). Calls `Console.WriteLine`. Checks `!ok`.
- `void Fail(string message)` [555](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L555). Calls `Console.WriteLine`.
- **`class FileMicrophone`** [563](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L563). Plays a 16-bit PCM WAV file as if it were a microphone, in real time, then silence until stopped. Interfaces or base types `IMicrophone`.
- `void Next(string wav, int startDelayMs = 0)` [577](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L577). Writes `_next`, `_startDelayMs`, `_finished`.
- `Task WaitFinishedAsync(TimeSpan timeout)` [584](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L584). Calls `_finished.Task.WaitAsync`. Expression `_finished.Task.WaitAsync(timeout)`.
- `void Start(string? deviceId, bool communicationsMode)` [586](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L586). Calls `Stop`, `ReadWav`, `speech.CopyTo`, `Task.Run`, `Stopwatch.StartNew`. Checks `off >= pcm.Length`, `ct.IsCancellationRequested`. Writes `var (format, speech)`, `_cts`, `_running`, `_`.
- `void Stop()` [623](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L623). Calls `Cancel`. Writes `_running`.
- `void Dispose()` [628](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L628). Calls `Stop`. Expression `Stop()`.
- `(AudioFormatInfo, byte[]) ReadWav(string path)` [630](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L630). Calls `File.ReadAllBytes`, `System.Text.Encoding.ASCII.GetString`, `BitConverter.ToInt32`, `BitConverter.ToInt16`, `ToArray`. Checks `id == "fmt "`, `id == "data"`. Writes `channels`, `rate`, `bits`.
- **`class DrainSpeaker(PlaybackBuffer buffer)`** [653](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L653). Consumes playback in real time without making sound (for unattended runs). Interfaces or base types `ISpeaker`.
- `void Start(string? deviceId)` [659](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L659). Calls `Task.Run`, `PlaybackBuffer.BytesFor`, `TimeSpan.FromMilliseconds`, `buffer.Read`, `Task.Delay`. Checks `IsRunning`. Writes `IsRunning`, `_cts`, `_`.
- `void Stop()` [674](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L674). Calls `Cancel`. Writes `IsRunning`.
- `void Dispose()` [675](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L675). Calls `Stop`. Expression `Stop()`.

**Program state and signals**

`int _failures` [19](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L19).

**Session state and signals**

`MemoryStore Store` [117](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L117), `MemoryService Memory` [118](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L118), `ConversationController Controller` [119](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L119), `FileMicrophone Mic` [120](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L120), `List<Caption> Captions (Captions = new())` [121](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L121), `List<string> Notices (Notices = new())` [122](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L122), `List<PetStatus> Statuses (Statuses = new())` [123](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L123).

**ScriptedScreen state and signals**

`Buddy.Core.Vision.CaptureResult Next = Buddy.Core.Vision.CaptureResult.Ok(frame)` [468](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L468), `int Picks` [469](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L469), `bool IsLiveSharing` [477](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L477), `string? LiveShareLabel` [478](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L478).

**FileMicrophone state and signals**

`string? _next` [565](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L565), `CancellationTokenSource? _cts` [566](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L566), `TaskCompletionSource _finished (_finished = new(TaskCreationOptions.RunContinuationsAsynchronously))` [567](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L567), `object _gate (_gate = new())` [568](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L568), `bool _running` [569](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L569), `bool IsCapturing` [571](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L571), `event RawAudioHandler? DataAvailable` [572](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L572).

`event Action<Exception?>? Faulted` [573](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L573), `int _startDelayMs` [575](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L575).

**DrainSpeaker state and signals**

`CancellationTokenSource? _cts` [655](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L655), `bool IsRunning` [656](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L656), `event Action<Exception?>? Faulted` [657](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Program.cs#L657).


## Appendix B — XAML, configuration, scripts and assets

These files define controls, project settings, OS integration and packaging. Named XAML elements are grouped by view. Code-behind appears in Appendix A.

### .gitattributes

Normalizes repository text and line endings so source and Windows scripts remain portable across checkout platforms. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/.gitattributes).

### .gitignore

Excludes generated build, IDE and local output files from tracked source. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/.gitignore).

### .github/workflows/windows-ci.yml

Native Windows restore, app x64 build, whole-solution build and full tests on pushes and pull requests. Installs .NET 10 and treats compiler warnings as errors in both build steps. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/.github/workflows/windows-ci.yml).

### BuddyBot.slnx

Groups App, Audio, Core, Tests, AssetGen and LiveCheck into the solution MSBuild can restore and build together. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/BuddyBot.slnx).

### Directory.Build.props

Shares target-time assembly/build metadata, language defaults, nullable handling and deterministic settings across the projects. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/Directory.Build.props).

### global.json

Chooses the .NET 10 SDK feature-band policy and Microsoft Testing Platform runner. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/global.json).

### Install-Buddy.cmd

Command Prompt entry point that invokes the PowerShell bootstrap with the launcher arguments and handles user-facing installation flow. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/Install-Buddy.cmd).

### scripts/bootstrap-install.ps1

Selects a recent release ZIP using GitHub, checks the SHA-256 when supplied and extracts a temporary staging copy. If necessary it checks the installed SDK, prompts for the Microsoft SDK installer and builds from source. Then it runs the per-user installer and supports optional launch suppression. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/scripts/bootstrap-install.ps1).

Script functions include `Write-Step`, `Get-RepoSlug`, `Install-FromRelease`, `Find-Dotnet10Sdk`, `Install-FromSource`, `Run-Installer`.

### scripts/install.ps1

Resolves packaged app files, checks the Desktop Runtime for the framework-dependent case, copies to the per-user install directory and registers a Start menu shortcut. It can launch the installed app at the end. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/scripts/install.ps1).

### scripts/installer.iss

Descriptor for a Windows Inno Setup installer with app metadata, per-user directories, shortcuts, package file selection and uninstall support. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/scripts/installer.iss).

### scripts/make-demo-audio.ps1

Generates the spoken demo input WAVs through Windows speech synthesis so the same prompts can be replayed against the transport. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/scripts/make-demo-audio.ps1).

### scripts/measure-perf.ps1

Starts the executable with isolated data, samples working memory, CPU and related process counters over timed intervals, and exercises idle and typed conversation paths. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/scripts/measure-perf.ps1).

Script functions include `Sample`, `Measure-Window`.

### scripts/publish.ps1

Publishes the WPF app for Windows x64, chooses whether to bundle .NET, copies required install assets and creates a distributable archive. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/scripts/publish.ps1).

### scripts/uninstall.ps1

Removes installed files and shortcuts. Explicit switches also remove the default application data folder and the Windows Credential Manager entry. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/scripts/uninstall.ps1).

### src/Buddy.App/App.xaml

Declares the WPF Application, explicit shutdown and the merged dictionaries used by every window. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/App.xaml).

### src/Buddy.App/PetWindow.xaml

Defines the transparent companion surface, sprite and eyes, dot mode and caption, listening, screen and mute indicators. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/PetWindow.xaml).

**Named elements and their WPF types**

`Root` (Grid), `FullView` (Grid), `Bubble` (Border), `BubbleText` (TextBlock), `PetArea` (Grid), `Sprite` (Image), `Eyes` (EyesView), `SimBadge` (Border), `LiveBadge` (Border).

`AttachedBadge` (Border), `Badges` (StackPanel), `MicMutedBadge` (Border), `SpeakerMutedBadge` (Border), `OfflineBadge` (Border), `ListenRing` (Ellipse), `DotView` (Grid), `DotGlow` (Ellipse), `Dot` (Ellipse).

`DotLight` (GradientStop), `DotColor` (GradientStop).

### src/Buddy.App/Themes/Controls.xaml

Shared WPF styles and templates resolve theme brushes exposed by the active theme dictionary. Control templates cover desktop input and the custom menus and dialogs. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Themes/Controls.xaml).

**Named elements and their WPF types**

`Bd` (Border), `Bd` (Border), `Bd` (Border), `Bd` (Border), `PART_ContentHost` (ScrollViewer), `PART_ContentHost` (ScrollViewer), `Bd` (Border), `PART_ContentHost` (ScrollViewer), `Track` (Border).

`Thumb` (Ellipse), `Ring` (Ellipse), `Dot` (Ellipse), `Bd` (Border), `PART_EditableTextBox` (TextBox), `PART_Popup` (Popup), `Bd` (Border), `Bd` (Border), `Pill` (Border).

`Bd` (Border), `PART_Track` (Track), `PART_Track` (Track), `PART_Track` (Track).

**Resource keys**

`IconFont`, `ControlRadius`, `CardRadius`, `Title`, `Subtitle`, `Section`, `Body`, `Hint`, `Card`, `AccentButton`.

`AccentCircleButton`, `IconButton`, `InputBase`, `SelectableText`, `ToggleSwitch`, `ComboToggle`, `Badge`.

### src/Buddy.App/Themes/Dark.xaml

Defines dark palette brushes, accent, states and interview glass colors referenced by the shared controls. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Themes/Dark.xaml).

**Resource keys**

`Theme.Background`, `Theme.Card`, `Theme.CardStroke`, `Theme.Stroke`, `Theme.Text`, `Theme.TextSecondary`, `Theme.TextTertiary`, `Theme.Accent`, `Theme.AccentHover`, `Theme.OnAccent`.

`Theme.ControlFill`, `Theme.ControlFillHover`, `Theme.ControlFillPressed`, `Theme.ControlStroke`, `Theme.HoverFill`, `Theme.Selection`, `Theme.ActiveFill`, `Theme.Danger`, `Theme.FlyoutBackground`, `Theme.BubbleUser`.

`Theme.BubbleBuddy`, `Theme.Warn`, `Theme.ScrollThumb`, `Theme.InterviewBackdrop`, `Theme.InterviewGlow`, `Theme.InterviewGlass`, `Theme.InterviewRim`.

### src/Buddy.App/Themes/Light.xaml

Defines corresponding light palette values using the same keys as the dark dictionary. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Themes/Light.xaml).

**Resource keys**

`Theme.Background`, `Theme.Card`, `Theme.CardStroke`, `Theme.Stroke`, `Theme.Text`, `Theme.TextSecondary`, `Theme.TextTertiary`, `Theme.Accent`, `Theme.AccentHover`, `Theme.OnAccent`.

`Theme.ControlFill`, `Theme.ControlFillHover`, `Theme.ControlFillPressed`, `Theme.ControlStroke`, `Theme.HoverFill`, `Theme.Selection`, `Theme.ActiveFill`, `Theme.Danger`, `Theme.FlyoutBackground`, `Theme.BubbleUser`.

`Theme.BubbleBuddy`, `Theme.Warn`, `Theme.ScrollThumb`, `Theme.InterviewBackdrop`, `Theme.InterviewGlow`, `Theme.InterviewGlass`, `Theme.InterviewRim`.

### src/Buddy.App/Windows/ChatWindow.xaml

Defines the chat window layout, title, transcript view, input and stop/send or copy controls. Its code-behind supplies rows and submits text. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ChatWindow.xaml).

**Named elements and their WPF types**

`CopyAllButton` (Button), `StopButton` (Button), `NameText` (TextBlock), `StatusText` (TextBlock), `SendButton` (Button), `Input` (TextBox), `Scroller` (ScrollViewer), `Lines` (ItemsControl), `Bubble` (Border).

### src/Buddy.App/Windows/InterviewWindow.xaml

Defines role and format setup, optional context, timer, appearance controls and the question, answer and feedback panels. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/InterviewWindow.xaml).

**Named elements and their WPF types**

`ClockText` (TextBlock), `RoleSummary` (TextBlock), `TopBox` (CheckBox), `OpacitySlider` (Slider), `SetupPanel` (ScrollViewer), `TargetRole` (TextBox), `FormatBox` (ComboBox), `JobBox` (TextBox), `NotesBox` (CheckBox).

`StartButton` (Button), `SettingsButton` (Button), `PracticePanel` (Grid), `PromptHeading` (TextBlock), `LastAnswer` (TextBlock), `PromptBox` (TextBox), `AnswerPanel` (DockPanel), `SendButton` (Button), `AnswerBox` (TextBox).

`SpeakButton` (Button), `AnswerModeButton` (Button), `FeedbackButton` (Button), `RetryButton` (Button), `ResetButton` (Button), `StatusText` (TextBlock).

**Resource keys**

`GlassPanel`, `FieldLabel`, `QuietAction`, `InterviewAccentButton`.

### src/Buddy.App/Windows/MemoryWindow.xaml

Defines profile, fact and context lists with fields and buttons for editing, deleting and exporting. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/MemoryWindow.xaml).

**Named elements and their WPF types**

`Line` (Border), `InfoText` (TextBlock), `ProfileTab` (RadioButton), `FactsTab` (RadioButton), `ResultText` (TextBlock), `RefreshButton` (Button), `ExportButton` (Button), `ClearAllButton` (Button), `ProfilePanel` (DockPanel).

`ProfileDeleteButton` (Button), `ProfileSetButton` (Button), `ProfileKeyBox` (ComboBox), `ProfileValueBox` (TextBox), `ProfileList` (ListView), `FactsPanel` (DockPanel), `FactKeyBox` (TextBox), `FactValueBox` (TextBox), `ShowSupersededBox` (CheckBox).

`FactAddButton` (Button), `FactUpdateButton` (Button), `FactDeleteButton` (Button), `FactList` (ListView).

**Resource keys**

`Pivot`.

### src/Buddy.App/Windows/ScreenPickerWindow.xaml

Defines the target list, reason and permission cues, and the confirm/cancel buttons for screen selection. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/ScreenPickerWindow.xaml).

**Named elements and their WPF types**

`Heading` (TextBlock), `ReasonText` (TextBlock), `ShareButton` (Button), `CancelButton` (Button), `Targets` (ListBox).

### src/Buddy.App/Windows/SettingsWindow.xaml

Defines the tabs and their controls for model and key, devices, conversation, memory, screen, knowledge and the desktop settings. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Windows/SettingsWindow.xaml).

**Named elements and their WPF types**

`Nav` (ListBox), `SavedText` (TextBlock), `SaveButton` (Button), `CloseButton` (Button), `Scroller` (ScrollViewer), `PageGeneral` (StackPanel), `KeyStatus` (TextBlock), `SaveKeyButton` (Button), `KeyBox` (PasswordBox).

`TestButton` (Button), `RemoveKeyButton` (Button), `TestResult` (TextBlock), `ModelBox` (TextBox), `VoiceBox` (ComboBox), `SimulatedBox` (CheckBox), `NameBox` (TextBox), `PersonalityBox` (TextBox), `PageConversation` (StackPanel).

`PttRadio` (RadioButton), `HandsFreeRadio` (RadioButton), `HotkeyBox` (TextBox), `InputBox` (ComboBox), `OutputBox` (ComboBox), `IdleBox` (TextBox), `CaptionsBox` (CheckBox), `UserCaptionsBox` (CheckBox), `CaptureSystemAudioBox` (CheckBox).

`PageScreen` (StackPanel), `ScreenToolBox` (CheckBox), `BlockPwBox` (CheckBox), `BlockBankBox` (CheckBox), `LiveMinutesBox` (TextBox), `CaptureBox` (CheckBox), `PageKnowledge` (StackPanel), `ClearFolderButton` (Button), `BrowseFolderButton` (Button).

`FolderBox` (TextBox), `CapBox` (TextBox), `ReindexButton` (Button), `ClearIndexButton` (Button), `KnowledgeStatus` (TextBlock), `PageMemory` (StackPanel), `AutoMemoryBox` (CheckBox), `RecentContextBox` (CheckBox), `HistoryBox` (CheckBox).

`BudgetBox` (TextBox), `PageAppearance` (StackPanel), `ScaleSlider` (Slider), `ScaleText` (TextBlock), `AutoStartBox` (CheckBox), `GpuBox` (CheckBox), `PageUsage` (StackPanel), `UsageText` (TextBlock), `PathsText` (TextBlock).

**Resource keys**

`RowTitle`, `Toggle`.

### src/Buddy.App/Buddy.App.csproj

Windows x64 WPF application. References Core and Audio, specifies executable metadata and includes embedded sprites and icon content. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Buddy.App.csproj).

### src/Buddy.App/app.manifest

Provides native application compatibility, execution and per-monitor DPI settings for correct desktop geometry. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/app.manifest).

### src/Buddy.Audio/Buddy.Audio.csproj

Windows audio adapter project referencing Core and NAudio Core/Wasapi. Gives internal test access to endpoint adapters. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Audio/Buddy.Audio.csproj).

### src/Buddy.Core/Buddy.Core.csproj

Core domain and persistence project. Includes Microsoft.Data.Sqlite and test access for internal interfaces and behavior. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.Core/Buddy.Core.csproj).

### tests/Buddy.Tests/Buddy.Tests.csproj

xUnit and Microsoft Testing Platform project with product references, FakeTimeProvider dependency and linked interop units for native tests. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tests/Buddy.Tests/Buddy.Tests.csproj).

### tools/Buddy.AssetGen/Buddy.AssetGen.csproj

Builds the WPF-based asset-generation tool and references the shared character rig. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.AssetGen/Buddy.AssetGen.csproj).

### tools/Buddy.LiveCheck/Buddy.LiveCheck.csproj

Builds the console diagnostics tool with core and WASAPI adapters for device and Live transport checks. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/tools/Buddy.LiveCheck/Buddy.LiveCheck.csproj).

### README.md

User-facing overview, install and workflow instructions, default settings and summary of project structure and schema. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/README.md).

### docs/ARCHITECTURE.md

Previous architectural rationale, runtime pipeline, storage, heuristics and desktop design. Its historical test and feature counts are snapshots. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/docs/ARCHITECTURE.md).

### docs/DEMO.md

Reproducible demonstration procedure for the application and its test assets. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/docs/DEMO.md).

### docs/TEST-RESULTS.md

Historical verification, live provider observations, edge cases and resource measurements in the tested environment. [View source](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/docs/TEST-RESULTS.md).

### Assets and demonstration inputs

| Path | Purpose |
|---|---|
| [demo-audio/01-my-name-is-tousif.wav](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/demo-audio/01-my-name-is-tousif.wav) | Recorded input for a repeatable demonstration or diagnostic scenario. |
| [demo-audio/02-what-is-my-name.wav](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/demo-audio/02-what-is-my-name.wav) | Recorded input for a repeatable demonstration or diagnostic scenario. |
| [demo-audio/03-call-me-mohammed.wav](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/demo-audio/03-call-me-mohammed.wav) | Recorded input for a repeatable demonstration or diagnostic scenario. |
| [demo-audio/04-forget-my-name.wav](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/demo-audio/04-forget-my-name.wav) | Recorded input for a repeatable demonstration or diagnostic scenario. |
| [demo-audio/05-what-is-on-my-screen.wav](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/demo-audio/05-what-is-on-my-screen.wav) | Recorded input for a repeatable demonstration or diagnostic scenario. |
| [demo-audio/screen-pineapple.jpg](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/demo-audio/screen-pineapple.jpg) | Controlled visual input for a repeatable screen-context probe. |
| [docs/img/chat-dark.png](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/docs/img/chat-dark.png) | Documentation image for chat-dark. |
| [docs/img/eyes.png](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/docs/img/eyes.png) | Documentation image for eyes. |
| [docs/img/ring.png](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/docs/img/ring.png) | Documentation image for ring. |
| [docs/img/settings.png](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/docs/img/settings.png) | Documentation image for settings. |
| [docs/img/states.png](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/docs/img/states.png) | Documentation image for states. |
| [src/Buddy.App/Assets/buddy.ico](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Assets/buddy.ico) | Windows application and tray icon. |
| [src/Buddy.App/Assets/sprites/idle.png](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Assets/sprites/idle.png) | Sprite strip for the idle visual state. |
| [src/Buddy.App/Assets/sprites/listen.png](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Assets/sprites/listen.png) | Sprite strip for the listen visual state. |
| [src/Buddy.App/Assets/sprites/muted.png](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Assets/sprites/muted.png) | Sprite strip for the muted visual state. |
| [src/Buddy.App/Assets/sprites/offline.png](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Assets/sprites/offline.png) | Sprite strip for the offline visual state. |
| [src/Buddy.App/Assets/sprites/sleep.png](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Assets/sprites/sleep.png) | Sprite strip for the sleep visual state. |
| [src/Buddy.App/Assets/sprites/speak.png](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Assets/sprites/speak.png) | Sprite strip for the speak visual state. |
| [src/Buddy.App/Assets/sprites/wait.png](https://github.com/mohammed-tousif/buddy_bot/blob/64bf0160f695056e984d4f64a6fd2f4a62dcfb33/src/Buddy.App/Assets/sprites/wait.png) | Sprite strip for the wait visual state. |

## Appendix C — Exact schema SQL

The statements below match the checked-in schema definitions. SQLite creates the FTS shadow tables internally. Runtime initialization also applies the PRAGMAs described in Chapter 7.

### Memory migration v1

```sql
CREATE TABLE profile(
    key        TEXT PRIMARY KEY,
    value      TEXT NOT NULL,
    source     TEXT NOT NULL,
    created_at INTEGER NOT NULL,
    updated_at INTEGER NOT NULL);

CREATE TABLE facts(
    id            INTEGER PRIMARY KEY,
    subject       TEXT NOT NULL,
    fact_key      TEXT NOT NULL,
    value         TEXT NOT NULL,
    norm          TEXT NOT NULL,
    category      TEXT NOT NULL DEFAULT 'general',
    source        TEXT NOT NULL,
    status        TEXT NOT NULL DEFAULT 'active' CHECK (status IN ('active','superseded')),
    confidence    REAL NOT NULL DEFAULT 1.0,
    created_at    INTEGER NOT NULL,
    updated_at    INTEGER NOT NULL,
    expires_at    INTEGER,
    superseded_by INTEGER);
CREATE UNIQUE INDEX ux_facts_active ON facts(subject, fact_key, norm) WHERE status = 'active';
CREATE INDEX ix_facts_lookup ON facts(status, subject, fact_key);
CREATE INDEX ix_facts_expiry ON facts(expires_at) WHERE expires_at IS NOT NULL;

CREATE VIRTUAL TABLE facts_fts USING fts5(
    subject, fact_key, value, content='facts', content_rowid='id', tokenize='porter unicode61');
CREATE TRIGGER facts_ai AFTER INSERT ON facts BEGIN
    INSERT INTO facts_fts(rowid, subject, fact_key, value) VALUES (new.id, new.subject, new.fact_key, new.value);
END;
CREATE TRIGGER facts_ad AFTER DELETE ON facts BEGIN
    INSERT INTO facts_fts(facts_fts, rowid, subject, fact_key, value) VALUES ('delete', old.id, old.subject, old.fact_key, old.value);
END;
CREATE TRIGGER facts_au AFTER UPDATE ON facts BEGIN
    INSERT INTO facts_fts(facts_fts, rowid, subject, fact_key, value) VALUES ('delete', old.id, old.subject, old.fact_key, old.value);
    INSERT INTO facts_fts(rowid, subject, fact_key, value) VALUES (new.id, new.subject, new.fact_key, new.value);
END;

CREATE TABLE tombstones(
    id         INTEGER PRIMARY KEY,
    subject    TEXT NOT NULL,
    fact_key   TEXT NOT NULL,
    value_hash TEXT NOT NULL,
    deleted_at INTEGER NOT NULL);
CREATE INDEX ix_tombstones ON tombstones(subject, fact_key, value_hash);

CREATE TABLE recent_turns(
    id         INTEGER PRIMARY KEY,
    role       TEXT NOT NULL,
    text       TEXT NOT NULL,
    created_at INTEGER NOT NULL);

CREATE TABLE session_summary(
    id         INTEGER PRIMARY KEY CHECK (id = 1),
    text       TEXT NOT NULL,
    updated_at INTEGER NOT NULL);

CREATE TABLE history(
    id         INTEGER PRIMARY KEY,
    role       TEXT NOT NULL,
    text       TEXT NOT NULL,
    created_at INTEGER NOT NULL);

CREATE TABLE usage_log(
    id              INTEGER PRIMARY KEY,
    kind            TEXT NOT NULL,
    prompt_tokens   INTEGER NOT NULL DEFAULT 0,
    response_tokens INTEGER NOT NULL DEFAULT 0,
    total_tokens    INTEGER NOT NULL DEFAULT 0,
    created_at      INTEGER NOT NULL);
CREATE INDEX ix_usage ON usage_log(created_at);
```

### Knowledge database

```sql
CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT);
CREATE TABLE IF NOT EXISTS files(path TEXT PRIMARY KEY, size INTEGER NOT NULL, mtime INTEGER NOT NULL, bytes INTEGER NOT NULL, indexed_at INTEGER NOT NULL);
CREATE VIRTUAL TABLE IF NOT EXISTS chunks USING fts5(path UNINDEXED, ordinal UNINDEXED, text, tokenize='porter unicode61');
```
