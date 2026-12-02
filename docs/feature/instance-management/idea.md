# F8 — runtime instance management (idea only)

Status: **captured, not planned, not started.** No work until the user asks.

Idea as described by the user (2026-11-28):

- With focus on the sidebar, Up/Down move the highlight and Enter selects that
  agent instance.
- **Delete** removes the selected instance (and its saved entry).
- A **Ctrl+key adds a new one** — the user said "control and then it adds a new
  one"; Ctrl+N is the natural candidate, to be confirmed.
- "Basic abilities to manipulate the agents": add, remove, and possibly rename.

Dependencies / notes:
- F7 must already provide persisted instances, sidebar selection (Up/Down +
  Enter) and per-instance routing.
- F5 owns focus cycling (Tab) and the sidebar rendering.
- Persistence is JSON (see F7 clarifications); removal means deleting the saved
  entry, so a removed instance does not come back after restart.
- Adding at runtime needs a directory prompt or picker inside the UI, which is
  why it was excluded from F7.
