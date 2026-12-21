# 08 · Speech into the Queue

Status: ready-for-agent
Blocked by: 07

What you and the other participants say appears as labelled Utterances, in spoken order, in the Queue of every Agent that hears it.

## Read first

[spec.md](../spec.md): *Utterances*, *Transcription and models*, *Where Messages go*, the Queue and status line bullets under *Panels*, and the `Speech/` row under *Modules*.

## Build

- `SpeechModels`: model paths, renaming `models` to `speech-models`, and downloads with progress.
- `Transcriber`:
  - Silero VAD for each input;
  - cuts at about a second of silence and at cross-talk;
  - the non-speech filter;
  - Whisper decoding in windows of at most 28 s;
  - one transcription per input;
  - speech-started and speech-ended signals.
- Routing in `AgentList`:
  - each Utterance goes to every Agent that heard its input for the whole Utterance;
  - the Queue is ordered by start time;
  - the Queue panel shows the `speaking…` line.
- Speech doesn't start Turns yet; that comes in ticket 09.

## Done when

- [x] `Transcriber` tests with the fake recognizer:
  - splitting at a pause;
  - the "Yes" example from *Utterances* gives three Utterances in order;
  - too-short audio, too-quiet audio and noise-marker text are dropped.
- [x] Routing tests:
  - an Agent that Muted the input during an Utterance doesn't get it, while other Agents do;
  - the Queue stays in start-time order when transcription finishes out of order.
- [x] One test decodes a short committed WAV of known words with the real model; Windows' speech synthesizer can make the WAV. The test reads the model from `~/.sancho/speech-models` without writing there, and is skipped when the model isn't present.
- [x] Manual:
  - speaking fills the Queue with `Me:` lines;
  - in Meeting mode, a video with speech adds `Others:` lines in between;
  - pressing F2 while you're speaking keeps that Utterance out.

## Comments

### Stopped part-way, 2026-12-17 16:40: the weekly limit reached 94%

The rule for the overnight run says: stop without committing if usage passes 95% before the commit. Part 1 of 3 left usage at 94%, and the Transcriber alone would pass 95%, so the work stops here. It resumes after the weekly reset on Monday 2026-12-21. Nothing is committed, and the changes below are in the working tree.

**Done (part 1): model files, downloads and the sherpa-onnx adapter**

- `org.k2fsa.sherpa.onnx` 2.0.4 is in `Sancho.csproj`. It builds clean, with no NU19xx warnings.
- `Speech/` holds:
  - `SpeechChange` and `ISpeechRecognizer`. This is the seam: `Detect(Input, AudioFrame)` returns a timestamped speech start or end, and there are `Reset(Input)` and `Transcribe(float[])`.
  - `SpeechModelFiles` and `ModelDownload`.
  - `SpeechModels`, with `Choose`, `MoveOldModels`, `Files`, `Url`, and `EnsureAsync`. `EnsureAsync` downloads each missing file to `.part`, renames it when complete, and reports progress.
  - `SherpaSpeechRecognizer`.
- `SanchoHome.OldModelsDirectory`.
- Tests:
  - `SpeechModelsTests` uses a fake `HttpMessageHandler`, so nothing is downloaded.
  - `SherpaSpeechRecognizerTests` are the real-model tests. They read `~/.sancho/speech-models` and never write there. They use the smallest model present and are skipped when there is none.
  - `Recordings/known-words.wav` was made with System.Speech: 16 kHz, mono, 16-bit, "Open the red door, then close the blue window."
- `dotnet build` gives 0 warnings. `dotnet test` gives 386 total: 384 passed, 2 skipped, 0 failed.
- The 2 skipped tests are the real-model ones. They are **skipped on this machine** because the models are still in the old `~/.sancho/models` folder. They will run once the new Sancho has started once and renamed it.
- They were not run for real. Instead, a scratch program built against this code read the old `models` folder in place, without writing to it. The adapter decoded the WAV word for word with base.en. Its VAD edges also fell where the test expects: the first start was at 0.582 s, inside the test's 0.3–0.9 s range.
- `build-notes.md` has a new section, "Found while building ticket 08".
- Box 3 is ticked: the test and the WAV exist and behave as the box asks.

**Left: parts 2 and 3, then the finish.** The design is settled; see below.

1. `Utterance`, `Transcriber`, `AudioInputs.CaptureStopped`, `FakeSpeechRecognizer` and `TranscriberTests`, for box 1.
2. Routing: `Agent` keeps mute toggle times, has `HeardThroughout`, and keeps a timed Queue that inserts in order. `AgentList` gets `Route` and the speaking state. Also the Queue panel's `speaking…` line, the status line's download and failure text, the `Program.cs` wiring, and tests, for box 2.
3. The manual-check steps, the commit, and the report.

**Design for parts 2 and 3**

