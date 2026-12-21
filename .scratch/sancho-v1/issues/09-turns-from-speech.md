# 09 · Turns from speech

Status: ready-for-agent
Blocked by: 08

You talk to Agents hands-free. A Turn goes out once everyone the Agent hears has been quiet for 4 seconds, never while someone is still talking.

## Read first

[spec.md](../spec.md): *The Queue and when a Turn starts* and *What a Turn sends*.

## Build

- The speech conditions of the Turn rule, added to the method from ticket 04. They are driven by the speech-started and speech-ended signals and by `TimeProvider`.

## Done when

- [x] `Agent` tests with `FakeTimeProvider`:
  - no Turn starts while a heard input is mid-Utterance;
  - a Turn starts 4 seconds after the last Utterance ended;
  - a Muted input doesn't hold back a Turn;
  - a typed Message goes without waiting;
  - a Turn that ends while you're talking waits until you've been quiet for 4 seconds;
  - a Queue holding only Others' Utterances starts a Turn too.
- [x] Manual:
  - talking for a minute with short pauses sends one Turn, after you stop;
  - in Meeting mode with a video, Turns go out at the pauses and `.` replies stay hidden.

## Comments

### Finished 2026-12-17: built and checked

`dotnet build` gives 0 warnings. `dotnet test` gives 451 total: 449 passed, 2 skipped (the real-model tests, skipped until the first start renames `~/.sancho/models`), 0 failed. Box 1 is ticked. The manual box waits for the user.

**What was built**

