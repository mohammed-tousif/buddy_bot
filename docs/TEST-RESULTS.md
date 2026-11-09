# Test results

Machine: Windows 11 Home 10.0.26200 x64, 15.7 GB RAM, 1920×1080 at 125 % scaling, Realtek speakers,
Intel Smart Sound digital microphone array. .NET SDK 10.0.402. Date: 2026-10-25.
All numbers below were measured in this session; nothing is estimated.

## 1. Unit tests — 66 / 66 passed

```
dotnet test --project tests/Buddy.Tests      → total 66, failed 0 (≈3 s)
```

Required memory tests (all pass):

| Requirement | Test |
|---|---|
| Name survives an application restart | `Name_survives_application_restart` |
| Preferred-name correction updates the right field | `Preferred_name_correction_updates_preferred_field_not_legal_name`, `Local_rules_distinguish_call_me_from_my_name_is` |
| Repeated facts do not create duplicates | `Repeated_facts_do_not_create_duplicates` |
| Another person's name does not overwrite mine | `Another_persons_name_does_not_overwrite_mine` |
| Hypothetical or quoted statements are not saved | `Hypothetical_quoted_or_question_statements_are_not_saved` (8 cases), `Model_guesses_and_negations_are_rejected` |
| Deleted facts stay deleted after restart and summarization | `Deleted_facts_stay_deleted_after_restart_and_summarization`, `Forget_my_name_removes_name_and_preferred_name` |
| An unrelated question does not retrieve the whole database | `Unrelated_question_does_not_retrieve_the_whole_database` (300 facts → 0 hits; topic → ≤5) |
| Local saved facts remain accessible offline | `Saved_facts_are_available_offline`, `Missing_key_answers_memory_questions_locally_without_connecting` |
| Malformed tool arguments cannot corrupt storage | `Malformed_tool_arguments_cannot_corrupt_storage` (17 payloads × 4 tools, SQL-injection text, `integrity_check = ok`) |

Also covered: secrets never stored (5 cases), clear-all confirmation, auto-save off, expiry, data-only prompt injection,
spelled-name correction, bounded/drop-oldest input queue with generation-safe clear, playback ring buffer, speaker
mute, resampler accuracy and anti-aliasing, 40 ms chunking, VAD pre-roll/hangover/echo gate, placement (default, negative
coordinates at 150 % DPI, monitor removal, clamping, scaled sizes), protocol shape and parsing, error mapping, log
scrubbing, backoff, state derivation, and controller behaviors: **mic mute stops capture and transmission**,
**interruption clears queued playback**, **network failure leaves the controller responsive**, **idle closes the
connection**, **25 repeated sessions release transports with < 4 MB managed growth**, hiding, transcript-checked tool
calls, context refresh after deletion, tool follow-up turns, simulated flow.

## 2. Real audio devices — PASS (`Buddy.LiveCheck audio`)

| Check | Result |
|---|---|
| Capture format | 48 kHz, 2 ch, 32-bit float → 16 kHz mono PCM16 |
| 1.5 s capture | 37 chunks of 40 ms ✓ |
| No audio after `Stop()` (mic-mute guarantee) | ✓ |
| Communications-mode capture | ✓ — Windows AEC control exposed: **No** |
| Playback timing | 0.6 s drained in 531 ms (real time, 80 ms latency) ✓ |
| Interruption clears queued audio | ✓ |
| Speaker mute outputs silence while consuming | ✓ |

## 3. Live Gemini (`gemini-3.8-live`) — PASS, 18/18 checks (`Buddy.LiveCheck live demo-audio`)

Voice input was Windows-synthesized speech streamed through the real controller as if from a microphone (real
transcription, real tool calls, real SQLite, real restarts). Playback was drained silently.

| Step | Heard by Gemini | Reply | First audio after release |
|---|---|---|---|
| 1 say "My name is Tousif." | "My name is Tusif." | "It's nice to meet you, Tusif!…" | 2.07 s |
| 1b type "My name is spelled T-O-U-S-I-F." | — | "Got it! I've updated your name's spelling to Tousif." | 3.28 s |
| 2 restart app | name = Tousif read from SQLite ✓ | | |
| 3 say "What is my name?" | ✓ | "Your name is Tousif!" | 0.96 s |
| 4 say "Actually, call me Mohammed from now on." | "…call me Mohamed…" | "Got it, Mohamed!…" — preferred_name=Mohamed, name=Tousif ✓ | 1.61 s |
| 5 type "My friend's name is Rahul." | — | "I'll remember that your friend's name is Rahul." — my name unchanged ✓ | 1.72 s |
| 6 say "Please forget my name." | ✓ | "Sure thing! I've forgotten your name…" — both name fields deleted ✓ | 1.77 s |
| 7 restart, say "What is my name?" | ✓ | "I don't know your name…" ✓ | 1.71 s |

Notes: speech recognition spells unusual names phonetically (Tusif, Mohamed); the spelled-out correction path fixes it.
The first run of this scenario **failed** (no spoken reply after memory tool calls). The cause was that Gemini sends
`turnComplete` for the function-call turn before speaking; the controller now keeps waiting for the follow-up. This
is covered by `Turn_complete_after_a_tool_call_waits_for_the_spoken_follow_up`.

Hands-free (`Buddy.LiveCheck handsfree`) — PASS: no connection while silent, speech opened exactly one connection,
"What is my name?" → "Your name is Tousif!", mute stopped capture.

Token usage reported by Gemini: ≈1,600–1,850 prompt tokens per turn (persona + tool declarations + memory block), 40–140
response tokens. Usage is shown in Settings; it is not a bill.

