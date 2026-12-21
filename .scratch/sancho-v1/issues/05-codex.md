# 05 · Codex

Status: ready-for-agent
Blocked by: 04

Agents on Codex work the same way as Agents on Claude Code.

## Read first

[spec.md](../spec.md): *Discovery and launching* and *Codex*. Also read the Claude Code adapter from ticket 04.

## Build

- The Codex adapter. For an npm install, it launches the Node entry point directly.

## Done when

- [x] Adapter tests feed recorded `--json` lines and check the Turn events, including `turn.failed`.
- [x] A test checks the arguments for each permission option, on a first Turn and on a later one, where the permission flag comes before `resume`.
- [x] Manual, with a real Codex Agent: it remembers the previous Turn, Tool calls show, Esc stops a Turn, and a restart resumes the Conversation.

## Comments

**2026-12-17, built and committed during the overnight run.** The user hasn't seen it yet. Both automated boxes are ticked. The manual box waits for the user, and its steps are at the end. What later tickets should know, ticket 06 (Cursor Agent) above all:

- `CodexConversation` (`Sancho/Providers/CodexConversation.cs`) is the Codex adapter. As ADR-0001 says, every Turn is a process of its own:
  - first Turn: `codex exec --json --skip-git-repo-check <permission flag> -`;
  - later Turns: `codex exec <permission flag> resume <id> --json --skip-git-repo-check -`.

  The Turn's text goes to stdin, which is then closed with `ProviderProcess.CloseInput` (new). `Id` stays null until the first Turn's `thread.started` names the Conversation.
- Finding Codex: `CodexProvider.FindLaunch(path)` returns a `ProviderLaunch` (`Sancho/Providers/ProviderLaunch.cs`, new): the executable, plus the arguments that go before the Provider's own.
  - A `codex.exe` on PATH runs as it is.
  - An npm install puts `codex.cmd` and `codex.ps1` on PATH instead. Sancho then runs node on the install's `node_modules\@openai\codex\bin\codex.js`, as the shim does: a `node.exe` next to the shim first, otherwise node from PATH.
  - When neither works, the Turn tries plain `codex` and fails with `Could not start Codex: …`.

  Ticket 06 can reuse `ProviderLaunch` if `cursor-agent` needs node or another prefix.
- `ToolCallSummary.OneLine` (`Sancho/Providers/ToolCallSummary.cs`, new) puts a Tool call's summary on one line of at most 80 characters. Claude Code's adapter uses it too.
- Tool call IDs: Codex numbers its items from `item_0` in every process, and History matches a Tool call's end to its start by ID across all of History. So `CodexConversation` puts a new ID for each Turn in front: `<turn>:<item>`. Ticket 06 should check whether Cursor Agent's `call_id`s repeat across processes.
- Stopping:
  - Esc or Ctrl+C kills the process tree at once. A Tool call still running then shows `✗`, and the Turn `(interrupted)`.
  - A Tool call Codex never finished also shows `✗`.
  - After `turn.completed`, Codex gets up to 5 seconds to exit by itself before it is killed; it took under a second. The Agent shows as working until then.
