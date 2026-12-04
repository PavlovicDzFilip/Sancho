# ADR-0011: Typed input shares the spoken-utterance delivery funnel

- Status: Revised in part by ADR-0014 (typed `!` and `/` prefixes bypass the funnel)
- Date: 2026-12-04
- Context: the workspace had one live input path (the microphone), and its
  four delivery decisions — meeting labelling, notes writing, assistant queue
  insertion and the plain-output echo — lived in the transcription consumer.
  Typed commits needed the same decisions; a second copy would let spoken and
  typed behaviour drift.

## Decision

- Typed commits enter `Orchestrator.SubmitUtterance`, the same funnel as one
  completed spoken utterance. Meeting `Me:`/`Others:` labelling, notes
  appending, queue batching and arrival order, and the plain `💬` echo exist in
  exactly one place, so the two input paths cannot diverge.
- The funnel decides acceptance before output: `AgentInputQueue.Add` returns
  whether the line was accepted under the same lock that checks the stopped
  flag. A refused enqueue returns without printing, writing or flushing, and
  the caller keeps the user's text. There is no separate stopped-state query.
- The draft lives once in `Display.InputPanel` (exposed as `Display.InputRow`)
  over a pure `DraftText`. Every read, write, availability change and frame
  snapshot takes the display's existing render lock, so keystrokes, meter
  ticks, transcription repaints and resizes observe a stable draft.
- A stopped send path keeps the draft and shows the dim `⏸ input unavailable`
  notice instead of the insertion marker. Only an accepted delivery clears the
  text, so a stop/commit race cannot silently lose it.
- A delivery failure that escapes the funnel — a dead stdout pipe, or a
  backend throw other than the `InvalidOperationException` that
  `TryFlushBuffer` already contains — is logged once, keeps the draft and
  returns normally, so the key loop survives.
- Duplicate-on-retry window: when the throw comes after `Add` accepted the line
  (a plain-echo writer or `TrySend`'s backend send), `TrySend` deliberately
  keeps the pending line while the draft is also kept. The settled rule — a
  refused send keeps the text — is unchanged, so a user retry can send that
  text twice. This window is accepted and recorded next to the stop/commit
  window rather than "fixed" by silently discarding the draft.

## Consequences

- Speech and typed input share one delivery policy; the transcription consumer
  no longer duplicates the prefix, notes, queue and plain-echo decisions.
- The workspace keeps one reserved input row and one draft owner; no second
  input store, no new configuration and no new CLI surface.
- The unavailable state is reachable when stdin is redirected (the row is dim
  and no keys are read) and in the stop/commit window.
- Rollback is additive: remove `DraftText`, `InputPanel`, the four
  `InputCommand` cases, the funnel and the two `WorkspaceState` fields; the
  existing `AgentInputQueue.Add` callers compile by ignoring the new return.
