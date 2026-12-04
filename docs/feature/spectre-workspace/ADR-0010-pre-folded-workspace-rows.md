# ADR-0010: Pre-folded workspace rows and a display-row scroll anchor

- Status: Proposed
- Date: 2026-12-03
- Context: interactive workspace scroll cost grew with chat history because
  every scroll repaint re-folded all retained lines and copied the whole
  history, although neither content nor width had changed

## Decision

- `Display` owns two fold caches beside the scroll viewports, one for the chat's
  raw lines (`ChatFoldCache`) and one for the queue pane's composed rows
  (`QueueFoldCache`). They are passed to the view through optional trailing
  `WorkspaceState` fields; no cache is static and all access is under
  `Display`'s existing render lock.
- Invalidation is keyed by content width. A scroll, mute or status repaint sees
  identical inputs and reuses the pre-folded rows. A width change re-folds every
  retained line; a height-only change reuses the cache (height never affects
  folding). Appended raw lines fold incrementally.
- Chat front trims are recorded at the mutation site (`HistoryPanel.AppendLine`)
  and applied by the cache; the cache keeps one `(StyledLine, int Rows)` span
  entry per retained raw line, which is also the front-line desync guard.
- The scroll anchor is always counted in folded display rows, measured at the
  current width, so a raw line that folds to N rows and arrives while scrolled
  up shifts the anchor by N. This supersedes ADR-0009's raw append count for that
  edge case; all other output is byte-identical.
- The pure folder is `TextFold`; the caches and the view depend on it, never on
  each other in reverse. `QueueFoldCache` exposes the one queue composer used by
  both the cached and cold paths.
- A directly constructed `WorkspaceState` with no cache folds cold and still
  measures the folded anchor, so cache misses are transparent.
- Folding is verified by a deterministic test-visible counter (`LinesFolded`),
  not by wall-clock thresholds in CI.
- The plain redirected output path is unaffected: it builds no state and touches
  no cache.

## Consequences

- A scroll repaint's cost is proportional to the visible window, not the
  history length.
- A too-small terminal performs no cache work; the display clears its append
  counters only after a frame that actually refreshed the caches, so a queued
  delta survives a skipped frame.
- The cache stores the folded rows plus string references per retained raw line
  (not a second copy of the history text), acceptable at the 2000-line cap.
- Rollback is additive: removing the two `WorkspaceState` fields, the two
  refresh calls and the out-flag reset restores the prior behaviour, while
  `TextFold` and `StyledLine` stay as pure extractions.