- `New conversation`: Codex names a new Conversation during its first Turn, so the Agent records `ConversationStarted` after that Turn's `TurnStarted`. `HistoryView` now shows the dim `New conversation` line above that Turn's Messages, so History reads the same as for Claude Code; that answers ticket 04's question. Cursor Agent gets the same for free. In tests, `new FakeProvider { IdKnownAtOpen = false }` gives Conversations that are named during their first Turn.
- A resume Codex refuses (`no rollout found for thread id …` on stderr) fails the Turn with `Codex can't resume this conversation: …` and turns `CanResume` false. The next Turn then starts a new Conversation, with the Instructions.
- Choices where the spec is silent, or where Codex turned out to differ from it. The user may want some of these changed:
  - The spec says `error` fails a Turn. But Codex also sends `error` lines for retries and can still complete the Turn after them. So an `error` fails the Turn only if the output then ends without `turn.completed`, and the last `error` message becomes the Turn's error. Otherwise it is only logged.
  - The spec names both `item.started` and `item.completed` for answers. Codex sends `agent_message` only as `item.completed`, so answers come from there, once per item.
  - A Tool call shows `✓` only when all of these hold:
    - its status is `completed`, or there is none, as for `web_search`;
    - its exit code is 0, or there is none;
    - it has no MCP `error`.

    `failed`, `declined` and `in_progress` show `✗`; `in_progress` is an item Codex closed when its Turn ended.
  - Tool names and summaries:

    | Item type | Tool name | Summary |
    |---|---|---|
    | `command_execution` | `Shell` | the command without its shell wrapper: `Get-ChildItem -Force`, not `"C:\…\powershell.exe" -Command '…'` |
    | `file_change` | `Edit` | the changed files' paths |
    | `mcp_tool_call` | `MCP` | `server.tool` |
    | `web_search` | `WebSearch` | the search's query or URL |
  - Codex's `error` items are warnings, such as a model's missing metadata. They go to Sancho's log, not to History. Newer item types such as `collab_tool_call` are ignored, as the spec says for other types.
  - When Codex's output ends with no turn event and no `error` line, the Turn shows Codex's last stderr line. Every Turn tried, all of them read-only, started by writing a 4-line approval warning to stderr. So if Codex dies without writing anything after it, the warning's last line is what shows. All of stderr is in Sancho's log.
- Tests:
  - `CodexProviderTests`: `FindLaunch` with fake installs.
  - `CodexConversationTests`:
    - the four recordings in `Sancho.Tests/Recordings/codex-*.jsonl`, real output with the IDs replaced, and made-up lines;
    - the command summaries;
    - the arguments for each permission option, on a first Turn and on a later one;
    - a PowerShell script standing in for Codex, for stdin, resuming, stopping and the wait for Codex to exit.
  - `ProviderProcessTests`: `CloseInput`.
  - `HistoryViewTests`: the `New conversation` line.
  - `AgentTests`: a Conversation named during its first Turn.

  46 new tests, 244 in all, pass.
- Checked against the real Codex 0.177.4 from the desktop app's Code tab, where, unlike `claude`, it is logged in. A scratch program drove `CodexProvider` rather than the whole app:
  - "list the files here" gave a Tool call ending in `✓` and an answer, and Codex exited by itself 1.1 s after the Turn ended.
  - A resumed Turn, stopped 2 s into `Start-Sleep -Seconds 30`, ended `Interrupted` 89 ms later, with its Tool call `✗`.
  - The next resume remembered the first question.
  - Resuming an unknown ID failed with `Codex can't resume this conversation: …`.
  - No `codex` or `node` process was left running.

**Manual check, for the user.** Use the build from this ticket's commit.

1. Quit any running Sancho with Ctrl+Q; the install can't replace a running Sancho's files.
2. From the repo root, install the build:

   ```powershell
   .\scripts\install.ps1
   ```
3. Open a new terminal, so that it has the new PATH, and start Sancho in a folder to try it in:

   ```powershell
   New-Item -ItemType Directory -Force "$env:TEMP\sancho-codex-check" | Out-Null; Set-Content "$env:TEMP\sancho-codex-check\notes.txt" 'some notes'; Set-Location "$env:TEMP\sancho-codex-check"; sancho
   ```
4. Press Ctrl+N and choose Codex, then the current folder (the first row), then `Read only`.
5. Type `list the files here` and press Enter. You should see:
   - a dim `New conversation` line;
   - `Me (typed): list the files here`;
   - a dim `⚙ Shell  …` line ending in `✓`;
   - an answer that lists `notes.txt`.
6. Type `what did I ask you in my first message?`. The answer quotes the first question.
7. Type `run Start-Sleep -Seconds 60 in PowerShell`. When its `⚙ Shell  Start-Sleep -Seconds 60 …` line shows, press Esc. The line ends in `✗`, `(interrupted)` follows, and `working` goes away at once.
8. Press Ctrl+Q, then run `sancho` again in the same folder. Select the Codex Agent and type `what was the first thing I asked you?`. The answer still quotes the first question, and no new `New conversation` line appears.

When it all works, tick the manual box.

**2026-12-17, decision.** The user kept the code's handling of `error`: an `error` fails the Turn only when the output ends without `turn.completed`, and otherwise it is only logged. The spec's *Codex* section now says so.

**2026-12-21, manual checks.** The user reported that the manual checks are done, so every box is ticked.
