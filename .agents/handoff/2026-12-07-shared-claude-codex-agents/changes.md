# Changes — Shared Claude and Codex Agent Workflow

## C-1 — one shared instruction and workflow source
- **Change:** Claude and Codex project and role entry points now resolve shared instructions under `.agents/`; new handoffs, feature knowledge, retrospective notes and portable skill bodies use the same canonical root.
- **Why:** The user asked Claude and Codex to “point to the same files (also the handoff and such)” and requested this as a separate PR.
- **Source:** user
- **Commit:** see the implementation commit on `codex/shared-agent-roles`.
- **Outcome:** implemented; validation passed
