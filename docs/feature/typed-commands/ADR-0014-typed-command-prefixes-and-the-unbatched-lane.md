# ADR-0014: Typed prefixes split delivery — local execution on a serial lane, `/` on an unbatched agent lane

- Status: Accepted
- Date: 2026-12-04
- Context: typed-commands — a committed typed draft starting with `!` or `/`
  must escape the one utterance funnel; the funnel would send `!command` to the
  agent as text, and its newline join would bury a slash command behind speech.
  This record revises ADR-0011 in part (ordinary typed text still shares the
  funnel; prefixed commits do not) and revises C-8/C-9/C-19 from the
  2026-11-28 feature-stack contract.

## Decision

### Detection is typed-only and happens before delivery

`Input.TypedCommand.Parse` classifies the already-trimmed draft in one pure
leaf. The first character must be `!` or `/`; there is no escape syntax. The
classifier returns a closed union — `Ordinary`, `LocalExecution`, `AgentMessage`,
`EmptyLocal`, `EmptyAgent`, `InvalidLocal` — and the Orchestrator decides what
each case does. Spoken utterances never pass through the classifier, so an
ASR-produced leading `!` can never authorise a shell command. This supersedes
C-9's "typed and spoken" detection.

### `!` runs on a background serial lane, never through the agent

A `!` payload runs immediately, even during an agent turn, on one channel with
one consumer. `ILocalCommandRunner` is the OS seam; `ShellCommandRunner` is the
only platform-specific code (PowerShell `-NoProfile -NonInteractive -Command` on
Windows, `/bin/sh -c` elsewhere) and runs in the run's resolved working
directory. stdin is redirected and closed immediately, so a prompting command
fails instead of corrupting the workspace. stdout/stderr are captured, merged in
arrival order, sanitised (escape and control bytes removed, tabs expanded) and
capped at 500 lines / 64 KiB; one dim `↳ output truncated` line marks the cap,
and a non-zero exit adds one dim `↳ exit <code>`. A start failure renders one
warning and the run continues.

This revises C-9 for `!`: it is immediate rather than queued behind a turn. The
lane is independent of `_suppressTurnOutput`, `Ready` and the agent queue, so
local output renders while an abandoned turn's output stays hidden. On shutdown
the process tree is killed; the cancellation path swallows an already-exited or
inaccessible child so it cannot skip the farewell.

### `!` output bypasses the notes file

In `--notes`, `!` still runs and renders in chat but never calls `AppendNote`.
Notes remain a clean dictation record. This is the one recorded deviation from
the "everything goes to notes" contract.

### `/` is one unbatched message, sent first

`AgentInputQueue` gains a second list, `_verbatim`. `AddVerbatim` shares the
existing gate and stopped refusal. At flush time the verbatim list is checked
before the pending speech batch: one item is sent as the whole message, never
joined with speech and never labelled, and `_ready` is cleared before the send
with the item removed only after the send returns. Speech queued earlier
therefore yields to a later `/` on the next `Ready`; the speech itself is not
dropped. Two `/` lines are two separate sends in issue order. `Snapshot` returns
verbatim then pending, matching send order. This makes a slash command
unmergeable, which is what "its own message" requires.

### Per-command failure isolation and test seams

The consumer loop is `internal Task ConsumeLocalCommandsAsync(CancellationToken)`
so a headless test can drive it like `ConsumeAgentEventsAsync`. Each command is
caught and logged individually; only cancellation or writer completion ends the
lane. The runner returns the closed `LocalCommandResult` union (`Completed`,
`FailedToStart`, `Cancelled`), so no nullable exit code or error string can
disagree. `ProcessStartInfo` construction and the bounded line reader are
internal and unit-tested without starting a host shell.

## Consequences

- Ordinary typed text and speech keep the ADR-0011 funnel unchanged. Only
  prefixed commits take the new lanes.
- The `/` queue ordering rule lives in `TrySend`, the one place batching
  happens; rollback is removing `_verbatim`/`AddVerbatim` and restoring the
  single-list send.
- Local output is capped and off the key loop; a hung command holds the lane
  until shutdown, with no timeout in v1 (recorded risk).
- The new collaborator touched the 21 existing `Orchestrator` construction
  sites across 14 test files plus `Program.cs`; every test construction now
  goes through `OrchestratorTestSeams.Create`, which supplies a no-op runner
  for tests that do not care.
- No CLI option, config key or exit code changes.
