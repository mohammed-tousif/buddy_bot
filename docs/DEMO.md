# Demonstration script (≈5 minutes, live — no simulated mode)

Goal: show that voice and memory really work, not just the animation. Keep **Settings → Simulated mode** off; the
pet must **not** show the orange `SIMULATED` tag. Open the tray icon's tooltip or the chat window (⌨) to see the state
line (e.g. `idle, connected`).

| # | Do | Expect / proof |
|---|---|---|
| 1 | Start **Buddy** from the Start menu. | Buddy appears at the right edge within ~1–2 s; your current window keeps focus; no taskbar button. |
| 2 | Hover Buddy, show the hover bar; drag Buddy somewhere else. | Bar: 🎤 · mic · speaker · stop · ⌨ · shrink. Position is kept after restart. |
| 3 | Open **Memory…** (right-click) → empty, or press *Clear all memories…*. | Clean start. |
| 4 | Hold **Ctrl+Alt+B**: "Hi Buddy, my name is Tousif." Release. | Listening → thinking → speaking animation; spoken greeting; bubble captions. If the caption shows another spelling, say or type "My name is spelled T-O-U-S-I-F." |
| 5 | Open **Memory…** → Profile. | `Name = Tousif`, source `user_statement`. |
| 6 | Right-click → **Quit Buddy**. Start Buddy again. | Fresh process (new pid in Task Manager). |
| 7 | Hold Ctrl+Alt+B: "What is my name?" | "Your name is Tousif" — answered from persistent memory (there is no conversation history saved). |
| 8 | "Actually, call me Mohammed from now on." | Memory window: `Preferred form of address = Mohammed`, `Name` still `Tousif`. |
| 9 | "My friend's name is Rahul." | Facts tab shows `friend · name · Rahul`; Profile name unchanged. |
| 10 | Mic button on the hover bar (mute), then hold the hotkey. | Red mic badge; notice "Microphone is muted"; no listening. Unmute. |
| 11 | Ask a long question, then press **Stop** (■) mid-answer. | Speech stops instantly. |
| 12 | "Forget my name." | "I've forgotten your name"; Profile is empty. |
| 13 | Quit, restart, ask "What is my name?" | "I don't know your name" — deletion survived restart. |
| 14 | Turn Wi-Fi off, type (⌨) "what's my name?" after saying your name again. | Offline badge; answered locally from memory. |
| 15 | Press the shrink button, take a screenshot (Win+Shift+S). | Buddy becomes a small coloured dot; the screenshot does not contain Buddy (capture exclusion). Click the dot to expand. |
| 16 | Settings → Buddy size slider. | Live resize 50–200 %; Save keeps it. |

Automated equivalent of steps 4–13: `dotnet run --project tools/Buddy.LiveCheck -- live demo-audio`
(uses synthesized speech; results in [TEST-RESULTS.md](TEST-RESULTS.md)).
