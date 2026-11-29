# ADR-0010: Typed input is focus-gated and shares the spoken-utterance delivery funnel

- Status: Accepted
- Date: 2026-11-29
- Amended by: ADR-0011 — a typed commit bypasses the utterance hold, drains
  ahead of spoken batches, and no longer joins pending speech
- Context: F2 typed-input — the F5 input box becomes a live single-line draft

## Context

F5 added a text input row but no typing: only Ctrl+C, Tab and F2 were read.
F2 turns the row into a minimal single-line draft (printable characters,
Backspace, Enter, Esc) whose committed line must behave exactly like one completed
spoken utterance, in every mode. The feature must not create a second delivery path
that can drift from speech, and it must leave a clear seam for F7, where several
agent instances share the workspace and input is routed to the sidebar-highlighted
instance.

## Decision

### One delivery funnel for speech and typing

Typed text and a completed utterance both enter `Orchestrator.SubmitUtterance(text,
fromMic)`. That method applies the meeting `Me:`/`Others:` label, prints the plain
`💬` line once, appends to the notes file, or queues the line and flushes it. The
transcription `Completed` branch no longer inlines any of those steps. This removes
the duplication that would otherwise let meeting labels, notes routing or queue
ordering diverge between the two paths, and it gives F7 a single place to select the
target instance's queue and agent. F2 adds no instance parameter, selector or
interface; `fromMic: true` at the funnel means the user's own stream (microphone or
typed), not a capture source.

### Typed keys are accepted only while the input pane is focused

Key dispatch order is Ctrl+C (interrupt/quit) → Tab (focus cycle) → F2 (mute) →
typed input. The typed branch is last, so it can never consume a feature key, and it
is gated on `Display.CurrentFocus == FocusPane.Input`. Focus starts on the input row,
so there is no gesture needed to begin typing. Gating also keeps F7's sidebar
Up/Down/Enter selection from colliding with Enter's meaning in the input box: Enter
in a sidebar-focused pane is left to that pane.

### A stopped assistant keeps the draft and shows the box unavailable

Today's stopped queue silently dropped new input. Instead, when the agent stream
ends the box is marked unavailable, and a commit checks both the availability flag
and `AgentInputQueue.IsStopped`. `AgentInputQueue.Add` returns whether it accepted the
line, and the draft is cleared only on acceptance, so the stop/commit race cannot
silently discard text (at worst the accepted line is visible in the queued area until
the run exits). Redirected stdin marks the box unavailable for the same reason.

### One draft store, rendered from state

`InputPanel` owns exactly one `DraftBuffer`; `Draft` reads it, `SetDraft` replaces it,
and append/Backspace/clear/trim delegate to it. Every mutation takes `Display`'s
render lock, and the frame reads a per-frame snapshot, so transcription and meter
repaints cannot drop or reorder typed characters. The draft survives a terminal
resize because it is independent of `Layout`. A long single line is clipped to its
tail and ends with a `▌` caret so it cannot spill past the pane.

## Consequences

- `DraftBuffer` and `TypedInput` are pure leaves under `Sancho.Console`; they take no
  console, display or I/O dependency, so the edit/classify rules are unit-testable
  without a terminal.
- The sidebar legend gains `Type — Enter send` and `Esc — clear draft` in every
  interactive mode; redirected stdin keeps only Quit.
- Plain redirected output prints one `💬` line per typed commit, matching the F5
  one-line-per-finalized-utterance contract; the interactive notes pane adds no chat
  line, matching spoken notes.
- Ctrl+C keeps F3's meaning: a single press interrupts the in-flight turn and keeps
  the draft; the quitting press discards it.
- No flag, config key, subcommand or exit code changes; `--help` is untouched.
