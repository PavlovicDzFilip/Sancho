# 06 · Cursor Agent

Status: ready-for-agent
Blocked by: 04

Agents on Cursor Agent work the same way as Agents on Claude Code.

## Read first

[spec.md](../spec.md): *Discovery and launching* and *Cursor Agent*. Also read the Claude Code adapter from ticket 04.

## Build

- The Cursor Agent adapter. It launches the Node entry point behind the `cursor-agent` or `agent` shim.

## Done when

- [ ] Adapter tests feed recorded stream-json lines and check the Turn events, including a failed `result`.
- [ ] A test checks the arguments with and without `--force` and `--resume`.
- [ ] A Turn longer than the command-line limit fails with a clear error, without starting the process.
- [ ] Manual, with a real Cursor Agent: it remembers the previous Turn, Tool calls show, Esc stops a Turn, and a restart resumes the Conversation. A Turn in a folder Cursor Agent has never opened also works, with `--trust` added if Cursor needed it.