## 4. Performance (`scripts/measure-perf.ps1`, Release, ReadyToRun, framework-dependent, software rendering)

Method: `Process.PrivateMemorySize64` (private committed bytes), `WorkingSet64`, CPU = Δ`TotalProcessorTime` /
wall time / logical cores, GPU = `GPU Process Memory` counters (dedicated + shared), sampled every second.

| Metric | Target | Measured |
|---|---|---|
| Startup → pet rendered | — | 0.73–1.77 s after process start (≈0.35–0.6 s in app code); first-run/cold starts are slower |
| Idle private memory (60 s) | < 100 MB | **65.0 MB avg, 67.1 MB max** (working set 117 MB) |
| Idle CPU (60 s) | < 1 % | **0.10 %** |
| GPU memory | — | 0 MB (software rendering) |
| Active conversation, real Gemini (3 sessions × 2 turns) | responsive | peak **72.6 MB** private, **0.53 %** CPU |
| 25 repeated simulated sessions | no sustained growth | 55.8 MB after turn 1 → 67.2 MB after turn 25 → 67.6 MB idle; managed heap back to 4.7 MB after GC; growth is a one-time step in the first turns (audio/network stack), then flat |
| Idle CPU after sessions | — | 0.05 % |

Rendering comparison (same build, 42 s after start): hardware 83.3 MB private / 19 MB GPU / 0.104 % CPU vs software
56.9 MB / 0 MB / 0.081 % → software is the default (`GpuRendering` opt-in).

## 5. Desktop checks performed programmatically

| Check | Result |
|---|---|
| Window styles | `WS_EX_TOOLWINDOW`, `WS_EX_NOACTIVATE`, `WS_EX_TOPMOST`, `WS_EX_LAYERED` set; not the foreground window after launch |
| Default position | 262×375 px (210×300 DIP @125 %) at x = 1643, 15 px from the right edge, inside the work area |
| Size 150 % | 394×562 px, clamped inside the work area |
| Dot mode | 42×42 px (34 DIP) centred exactly on the former sprite centre (1774, 620) |
| Capture exclusion | display affinity `0x11` (`WDA_EXCLUDEFROMCAPTURE`) by default, `0x0` when disabled |
| Hotkey | `Ctrl+Alt+Space` was already taken on this machine → default changed to `Ctrl+Alt+B` (registered OK) |

## 5b. Screen, knowledge and new UI (2026-11-09/10)

**Protocol probe (raw Gemini Live)** — which way of sending a screen image actually reaches `gemini-3.8-live`:

| Delivery | Result |
|---|---|
| frame inside a push-to-talk activity | ✅ "The secret word … is PINEAPPLE" |
| typed text + image in one `clientContent` turn | ✅ |
| image inside the `look_at_screen` tool result (`parts.inlineData`) | ✅ |
| frame sent loosely before typed text / alongside a tool response | ❌ ignored — once the model even invented "sunflower" |

Buddy uses only the three working paths.

**Live scenario through the real controller** (`Buddy.LiveCheck vision`) — 13/13 checks:
screenshot + spoken question → "PINEAPPLE"; screenshot + typed question → "4471"; Gemini asked to look by itself →
picker shown → "PINEAPPLE"; picker cancelled → "I can't see the heading because you chose not to share your screen";
knowledge folder → "According to your notes, your wifi router model is a Netgear ZX-4471". A first run showed Gemini
reusing an older screenshot as "your screen"; screenshots are now one-shot (fresh session after a screenshot turn).
A screenshot adds roughly 300–700 prompt tokens.

**Real capture on this PC** (`Buddy.exe --capture-selftest`, Buddy's own test window only): window capture 784×367 in
29 ms → Gemini read "MARIGOLD 8642"; screen-region capture 800×375 in 17 ms → read correctly; a "PayPal Checkout"
title was blocked; a closed window reported `TargetGone`. During one run the whole-screen check refused because a
banking/payment-titled window was open behind the test window — the conservative rule working as designed.

**UI** — rendered off-screen with `Buddy.exe --render-ui <dir>` (light and dark, sample data, fake picker entries) and
reviewed: settings pages, chat, memory, picker, ring, eye poses. Bugs found and fixed this way: drop-downs showed raw
record text; preview cropping.

**Unit tests:** 87/87 (adds capture policy, change detection, frame queueing, protocol shapes, tool catalog,
knowledge index caps/skips/redaction/incremental updates, screenshot routing, one-shot sessions, live sharing).

**Performance after these changes** (Release, simulated, 60 s idle + 15 sessions): idle **66 MB** private, **0.08 %**
CPU; 65 MB after 15 sessions (no growth). Not measured: CPU while the mouse moves near Buddy (30 Hz eye mode).

## 6. Not verified (needs a person at the machine)

* Clicking Buddy to open the ring, holding Talk in the ring, eyes following your real mouse.
* "Look at my screen" and live sharing with your real windows (the picker lists them; nothing was captured here).

Screen control was declined for this session, so these were **not** checked visually or by hand:

* How the pet, bubble, hover bar, dot and menus look; drag feel; click-through of transparent pixels.
* That a real screenshot (Win+Shift+S / PrtScn) omits Buddy.
* Your own voice through the real microphone, and audio quality by ear.
* Hands-free echo behavior with speakers (expect self-triggering without headphones).
* Monitor hot-unplug/replug (logic is unit-tested; the event wiring is untested on hardware).
* Session resumption after a real `goAway` (≈10 min connection limit) — logic implemented, not observed.
* Launch at sign-in, Explorer restart (tray re-add), Windows 10.
* Inno Setup installer build (Inno not installed); the zip + `install.ps1` path was built but not run, to leave your
  system unchanged.
