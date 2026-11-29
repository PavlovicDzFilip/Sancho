# ADR-0008: Ctrl+C interrupts one turn; a second press quits an unresolved turn

- Status: Accepted
- Date: 2026-11-28
- Amended by: ADR-0011 — a queued message still becomes the next turn but waits
  for the utterance hold; a single interrupt does not flush it
- Context: F3 interrupt-turn — the user can abandon the agent's in-flight turn
  without ending the run or losing the conversation

## Context

Before this feature the only keyboard gesture was Ctrl+C, and it always ended
the whole run: the agent process was torn down, queued speech was lost and the
session had to be restarted. The user asked to stop just the current piece of
work and "simply pass in the next messages". The spec proposed Ctrl+X as the
interrupt key; the clarifications changed it to a single Ctrl+C that interrupts
and a double Ctrl+C within 2 s that force-quits. The two readings differ, so the
operative decision is recorded here.

## Decision

### Gesture (supersedes the spec's Ctrl+X)

`Ctrl+C` once abandons the in-flight turn and keeps Sancho running. It is read
from the single key reader only while listening has started and stdin is not
redirected; before that (model download, pickers) it keeps today's behaviour.
The spec's Ctrl+X is dropped. `Esc` stays with the typed-draft feature and never
interrupts; `F2` stays the mute toggle with its own repeat window.

### Scoped 2 s window (AC7 reconciliation)

The clarifications say "two presses within 2 s force-quit". Interpreting that as
a global window would break acceptance criterion 7 (two interrupted turns must
never quit). Instead the arm is scoped to a single unresolved turn:

- a press interrupts the turn and records the arm time;
- a second press while that *same* turn is still unresolved and < 2 s quits;
- every turn lifecycle event (`TurnStart`, `TurnInterrupted`, `TurnComplete`,
  `Ready`) clears the arm, so interrupting a second, different turn is a fresh
  first press;
- an idle press arms the quit and shows one dim hint; a second press within 2 s
  while still idle quits.

Escalation therefore only means "the press I just made did not visibly stop this
turn" — the fallback when a backend ignores cancellation. A known, accepted race
remains: the backend clears its active turn before the consumer processes
`TurnInterrupted`, so a very fast second press can quit in that gap. That is the
escalation semantics, not an AC7 divergence.

### One seam for every backend

`AgentService.Interrupt()` is the backend-agnostic "abandon the current turn"
operation. It returns `true` when a turn was asked to stop and `false` when none
was in flight, is safe when idle, never completes the event stream and never
discards the session. The outcome is the new `AgentEvent.TurnInterrupted`, which
replaces `TurnComplete` for that turn (never both) and is followed by `Ready` so
the queue flushes as the next turn. The Orchestrator owns the key window, the
post-press output suppression, the single `⏹ Interrupted` line and queue
continuity; no backend knows about Ctrl+C, windows or the display.

### Per-backend mechanism

- **Claude (persistent stream-json):** a fire-and-forget `control_request` with
  `subtype: interrupt` is written on the live stdin behind a shared semaphore;
  the process and session id are untouched. The result handler consumes the
  interrupt flag and emits `TurnInterrupted` instead of `TurnComplete`.
- **Cursor / Codex / Hermes (one process per turn):** each turn owns a linked
  CTS handed off with `Interlocked.Exchange`; `Interrupt()` cancels it off the
  key thread, `OwnedAgentProcess`'s token registration kills the turn's whole
  process tree, and the worker classifies a turn-token cancellation as
  `TurnInterrupted` before any id/terminal check. The next turn resumes the same
  session id; a turn interrupted before reporting an id starts a fresh
  conversation.
- **Dummy:** a per-turn CTS, cancelled off the caller's thread, keeps the echo
  stream alive for the next sentence.

A shared turn-loop base was deliberately not extracted: the duplication is
pre-existing, the classification rule is the same in each file, and a shared
base should wait for a fourth backend.

### ISIG side effect and restore

On Unix, setting `Console.TreatControlCAsInput = true` clears ISIG, so Ctrl+Z and
Ctrl+\ also become plain input and are ignored while the key reader runs. This is
documented in the README. The previous value is restored immediately when the key
loop decides to quit, in the key task's `finally`, and in the outer `finally` as a
backstop; restore is attempted even if the setter threw. If setting the flag
fails, keyboard Ctrl+C falls back to the existing SIGINT path. `CancelKeyPress`
stays subscribed for external SIGINT and lets a further SIGINT terminate once
shutdown has begun.

## Consequences

- One gesture interrupts a turn without losing queued speech, the session or the
  run; two presses quit only an unresolved turn (or an armed idle press).
- `--notes` has no agent turn, so quitting there always needs the two presses.
- A backend that ignores cancellation leaves its turn unresolved; late output is
  suppressed, `Error` and `⏹ Interrupted` are still shown, and the second press
  is the recovery. Claude's control-request support is an assumption with the
  double press as the shipped fallback (verify against the real CLI, not only the
  process test host).
- **Accepted Hermes residual:** Hermes buffers text deltas and flushes them only
  on `tool_use`/`tool_result`/`result` or in the turn's `finally`. A pure mid-turn
  reply with no intervening tool is therefore flushed from the cancellation
  cleanup *after* the Orchestrator has begun suppressing the abandoned turn, so
  it never appears. The displayed history still satisfies AC2 (the reply was
  never shown to keep), but a Hermes user sees only `⏹ Interrupted` rather than
  the partial text. Making it visible would need a richer cancellation event and
  a spec change, so it is accepted and pinned by a backend test instead. Hermes
  text-emission and display semantics are otherwise unchanged.