- `Transcriber(IMainThread, TimeProvider, ILogger)`:
  - `Accept(Input, AudioFrame)` cuts Utterances synchronously, under a lock, on the capture threads. The VAD costs about 0.1 ms a frame.
  - Decodes are chained one after another on a background task, exposed as `internal Task Decoding` for the tests.
  - The events `SpeechStarted(Input, long)`, `SpeechEnded(Input, long)` and `Transcribed(Utterance)` go out through `IMainThread`.
  - `Start(ISpeechRecognizer)` begins processing. Frames that arrive before it are ignored.
  - `LoadAsync(SpeechModels, model, Func<SpeechModelFiles, ISpeechRecognizer>, ct)` sets `Download` while it downloads and `Problem` when it fails, for the status line.
  - `OnCaptureStopped(Input)` closes an open Utterance and resets that input's VAD.
  - `Dispose` disposes the recognizer after the running decode.
- The numbers:
  - an Utterance ends after a 1 s pause;
  - it keeps 0.5 s of audio before the speech start and 0.25 s after the speech end;
  - speech under 0.25 s is dropped;
  - audio is dropped when its loudest 400-sample frame (hop 160) is under −40 dB, as in the old `SpeechEvidenceGate`;
  - decoding uses 28 s windows with 1 s of overlap, joined by the old `JoinOverlappingParts`;
  - noise text is text that holds only whitespace, punctuation or symbols, or that matches the old regex `^\s*((\[[^\]]+\]|\([^)]+\))\s*)+$`.
- Cross-talk:
  - Only an Utterance that opens on one input cuts the other, and only if it starts after the other one did.
  - If the other input is in its pause, its Utterance ends at its speech end.
  - If the other input is speaking, its part 1 ends at the cut, and the continuation starts one tick later. The continuation therefore sorts after the Utterance that cut it: `Me: <first part>`, `Others: Yes`, `Me: <the rest>`.
  - A cut raises no signal.
- Routing:
  - `Agent.ToggleMuted(input, at)` records the toggle time. `AgentList` passes `time.GetTimestamp()`, which is the frames' clock.
  - `HeardThroughout(input, start, end)` is true when no toggle falls in [start, end] and the input wasn't Muted at the end.
  - `Route` gives each available Agent that heard the input the whole time a Message. It is inserted by start time; a typed line counts from when Enter was pressed.
  - The Queue panel shows `Me: speaking…` and `Others: speaking…` (Me first) for the inputs the Selected Agent hears. They count toward the 5 lines and show even when the Queue is empty.
  - The status line shows `downloading speech model 2/4 37%` or `speech model failed`.
- `Program.cs`:
  - At step 2, call `MoveOldModels()`; an I/O error is logged as a warning.
  - Wire the events.
  - Before `app.Run`, start `Task.Run(() => transcriber.LoadAsync(...))`.
  - At quit, dispose the Transcriber before `audio.Dispose()`, because that stops the captures and raises `CaptureStopped`.

**Choices made so far**

- VAD settings:
  - Threshold 0.6 and MinSpeech 0.25 s, from the old code.
  - MinSilence 0.1 s instead of the old 1.5 s, because the Transcriber makes the 1 s cut itself.
  - MaxSpeech 20 s with a 30 s buffer instead of 600/660 s, because sherpa allocates the whole buffer up front. A forced split at 20 s shows as a short stop inside an open Utterance and gets joined.
- The seam returns timestamped speech edges, not a yes/no per frame. That lets the adapter move them back by the VAD's known delay: 0.314 s at the start and 0.1 s at the end. The too-short rule and the cut points need real times.
- An unknown `speechModel` falls back to `medium.en`.
- The real-model test uses the smallest model present, for speed.
- Download progress is per file ("2/4"), because each file's size is only known when its download starts.

**What the first start will do to the user's models**

`~/.sancho/models` holds `sherpa-onnx-whisper-base.en`, `-small.en` and `-medium.en`, each with all four files; medium.en has a 374 MB encoder and a 571 MB decoder. `speech-models` doesn't exist. So the first start renames `models` to `speech-models`, and nothing has to be downloaded for `medium.en`, the default. medium.en loaded in 3.4 s in the probe.

**For ticket 09**

- The signals give each input's Utterance start and end as TimeProvider timestamps, on the UI thread. A cross-talk cut sends no signal.
- `SpeechEnded` comes when the 1 s pause closes the Utterance, and carries the time the speech ended.
- Decoding happens after that signal, and medium.en took 2 s for 3.6 s of speech. A long Utterance can reach the Queue more than 4 s after it ended.

### Finished 2026-12-17 evening: built and checked

Parts 2 and 3 are in, after the weekly limit was reset. `dotnet build` gives 0 warnings. `dotnet test` gives 440 total: 438 passed, 2 skipped (the real-model tests, skipped until the first start renames `~/.sancho/models`), 0 failed. Boxes 1 and 2 are ticked. The manual box waits for the user.

**What parts 2 and 3 added**

