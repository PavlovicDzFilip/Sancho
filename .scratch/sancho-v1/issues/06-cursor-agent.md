# 06 · Cursor Agent

Status: ready-for-agent
Blocked by: 04

Agents on Cursor Agent work the same way as Agents on Claude Code.

## Read first

[spec.md](../spec.md): *Discovery and launching* and *Cursor Agent*. Also read the Claude Code adapter from ticket 04.

## Build

- The Cursor Agent adapter. It launches the Node entry point behind the `cursor-agent` or `agent` shim.

## Done when

- [x] Adapter tests feed recorded stream-json lines and check the Turn events, including a failed `result`. (The lines are samples written from Cursor Agent's code, not recordings: its login had lapsed. See Comments.)
- [x] A test checks the arguments with and without `--force` and `--resume`.
- [x] A Turn longer than the command-line limit fails with a clear error, without starting the process.
- [x] Manual, with a real Cursor Agent: it remembers the previous Turn, Tool calls show, Esc stops a Turn, and a restart resumes the Conversation. A Turn in a folder Cursor Agent has never opened also works, with `--trust` added if Cursor needed it.

## Comments

**2026-12-17, built and committed during the overnight run.** The user hasn't seen it yet. The automated boxes are ticked, the first with a caveat: Cursor Agent's login had lapsed, so no real Turn could run, and the stream-json lines the tests feed are samples written from the installed Cursor Agent's own code, not recordings. The manual box waits for the user, and its steps are at the end. What later tickets should know:

- `CursorAgentConversation` (`Sancho/Providers/CursorAgentConversation.cs`) is the Cursor Agent adapter, a near copy of `CodexConversation`. As ADR-0001 says, every Turn is a process of its own: `-p --output-format stream-json --workspace <directory> --trust [--resume <id>] [--force] <text>`, with stdin closed at once. `Id` stays null until the first Turn's `system` line names the Conversation.
- Finding Cursor Agent: `CursorAgentProvider.FindLaunch(path)` looks for `cursor-agent` on PATH, then `agent`.
  - A `.exe` runs as it is.
  - For the installer's `.cmd` and `.ps1` shims, Sancho runs `node.exe` on `index.js`, as the shims do: from the shim's own folder if both are there, otherwise from the newest folder under `versions\` that has both. Newest goes by the date in the folder's name, then by its build time.
  - When neither works, the Turn tries plain `cursor-agent` and fails with `Could not start Cursor Agent: …`.
- `ProviderLaunch.CommandLineLength(arguments)` (new) counts the command line the way .NET builds it on Windows, and `ProviderLaunch.MaxCommandLineLength` (new) is 32,766. A longer Turn fails with `This turn is too long for Cursor Agent: its command line would be 40,312 characters, and Windows allows 32,766.` and starts nothing.
- Tool call IDs are `<turn>:<call_id>`, as Codex's are, so they stay unique in History. Whether Cursor Agent's `call_id`s repeat across processes couldn't be checked without a real run; they come from the model's stream.
- Questions and choices, where the spec is silent or the installed Cursor Agent differs from it. The user may want some of these changed:
  - No real run: `cursor-agent status` still says `Logged in`, but every Turn, from the Code tab and from the user's own terminal, failed at once with `Error: Authentication required. Please run 'agent login' first, or set CURSOR_API_KEY environment variable.`. Logging in again needs the user, so the adapter follows the installed version's code (2026.10.01-e373342), the old code and `--help`; `build-notes.md` has the details. Once the login works, the samples in `Sancho.Tests/Recordings/cursor-*.jsonl` should be replaced with real recordings.
  - `--trust`: the installed version's code refuses a folder Cursor Agent doesn't trust yet, in print mode, unless `--trust`, `--force` or `--yolo` is passed. So Sancho always passes `--trust`, as the spec says to if Cursor refuses the folder. This wasn't tried on a real folder.
  - A failed `result`: this version never writes one. An error goes to stderr and the process exits with code 1, so a Turn whose output ends without a `result` fails with `Cursor Agent stopped unexpectedly: <last stderr line>`, as Codex's and Claude Code's do. A `result` with `is_error` true, which the spec and the old code describe, still fails the Turn, with its `result` text, else its `error`, else `Cursor Agent reported an error.`.
  - Resuming: given an ID it doesn't know, Cursor Agent opens an empty Conversation instead of refusing it. So `CanResume` is always true, and Sancho can't tell that a Conversation was lost; the Turn after such a resume doesn't get the Instructions. That only happens if Cursor Agent's own store loses the Conversation.
  - Cursor Agent writes its `result` before it saves the Conversation. So, as for Codex, it gets up to 5 seconds to exit by itself after the Turn ends before it is killed, and the Agent shows as working until then.
  - Answers: each `assistant` line is one answer. The success `result` repeats all of them in its `result` field, which isn't shown.
  - Tool names: the key inside `tool_call` without `ToolCall`, capitalized, so `Read`, `Edit`, `Shell`, `Grep`, `Glob`, `WebSearch`; `lsToolCall` shows as `List` and `mcpToolCall` as `MCP`. The summary is the first of these `args` fields that has text: `command`, `pattern`, `globPattern`, `query`, `searchTerm`, `url`, `path`, `description`. An MCP Tool call shows `server.tool`, as for Codex.
  - A Tool call shows `✓` when its `result` holds `success`, or when it has no `result`. Any other outcome, such as `error`, `failure` (a non-zero exit code) or `rejected`, shows `✗`, and so does a Tool call still running when the Turn ends.
  - The shims set `CURSOR_INVOKED_AS` and `NODE_COMPILE_CACHE`; Sancho sets neither, since no environment variable beyond PATH is used without the user's approval. Without the first, Cursor Agent's messages name the command `agent`, as in `Please run 'agent login' first`; `agent` works on this machine too.
- Tests:
  - `ProviderLaunchTests`: `CommandLineLength`, with .NET's quoting cases.
  - `CursorAgentProviderTests`: `FindLaunch` with fake installs, for the order of version folders, a newest version without `node.exe`, `node.exe` next to the shim, `agent` alone, `cursor-agent` before `agent`, and a native `.exe`.
  - `CursorAgentConversationTests`:
    - the three samples in `Sancho.Tests/Recordings/cursor-*.jsonl`, and made-up lines: failed `result`s, output that ends without one (with the real `Authentication required` line), Tool call outcomes, Tool names and summaries, and lines the adapter skips;
    - the arguments for both permission options, for a new Conversation and a resumed one;
    - the command-line limit: one character over it fails without starting anything, and a Turn exactly at it starts;
    - a PowerShell script standing in for Cursor Agent, run with `-File`, for the text as an argument, stdin, resuming, stopping and the wait for Cursor Agent to exit.

  61 new tests, 305 in all, pass.
- Not checked against a real Cursor Agent, because of the login. The tests and samples cover what the installed version's code shows; the manual check below is the first real run.

**Manual check, for the user.** Use the build from this ticket's commit.

1. Cursor Agent's login has lapsed, so log in again first. In a terminal, run this and finish the login in the browser:

   ```powershell
   cursor-agent login
   ```

   `cursor-agent status` isn't a reliable check: it said `Logged in` while every Turn failed with `Authentication required`.
2. Quit any running Sancho with Ctrl+Q; the install can't replace a running Sancho's files.
3. From the repo root, install the build:

   ```powershell
   .\scripts\install.ps1
   ```
4. Open a new terminal, so that it has the new PATH, and start Sancho in a new folder that Cursor Agent has never opened:

   ```powershell
   $folder = Join-Path $env:TEMP "sancho-cursor-check-$(Get-Random)"; New-Item -ItemType Directory $folder | Out-Null; Set-Content (Join-Path $folder 'notes.txt') 'some notes'; Set-Location $folder; sancho
   ```
5. Press Ctrl+N and choose Cursor Agent, then the current folder (the first row), then `Default`.
6. Type `list the files here` and press Enter. You should see:
   - a dim `New conversation` line;
   - `Me (typed): list the files here`;
   - a dim Tool call line, such as `⚙ List  C:\…` or `⚙ Shell  ls`, ending in `✓`;
   - an answer that lists `notes.txt`.

   This also checks the new folder: without `--trust`, Cursor Agent would refuse it, and the Turn would fail with `Workspace Trust Required`.
7. Type `what did I ask you in my first message?`. The answer quotes the first question.
8. With `Default`, Cursor Agent refuses shell commands its settings don't allow (yours allow only `ls`), so the stop needs a second Agent. Press Ctrl+N and choose Cursor Agent, the current folder, then `Force`; it is named after the folder with ` 2` at the end. Type `run Start-Sleep -Seconds 60 in PowerShell`. When its `⚙ Shell  Start-Sleep -Seconds 60` line shows, press Esc. The line ends in `✗`, `(interrupted)` follows, and `working` goes away at once.
9. Press Ctrl+Q, then run `sancho` again in the same folder. Select the first Agent, the `Default` one without ` 2`, and type `what was the first thing I asked you?`. The answer still quotes the first question, and no new `New conversation` line appears.

When it all works, tick the manual box.

**2026-12-21, manual checks.** The user reported that the manual checks are done, so every box is ticked.
