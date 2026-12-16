# Drive each Provider through its own headless CLI mode, not ACP

Sancho runs each Provider's CLI in its non-interactive JSON mode: one long-running `claude -p` with stream-json input and output, `codex exec --json` and then `codex exec resume` for each Turn, and `cursor-agent -p --output-format stream-json --resume` for each Turn. One class per Provider translates its events. We chose this over the Agent Client Protocol because it needs nothing installed beyond the CLIs and uses their existing logins. ACP needs npm adapters for Codex and Claude, and it was unresolved whether the Claude adapter may use a claude.ai subscription login.

## Consequences

- A Tool call cannot ask for approval during a Turn. Whatever an Agent's permissions don't allow is refused, so permissions are chosen when the Agent is created.
- Each Provider's event format is parsed separately and can break when its CLI updates.
