# 07 · Audio devices, capture and mutes

Status: ready-for-agent
Blocked by: 04

You pick the microphone and the playback device and watch both inputs' levels move. F2 and F3 mute Me or Others per Agent.

This ticket only needs ticket 02's code, but it changes the same Agent list and status line as ticket 04, so it comes after 04.

## Read first

[spec.md](../spec.md): *Devices*, *Capture*, *Where Messages go*, the Agent list and status line bullets under *Panels*, the `config.json` row under *`~/.sancho`*, and *Threads*.

## Build

- Device listing and the device picker, saved in `config.json`. It opens with F4, and by itself at startup when needed, before the creation steps.
- WASAPI capture of the microphone for Me, and loopback capture of the playback device for Others. Both produce timestamped 16 kHz mono frames on one clock, with levels. A lost device is reported, and capture resumes when it returns.
- Capture runs only for the inputs some available Agent hears.
- F2 and F3 for the Selected Agent, with the state saved.
- On screen: the Me Muted and Meeting mode markers, and Me and Others with meters in the status line.

## Done when

- [x] Tests with fake capture:
  - which inputs run as Agents mute, unmute, become Unavailable or are deleted;
  - the picker opens when a saved device is missing;
  - an old-format `config.json`, with `agent`, `model` and `microphonePriority` fields, loads with no devices chosen, so the picker opens.
- [x] A test converts 48 kHz stereo samples to 16 kHz mono.
- [x] Manual, on your own hardware:
  - the meters follow your voice and a video;
  - F2 and F3 change the markers and the status line;
  - unplugging the headset shows the lost device, and plugging it back in resumes capture.

## Comments

**2026-12-17, built and committed during the overnight run.** The user hasn't seen it yet. Both automated boxes are ticked. The manual box waits for the user, and its steps are at the end. What tickets 08 and 09 should know:

- Frames reach later code through `AudioInputs.FrameCaptured(Input, AudioFrame)`, raised for every frame of an input while it is captured.
  - `AudioFrame` holds 512 samples (32 ms) of 16 kHz mono audio, from -1 to 1. `Timestamp` is the first sample's time in `TimeProvider.GetTimestamp()` units, on one clock for both inputs; compare times with `time.GetElapsedTime(a, b)`. `Level` is the loudest sample's magnitude.
  - The event comes on the capture's own thread: WASAPI's thread for audio, thread-pool threads for filled silence. One input never raises two at once, but the two inputs raise at the same time. A handler must return quickly, for example by writing to a channel the Transcriber reads, and must not start or stop capture.
  - Timestamps come from arrival times. The newest sample of each WASAPI buffer is taken to end when the buffer arrives, so frames are about 32 ms apart with a few ms of jitter and don't drift. Two frames can overlap slightly or leave a small gap.
  - Loopback delivers nothing while nothing plays. So the capture fills silence every 100 ms, up to 200 ms behind now, and Others' frames keep coming about 0.3 s late. A VAD therefore sees the silence that ends an Utterance. When sound comes back, up to about 200 ms can be missing between the last filled frame and the first real one; treat gaps as silence. After a long gap, such as a sleeping laptop, at most 1 s is filled.
  - Frames stop when the input stops being captured: no available Agent hears it, its device is lost, or Sancho quits. An Utterance in progress should end then.
- Mutes: F2 and F3 call `MainWindow.ToggleMe`/`ToggleOthers`, which call `AgentList.ToggleMuted(agent, input)`. That is the only place a mute changes, and it saves agents.json at once. For the whole-Utterance rule, ticket 08 must record when each Agent muted and unmuted each input, on the frames' clock (`time.GetTimestamp()`); nothing records that yet. Also there: `Agent.IsMuted(input)`, `Agent.InMeetingMode`, and `AgentList.IsHeard(input)`, which decides what is captured.
- `AppConfig` (`Sancho/Storage/AppConfig.cs`) loads and saves `speechModel` but nothing uses it. `AudioInputs.Config` holds it, and choosing devices keeps it.
- The status line (`StatusLine`) draws coloured parts that `MainWindow.ShowStatus` puts together in groups. Download progress can be one more group.
- Choices where the spec is silent, which the user may want changed:
  - The picker has two steps: microphone, then playback device. The current device is marked ` (current)` and selected. Enter goes on, and on the second step saves both. Esc goes back, and on the first step closes without saving. A saved device that isn't connected gets a note, and the first row is selected. With no devices at all, Enter goes on and saves no device for that input.
  - If the picker at startup is closed with Esc, Sancho runs without the devices it lacks. For an input an Agent hears, the status line then says `no microphone` or `no playback device`, dim, and the picker opens again at the next start.
  - Agent list markers: ` ⊘` when Me is Muted and ` ♫` in Meeting mode, after ` ⚙` and ` •`.
  - The status line shows `Me on` or `Me Muted` with an 8-cell meter (`█`/`░`, -60 to 0 dB of the loudest sample, falling by a fifth per frame), in cyan, then `Others on` or `Others Muted` with its meter in magenta, then `working m:ss`. A lost device shows `microphone lost` or `playback device lost` in red in place of the meter, but only while an available Agent hears that input. The meter moves whenever its input is captured, even when the Selected Agent has it Muted, since another Agent hears it.
  - The Ctrl+C quit hint now comes first on the status line. At 120 columns, the meters and `working m:ss` would push it past the right edge.
  - A device comes back when Windows reports a device change. A capture that stops while its device is still listed, for example after the format changes in Sound settings, shows as lost until the next device change, F2 or F3, or F4.
  - A malformed config.json stops Sancho with `Could not load <path>: <message>` and exit code 1, as agents.json does. The old format loads with no devices, and the picker's save replaces it.
  - F2 and F3 work on an Unavailable Agent too. The change is saved, and the Agent hears nothing anyway.
  - `Program.cs` now starts with `if (!OperatingSystem.IsWindows())` and exits with `Sancho runs only on Windows.` NAudio 3's WASAPI classes are Windows-only, and the build (CA1416, an error here) accepts registering them only after that check. The alternatives were a `net10.0-windows` target or an assembly-wide attribute, and the attribute broke the test build. The user asked for no Windows-specific code; this check is the smallest consequence of WASAPI, which the spec chose.
  - NAudio 3.3.0, the newest release, is referenced as the `NAudio` package. Its old `WasapiCapture` and `WasapiLoopbackCapture` are obsolete, so the adapters use `WasapiRecorder` (*build-notes.md*).
  - Starting a capture runs on the UI thread and took about 0.5 s here, so the screen pauses that long at startup and when F2 or F3 starts an input. It could move off the UI thread later.
