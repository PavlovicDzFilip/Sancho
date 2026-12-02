# ADR-0009: Spectre panels rendered to rows replace the single-column display

- Status: Accepted
- Date: 2026-12-02
- Context: Spectre workspace revamp — the interactive surface becomes a
  full-height help/controls sidebar, a scrollable chat, a pinned status row and
  a growing-then-scrolling queue

## Decision

The interactive surface is a Spectre.Console `Layout`/`Panel` workspace:

- A full-height left help/controls panel owns one quarter of the width
  (`width / 4`, floored); the right column takes the rest.
- The right column is chat on top, one plain status/meter row pinned beneath it,
  and the queue panel at the bottom. The queue grows from three to eight content
  rows while the chat keeps at least four, then scrolls.
- The `Layout`/`Panel` renderable is rendered off-screen through an
  `IAnsiConsole` over a `StringWriter`, and `Display` keeps the alternate-buffer
  lifecycle and the per-row diff writer. `AnsiConsole.Live` is rejected: it
  would own the cursor and repaint the whole frame at 10 Hz, duplicating the
  lifecycle and making the meter flicker.
- Help wraps at the live sidebar content width (`sidebarWidth - 2`) and the
  minimum-size gate counts rendered rows (`width < 80 || height < 24 ||
  wrappedHelpRows + 2 > height`), so help reflows on resize.
- Chat and queue share one `ScrollViewport` (follow at the bottom, anchor when
  scrolled up). `Sync` takes explicit appended and trimmed row counts so a
  bounded chat at capacity still anchors when an append and a front trim net to
  zero. Queue scrolling uses Shift+arrows and Shift+PgUp/PgDn once the panel
  grows past its cap.
- Mouse wheel is supported through the terminal's alternate-scroll translation
  of wheel events to Up/Down arrow keys. Raw mouse reporting is deliberately not
  enabled: it needs platform console modes, which the cross-platform constraint
  excludes. Keyboard scrolling is always available.
- Adjacent panels render a double vertical seam and box corners rather than the
  single rule in the diagram; that is accepted as the Spectre panel style.
- The redirected path becomes a plain once-per-event stream: help once, each
  chat event once, status only when its text changes, and never the live meter,
  the pending `⏳` marker or the live `▶` partial.
- Output mode is one `OutputMode` value, initialized from redirection at
  construction; the interactive capability check may flip it to plain before
  any frame bytes and a write failure flips it too. The terminal writer resolves
  at write time.

## Consequences

- Capture adapters keep calling `Display.History.AppendLine` unchanged.
- The old scroll-region/cursor-save geometry and the char-based queue formatter
  are deleted; Spectre owns panel geometry and `Display` owns state and
  lifecycle.
- Dynamic text is appended through `Paragraph`/`Text`, never Spectre markup, so
  `[` and `]` render literally.
- A non-ANSI terminal degrades to the plain stream instead of crashing.
- Behavioural decisions about mute, interrupt and meeting labels are unchanged;
  this ADR supersedes only the renderer paragraph of any earlier two-pane ADR.
