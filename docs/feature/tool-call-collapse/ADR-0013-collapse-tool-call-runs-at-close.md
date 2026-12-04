# ADR-0013: Emit one dim line at tool-run close with a retained one-row fold hint

- Status: Accepted
- Date: 2026-12-04
- Context: tool-call-collapse — successive tool calls flood the chat with one
  line per call start and one per completion

## Context

Every agent backend emits the shared `ToolUse` and `ToolResult` events, and the
event consumer appended one dim history line per call start (`🔧 name: preview`)
plus one per completion (`tool id… ✓/✗`). A burst of calls pushed the
conversation out of view and forced the user to read details they did not ask
for. The spec collapses a maximal run of calls into one line.

History is append-only and the pre-folded row cache assumes each appended raw
line is immutable (`spectre-workspace` ADR-0009/0010). A collapsed line must
also fold to exactly one display row so viewport totals and the more-above/below
cues stay correct (`chat-scroll-indicator`). The interrupt-turn suppression flag
(ADR-0008) must keep hiding output from an abandoned turn.

## Decision

### Emit once, at run close, never live-update

A *run* is a maximal sequence of `ToolUse`/`ToolResult` events with no
intervening narrative or lifecycle event. The run is accumulated silently by
`ToolCallRun` on the single agent-event consumer thread; at the first boundary
(assistant text, status, error, turn start/complete/interrupted, ready, or
stream end) one line is emitted **before** the closing event's own output.

Rewriting the last line live under the render lock was rejected: it invalidates
the folded rows for that line, risks stale or duplicated rows, and plain output
cannot rewrite at all. Pre-trimming at append was rejected because it cannot
re-expand on resize. Emitting once keeps history append-only and makes
interactive and plain output agree.

### The line and its tail

`🔧 Tool Call <details>`, where details are `{name}: {clean preview}`, just
`{name}` when the cleaned preview is empty, or nothing when the name is empty.
The preview is reduced to one visible line (ANSI stripped, control characters
and whitespace runs collapsed, ends trimmed). The tail is ` (+{N-1})` when the
run holds N > 1 calls, then a single ` ✗` when any result failed. The line is
dim; there are no per-call `✓`/`✗` lines. `AgentEvent.Error` still renders
`⚠ msg`.

### Retain the full line, mark it with a fold hint

The full logical line is stored, alongside an optional `FoldHint` carrying the
protected tail. Presence of the hint means "fold to exactly one display row":
at fold time the head is trimmed at a cell/grapheme boundary with a trailing
`…`, reserving the tail's cells, and the tail is never cut. A resize re-folds
the retained line and re-trims it without re-emitting. Lines that fit are
returned unchanged and hint-less, so folded rows never carry a fold hint. Plain
output bypasses folding and prints the full line with no ellipsis.

`TextFold` stays a pure leaf; width flows only from `WorkspaceView` to the fold.
The orchestrator owns run ordering, never text or width.

### Suppression and threading

All `ToolCallRun` mutation (`AddUse`, `AddResult`, `TryClose`, `Discard`) is on
the agent-event consumer thread. The keyboard path (`HandleInterruptRequest`)
only flips the volatile suppression flag; it never touches the run. While
suppression is set, tool events record nothing and every boundary calls
`closeRun()` first — discarding, never flushing — so a pending run can never
appear after an accepted interrupt. Every emission goes through `closeRun()` and
`TryClose` empties the run, so a boundary flush and the end flush cannot
double-emit.

### One ANSI stripper

Preview cleaning, `PlainOutput` and `WorkspaceView` route through
`StyledText.ToPlain`, which reuses `Parse` so the app's one escape loop owns all
plain-string stripping. This removes the two duplicate private strippers rather
than adding a third.

## Consequences

- One dim line per tool run; the chat stays readable and the count/failure
  marker survives resize because the full line is retained and re-folded.
- A tool run emits no progress until it closes; the status row still carries
  activity.
- A `ToolResult` whose run already closed at an intervening boundary is ignored.
  `ToolResult.ToolId` becomes render-unused; no event shape or backend changes.
- Rollback: delete `ToolCallRun`/`FoldHint`/`AppendToolCall` and restore the two
  per-call switch arms. The `ToPlain` consolidation is behaviour-neutral and can
  stay.
