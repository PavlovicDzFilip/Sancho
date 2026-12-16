# 05 · Codex

Status: ready-for-agent
Blocked by: 04

Agents on Codex work the same way as Agents on Claude Code.

## Read first

[spec.md](../spec.md): *Discovery and launching* and *Codex*. Also read the Claude Code adapter from ticket 04.

## Build

- The Codex adapter. For an npm install, it launches the Node entry point directly.

## Done when

- [ ] Adapter tests feed recorded `--json` lines and check the Turn events, including `turn.failed`.
- [ ] A test checks the arguments for each permission option, on a first Turn and on a later one, where the permission flag comes before `resume`.
- [ ] Manual, with a real Codex Agent: it remembers the previous Turn, Tool calls show, Esc stops a Turn, and a restart resumes the Conversation.