- Tests: `FrameConverterTests` (48 kHz stereo to 16 kHz mono, PCM, timestamps, silence), `AppConfigTests`, `AudioInputsTests` (with `FakeAudioCapture`: which inputs run as Agents mute, unmute, are Unavailable or are deleted; lost and back; levels; the picker condition; the old format), `AgentListTests` (mutes), `DevicePickerDialogTests`, `StatusLineTests`, and `MainWindowTests` (F2, F3, F4, meters, a lost microphone, the picker at startup before the creation steps). They use `NewWindow`, which saves a config with the fake devices. 64 new tests, 369 in all, pass.
- Checked on this machine with a scratch program (*build-notes.md*): device listing, and 2 seconds each of Sancho's microphone and loopback adapters. Frames came every 32 ms, and silence was filled while nothing played. Every microphone sample was zero, from the Code tab, in this run and an earlier one. A Windows privacy setting or a muted microphone may explain it.
- Not checked: the whole app in a real terminal, because the terminal tool can't press F-keys or pick devices. Nothing was played through the speakers either. The manual check below covers both.

**Manual check, for the user.** Use the build from this ticket's commit.

1. Quit any running Sancho with Ctrl+Q; the install can't replace a running Sancho's files.
2. From the repo root, install the build:

   ```powershell
   .\scripts\install.ps1
   ```
3. Open a new terminal and run `sancho`. Your `~/.sancho/config.json` is in the old format, so the microphone picker opens first (one step, microphone only). Choose the built-in microphone array (for example `Microphone Array (AMD Audio Device)`), not a Bluetooth headset's `Headset (…)` microphone, which switches the headset into communication mode and changes the sound. Choose it with ↑/↓ and Enter.
4. Select an Agent whose row has no ` ⊘`, and speak. The `Me on` meter on the status line follows your voice. If it stays empty, check Settings › Privacy & security › Microphone › Let desktop apps access your microphone, and whether the microphone is muted.
5. Press F3. The row gets ` ♫` and the status line shows `Others on`. Play a video with sound: the Others meter follows it, and empties when you pause the video.
6. Press F2. The row gets ` ⊘` and the status line shows `Me Muted`. Press F2 again to undo it. Press F3 again: ` ♫` goes away and `Others Muted` shows.
7. With Me on (and Others on, to see both), unplug the headset or switch it off. The status line shows `microphone lost` (and `playback device lost`) in red. Plug it back in or switch it on: the meters come back and follow your voice and the video again.
8. Press F4. The picker marks your microphone ` (current)`; Esc closes it without changes.
9. Quit with Ctrl+Q and run `sancho` again. The picker doesn't open, and the markers are as you left them.

When it all works, tick the manual box.

**2026-12-17, decision.** The user kept the Windows-only guard: `Program.cs` exits on anything but Windows, the three WASAPI classes keep `[SupportedOSPlatform("windows")]`, and the projects stay on `net10.0`.

**2026-12-18, decision.** On the user's first live test, the playback picker was dropped: Others now always captures the Windows default playback device (the Multimedia-role default render endpoint, as master's `WasapiLoopbackCapture` did) and follows default-device changes; `config.json` keeps only `microphone` and `speechModel`, and an old `playback` value is ignored and dropped on the next save. F4 now chooses only the microphone. The sound change the user heard came from the microphone choice: the Bluetooth headset's `Headset (…)` microphone is its hands-free (HFP) communication endpoint, and opening it switches the headset out of audio (A2DP) mode. master used the built-in microphone array; choose that in F4 (not a `Headset (…)` microphone) to keep the headset in audio mode.

**2026-12-21, manual checks.** The user reported that the manual checks are done, so every box is ticked.
