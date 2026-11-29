# ADR-0009: Full-screen alternate-buffer workspace with a fixed 1/4 sidebar

- Status: Accepted
- Date: 2026-11-29
- Amended by: ADR-0011 — the queued area now also holds spoken lines waiting
  for the user to finish speaking; the rendering is unchanged
- Context: F5 two-pane-ui — the interactive display becomes a stable workspace
  with a control legend, a main chat pane, a queue strip and an input row

## Context

The interactive display was one full-width column: chat scrolled in the normal
buffer with a six-row panel pinned at the bottom (status, rule, queued lines,
live delta, idle hint). There was no persistent place for controls — Ctrl+C was
mentioned once at startup and then scrolled away — and no room for the
per-agent sidebar F7 will fill. Redirected stdout also re-printed the 10 Hz
status line on every monitor tick.

The spec proposed a responsive fallback: below 80 columns hide the sidebar and
keep a single-column layout, with a notice only below about 40×12. The user
rejected responsive reflow ("that's stupid. I don't want that."). Clarifications
also fixed the split at 1/4–3/4 (not resizable) and ordered the main column
chat → meters → status → queue → input.

## Decision

### Whole-screen alternate buffer, restored on exit

The interactive run enters the terminal's alternate buffer, hides the cursor and
draws a full-screen frame, so the sidebar can span the window height. On exit
the cursor is shown, the alternate buffer is left and the previous screen
returns untouched; only `✅ Done.` is printed. Chat is read within the pane; the
terminal's own scrollback is not used and there is no mouse scrolling. The
instance is the orchestrator-facing facade; the neutral `Layout`,
`WorkspaceFrame`, `Focus` and `PlainOutput` module owns the mechanics without
referencing `Display`.

### Fixed 1/4–3/4 split; too-small notice instead of reflow

The split is fixed: the sidebar is `width / 4`, the one-cell divider is the
first main column, and the main column takes the rest. The user cannot resize
it. Below 80×24 — or when the legend cannot fit with at least one body row —
the panes are replaced by a "Terminal too small — please resize" notice and the
run waits; enlarging the window restores the full layout on the next repaint.
This supersedes the spec's responsive fallback and PR #4's in-panel draft row.
Chat, queue and draft are state independent of geometry, so they survive a
`PaneLayout` → `TooSmall` → `PaneLayout` round trip.

### Plain output: one line per finalized utterance, every mode

When stdout is redirected (or the terminal cannot draw the frame), Sancho
prints a plain line stream with no ANSI, no alternate screen and no cursor
addressing. Each finalized utterance prints exactly once at finalize — before
the notes/queue branch — so `--notes` prints too, and meeting `Me:`/`Others:`
lines stay ordered. The later batch echo is suppressed on the plain path, so no
utterance is printed twice. There is no live `▶` partial. Status prints only when
its text changes; the live mic meter is never emitted; the legend prints once.
The instance `Display.IsPlain` seam is the mode contract the Orchestrator
consumes, so a test can drive either branch with an injected writer.

### F5 owns the input row; F2 owns typing

F5 adds the input row as the single source of the draft (`InputPanel.Draft`),
composed into every frame so chat/queue/status redraws cannot overwrite or
scroll it away. F5 adds no typing: Tab, Ctrl+C and F2 are the only keys read;
the input row is present but inert until the typed-input feature lands.

## Consequences

- `Display` stays the orchestrator-facing facade; its surface
  (`History.AppendLine`, `FormatLine`, `ComposeContent`, `HistoryColor`,
  `TranscriptLine`, `LastHint`, `LastStatus`) is preserved, with `LastMeters`
  added for the split meter row.
- The capture adapters keep using `Display.History.AppendLine` byte-for-byte; the
  pre-existing capture→renderer coupling is untouched.
- Boundary correction: the Orchestrator names the pure `WorkspaceFrame` module to
  build the legend (`ComposeLegend`) and passes the result to
  `Display.Start(legend)`. This is an acyclic edge to a neutral module; the
  "Orchestrator → Display only" statement in the plan is superseded here.
- The legacy `Transcript.Set` plain branch remains for direct callers and prints
  queued lines only (never the live delta).
- A new layout case must be added to `WorkspaceFrame.Compose`; an
  `UnreachableException` arm plus a reflection subtype test make an unhandled
  case fail loudly. The same pin covers `FocusPane` and `LegendAction`.
