# Agent sessions and subagents

## Idea
Show the left-side agent menu as a hierarchy, for example:

```text
Agent - Session name
  - subagent <name>
  - subagent <name>
```

Subagents appear nested under their parent so the user can inspect each one and select/message it directly.

## Session naming
- Ctrl+R opens a dialog to rename the current session.
- When adding a new session, ask for its topic/name as part of the creation flow.
- Store the explicit name with the session so it remains stable when the session is reused.
- Reuse the same session/thread for later messages rather than creating a new session repeatedly, to avoid accumulating unnecessary sessions.

## Confirmed interaction
Ctrl+R renames the current session. New-session creation separately asks for a topic/name.