- `Speech/Utterance.cs`, `Speech/Transcriber.cs` and `Speech/Transcriber` tests (`TranscriberTests`, `FakeSpeechRecognizer`): VAD cutting under a lock on the capture threads, 0.5 s pre-roll, 0.25 s post-roll, the 1 s pause, cross-talk cuts with the continuation one tick later, the quiet and noise-text drops, decoding chained on the thread pool in 28 s windows with 1 s overlap and `JoinOverlappingParts`, `LoadAsync` with `Download`/`Problem`, and `OnCaptureStopped`.
- `AudioInputs.CaptureStopped(Input)`, raised on the thread that stops a running capture, for any reason.
- Routing: `Agent.ToggleMuted(input, at)` keeps per-input `(time, state)` toggles; `Agent.HeardThroughout(input, start, end)` is false when a toggle of that input falls in `[start, end]` or the input was Muted at `end`. `Agent.ReceiveUtterance` inserts by start time, after equal times. Typed lines are stamped with `time.GetTimestamp()` when Enter is pressed. `AgentList.OnSpeechStarted`/`OnSpeechEnded`, `IsSpeaking`, `SpeakingFor(agent)` (Me first, only inputs the agent hears) and `Route(utterance)`.
- `QueuePanel.Lines(queue, speaking)` appends `Me: speaking…` / `Others: speaking…` in Me's / Others' colours. They count toward the 5 lines and show even when the Queue is empty. The panel becomes visible while someone is speaking.
- `StatusLine.DownloadText`: `downloading speech model 2/4 37%`, without the percent when the server sends no size. `MainWindow.ShowStatus` shows the download (normal) or `speech model failed` (red) after `working m:ss` and before the Ctrl+C hint.
- `Program.cs`: an `HttpClient` with a 30-minute timeout (as the old `LocalSttModels` had), `SpeechModels` and `Transcriber` registered; `MoveOldModels()` at step 2 with a warning logged on an I/O error; events wired after `agents.Load()`; `LoadAsync` started on the thread pool before `app.Run` using `SpeechModels.Choose(audio.Config.SpeechModel)`; at quit `loading.Cancel()` then `transcriber.Dispose()` before `audio.Dispose()`.

**Choices where the spec is silent, which the user may want changed**

- Toggles are recorded only in memory. After a restart an Agent's mute history starts again, which is enough: an Utterance can't span a restart.
- The `Transcriber` keeps 1 s of frames per input for the 0.5 s pre-roll and the VAD's back-dating; outside speech nothing older is kept. The buffer holds 30 s at most because speech is force-split at the VAD's 20 s.
- Cross-talk: the cut part 1 collects the other input's frames stamped before the cut, and the continuation collects those from the cut on, starting at `cut + 1` tick so it sorts after the Utterance that cut it. A cut raises no `SpeechEnded`/`SpeechStarted`.
- Noise markers are dropped after decoding (`[BLANK_AUDIO]`, `(music)`, punctuation only); text with a stray tag like `hello [SILENCE]` is kept, trimmed.
- The speaking lines come after the Queue's Messages line by line, so with a full Queue the oldest lines hide behind `+N more`.
- The `HttpClient` timeout of 30 minutes matches the old downloader; a slow large medium.en download has room.

**For ticket 09**

- `Agent.StartTurnIfReady` still starts a Turn only when the Queue holds a typed Message. The speech conditions go there: no input the Agent hears mid-Utterance, and 4 s since the last Utterance ended on those inputs. `AgentList.IsSpeaking(input)`, `Agent.IsMuted(input)` and `TimeProvider` give the inputs to check.
- `SpeechEnded(input, at)` arrives on the UI thread when the 1 s pause closes an Utterance, with `at` the time the speech ended. Decoding follows and `Transcribed` may arrive seconds later; the Utterance's own start/end times are on the frames' clock.

**Manual check, for the user.** Use the build from this ticket's commit.

1. Quit any running Sancho with Ctrl+Q, then install:

   ```powershell
   .\scripts\install.ps1
   ```
2. Open a new terminal and run `sancho`. On first start it renames `~/.sancho/models` to `~/.sancho/speech-models` and loads `medium.en` in the background, about 3 s.
3. Select an Agent that hears Me (no ` ⊘`), leave it idle, and speak a sentence. While you speak, the Queue shows `Me: speaking…` in cyan. A second after you stop, the Queue shows `Me: <what you said>`.
4. Press F3 to turn Meeting mode on (the row gets ` ♫`). Play a video with speech, then talk over it. While you speak `Me: speaking…` shows; when the video's speech is transcribed, `Others: ...` lines appear in magenta between your `Me:` lines, in the order they were spoken.
5. Press F2 while you are mid-sentence. The Utterance you were speaking is not added to the Queue; the next one you say is, once you press F2 again.
6. Check that the text is what you said, and that silence and background noise add nothing. If the microphone meter on the status line is empty, the microphone is muted or blocked (see ticket 07's steps).

When it all works, tick the manual box.

### Manual checks, 2026-12-21

The user reported that the manual checks are done, so every box is ticked.
