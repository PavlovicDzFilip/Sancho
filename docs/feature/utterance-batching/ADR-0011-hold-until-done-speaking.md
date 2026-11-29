# ADR-0011: Spoken utterances are held until the user has finished speaking

- Status: Accepted
- Date: 2026-11-29
- Context: utterance-batching — the agent receives one message per burst of speech
  instead of one per finalized utterance

## Context

The transcriber closes an utterance after 1.5 s of silence, so a mid-thought pause
finalizes the first half of a sentence. The Orchestrator handed each finalized
utterance to the agent immediately, so the agent started answering the fragment
while the user was still talking, and the rest of the thought arrived as later
turns. The feature must make "done" mean silence, not a gesture, without adding a
key, the CLI surface, or real waits in tests.

## Decision

### Fixed 4 s silence, measured from the end of speech

A spoken utterance is not sent when it is finalized. It joins its stream's held
batch, which becomes due only when the stream is closed (no utterance open) and
4 s have passed since the speech ended. The clock starts when the VAD closes the
segment (`Decoding`), not when the transcript arrives, so a slow decode never
lengthens the wait; if the decode outlasts the 4 s, the batch sends as soon as
the terminal event arrives. The constant is `UtteranceHold.SilenceMilliseconds`;
there is no config key or flag.

The hold reconstructs the in-utterance state the transcriber already knows but
does not expose: `SpeechDetected` opens the stream and clears any older end time,
`Decoding` records the segment close, a terminal event closes the stream, and a
dropped candidate restarts the silence without adding a line. A long utterance
therefore keeps the previous batch held for its whole duration, and any new
speech resets the wait.

### One message per stream batch, never mixed

Each stream (`Me:` / `Others:`) holds its own batch. A released batch becomes one
agent message with one line per utterance, in arrival order, and the lines keep
their `Me:`/`Others:` prefix. A continuously speaking `Others:` stream never
delays or absorbs the user's batch; its own accumulation is bounded by silero's
600 s `MaxSpeechDuration`, after which a segment is forced and the batch can be
released. No max-batch flush is invented.

### Typed input bypasses the hold

Enter is an explicit commit. `AgentInputQueue` has two ordered lanes: typed
commits (one line → one message) drain ahead of spoken batches (one released
batch → one message), and a typed commit is never merged into held speech. A
typed message can therefore be answered before earlier spoken words that are
still held — the consequence the user accepted in clarification 4.

### Mute and a single Ctrl+C do not flush

Muting stops new input; the words already captured still send when the silence
elapses. A single Ctrl+C keeps its F3 meaning (interrupt the in-flight turn, keep
the queued work); it does not submit early. A second Ctrl+C still quits without
flushing, and no partial message is ever sent.

### The transcriber's event protocol is honest

Every announced speech onset (`SpeechDetected`) now has exactly one terminal
event (`Completed` or `CandidateDropped`). Previously a segment shorter than the
500 ms decode floor was silently discarded with the in-utterance flag still set,
so the consumer could wait forever. The triage is a pure pair
(`ClassifySegment` / `ApplySegmentDisposition`): a too-short announced segment
emits `CandidateDropped`, clears its pending audio and resets the flag. A
terminal may arrive without a preceding `Decoding`; the hold then uses the
terminal time as the end-of-speech fallback.

### One arrival-ordered pending view

Held and queued lines render together, sorted by the funnel's monotonic
`Sequence`, so a released older batch stays above newer held lines while the
agent is busy. `_pendingGate` makes the hold→queue handoff (peek, enqueue,
commit-by-sequence) atomic and lets the view read both stores consistently. A
line accepted concurrently survives because commit removes only the peeked
sequences.

### Failure and stop keep the batch visible

A failed transcription and a stopped agent both close the hold: held lines stay
in the queued area and nothing is sent. A failed transcription leaves typed input
available; a stopped agent marks the box unavailable, as today (AC14).

### Wake loop: compute, then wait

`RunHoldLoopAsync` reads the earliest deadline and waits for it or for a change
signal. It never calls the delay with a non-positive duration — an already
overdue deadline sends immediately. The signal channel is capacity 1 with
`DropWrite` and is read without draining: a buffered signal is delivered and a
stale one costs one harmless re-evaluation, so a wakeup cannot be lost. The
delay, the wait counter and the loop are `internal` test seams, mirroring
`Clock`/`ReadKey`; production never sleeps in tests.

## Amendments to prior ADRs

- **ADR-0008 (interrupt-turn):** a message queued at interrupt time is still the
  next turn, but it now waits for the hold before becoming that turn. Nothing is
  discarded; a single interrupt does not flush.
- **ADR-0009 (two-pane-ui):** the queued area's meaning widens from "waiting for
  a busy agent" to "waiting to be sent"; the rendering is unchanged and held
  lines appear exactly like pending lines today.
- **ADR-0010 (typed-input):** a typed commit no longer joins pending speech. It
  bypasses the hold, drains ahead of spoken batches, and is never merged.

## Accepted residuals

- **VAD onset lag:** `SpeechDetected` can arrive up to ~0.5 s after audible onset
  (500 ms VAD cadence plus the ~0.25 s minimum), so a batch can send up to
  ~0.75 s into a sentence that started just before the deadline. A level gate was
  rejected: `AudioLevelMonitor.IsSilent` only asserts after 3 s and its smoothed
  peak includes ambient noise, so it would starve delivery in a noisy room.
- **`Delta` is unused:** the only backend is local and emits no deltas. A future
  delta-emitting backend must attribute them to a stream.
- **Cancellation mid-utterance** leaves a stream open; the hold reports no
  deadline (no spin) and the held lines stay visible.

## Consequences

- `UtteranceHold` is a dependency-free leaf under `Orchestration`; it takes `now`
  from the existing `Clock`, so timing is deterministic and `Orchestrator` grows
  only wiring (four hooks, one release method, one signal helper, one loop).
- `AgentInputQueue` replaces the ambiguous `Add` with `EnqueueCommit` and
  `EnqueueUtterances`; every direct caller and flow test was updated deliberately
  (one message per released batch instead of one message per `Ready`).
- No flag, config key, subcommand, exit code, dependency or backend change; the
  plain-output one-line-per-utterance contract and notes cadence are unchanged.