- `Agent` keeps the speech state: `_speaking` (a `HashSet<Input>`) and `_lastSpokeAt` (a `Dictionary<Input, long>` of the time each input's `SpeechEnded` carried), both touched only on the UI thread. `OnSpeechStarted(input)` adds the input and re-checks the rule; `OnSpeechEnded(input, at)` removes it, records `at` and re-checks. `RecheckTurnRule()` exposes the re-check to `AgentList.ToggleMuted`.
- `StartTurnIfReady` now applies the full rule from the spec: a typed Message in the Queue starts a Turn at once; else `HeardQuietly()` starts it when every input the Agent hears is not speaking and 4 s have passed since that input last ended. Muted inputs are ignored entirely. `HeardQuietly()` is true when no heard input is speaking and every heard input with a `_lastSpokeAt` entry has elapsed at least `QuietDelay`. An input never spoken on counts as quiet.
- When the only thing missing is time, `StartTurnIfReady` disposes any previous `_quietTimer` and arms a one-shot `ITimer` from `time.CreateTimer` for the smallest positive remaining time over the heard inputs. Its callback only calls `mainThread.Post(StartTurnIfReady)`; with `TimeProvider.System` it runs on a thread-pool thread, so it never touches Agent state directly. While a heard input is speaking, no timer is armed: its `SpeechEnded` re-checks. `Close()` disposes the timer.
- `AgentList.OnSpeechStarted(input)` and `OnSpeechEnded(input, at)` keep updating `_speaking`/`Changed` and now forward to every Agent. `NewAgent` replays any input already in `_speaking` to the new Agent. `ToggleMuted` calls `agent.RecheckTurnRule()` after saving and raising `Changed`.
- `Program.cs` passes the end time through: `transcriber.SpeechEnded += (input, at) => agents.OnSpeechEnded(input, at);`.

**Choices where the spec is silent, which the user may want changed**

- `Agent.OnSpeechStarted` also re-checks the rule, so speaking during the 4 s wait cancels the armed timer. The brief asked for this.
- When a new Agent is created while an input is already speaking, it starts in that state without a `_lastSpokeAt` time. Its quiet time is measured from the `SpeechEnded` it will see, which is right: no Utterance preceded it that it heard.
- A `SpeechStarted` with no matching `SpeechEnded` (for example after a capture stopped) leaves the Agent waiting, as the spec's rule implies. The Transcriber always pairs them through cross-talk cuts and capture stops.
- `Speech_MutingTheSpeakingInput_StartsTheWaitingTurnAtOnce` drives `ToggleMuted` while Me is still speaking (no `SpeechEnded` yet); muting lets the queued Utterance go at once because the only speaking input is now muted.

**Tests**

Ten new `AgentTests`, plus three existing `AgentListTests` routing tests adapted to the new end time and to speech now starting Turns:

- `Speech_MidUtterance_NoTurnStartsEvenAfterTenSeconds`
- `Speech_FourSecondsAfterTheLastUtteranceEnded_TurnStartsWithTheSpeechMessage`
- `Speech_DecodedAfterSpeechEnded_WaitsForTheFullQuietTime`
- `Speech_MutingTheSpeakingInput_StartsTheWaitingTurnAtOnce`
- `Speech_OthersMutedSpeaking_DoesNotHoldBackATurn`
- `Speech_TypedMessageWhileSomeoneIsSpeaking_StartsTurnAtOnce`
- `Speech_TurnEndingWhileTalking_WaitsForFourSecondsOfQuiet`
- `Speech_OnlyOthersUtterancesInMeetingMode_StartsTurnAfterFourSeconds`
- `Speech_StartingToSpeakDuringTheQuietWait_HoldsBackTheTurn`
- `Speech_UnmutingASpeakingInput_HoldsBackAWaitingSpeechOnlyTurn`
- `Speech_MutingASpeakingInput_StartsTheQueuedUtteranceAtOnce`

The three `AgentListTests` that failed at first were `Route_MutedDuringTheUtterance_SkipsThatAgentAndGivesItToAnother`, `Route_MutedAfterTheUtteranceEnded_StillGetsIt` and `Route_AgentWithMeMutedFromCreation_GetsNothing`: they routed an Utterance into an idle Agent and checked the Queue, but with ticket 09 a quiet Agent starts a Turn and empties the Queue, and an Agent that should wait for speech needs a matching `OnSpeechStarted`. They now keep speech going where they check the Queue and await the Turn where it has started. `AgentListTests.SpeakingFor_InputsSpeakingAndHeard_AreMeFirstAndSkipMutedInputs` and `QueuePanelTests.Panel_EmptyQueueWithOthersHeardAndSpeaking_IsVisibleWithOneLine` got the new `OnSpeechEnded(input, at)` signature.

**Manual check, for the user.** Use the build from this ticket's commit.

1. Quit any running Sancho with Ctrl+Q, then install:

   ```powershell
   .\scripts\install.ps1
   ```
2. Open a new terminal and run `sancho`. Wait for `medium.en` to load (about 3 s on first use).
3. Select an Agent that hears Me, leave it idle, and talk for a minute with short pauses (under 4 seconds between phrases). No Turn starts while you keep talking. About 4 seconds after your last word, one Turn starts carrying the whole minute of `Me:` messages in the order you spoke them.
4. Press F3 for Meeting mode (` ♫`) on that Agent. Play a video with speech and let it run. Each speaker's pause of 4 seconds or more over the others leads to a Turn with the `Others:` lines gathered so far. Replies that are just `.` should show as a hidden or minimal reply in History, not trigger extra chatter.
5. Type a line and press Enter while you are talking: the Turn starts at once with the typed line, without waiting for the 4 s.
6. If you press F2 while Me is speaking and an Utterance is already in the Queue, that Utterance goes at once because Me is now Muted.

When it all works, tick the manual box.

**2026-12-18, decision.** The user changed the rule so only Me holds a Turn back: while Me is talking nothing starts, but when Others are talking their Utterances start a Turn at once when the Agent is idle and Me is quiet (what others say is shown right away and passed to the Agent, which answers `.` per the Instructions). The 4-second quiet and mid-Utterance conditions now apply only to Me.

### Manual checks, 2026-12-21

The user reported that the manual checks are done, so every box is ticked.
