# 03 · Shell commands and History

Status: ready-for-agent
Blocked by: 02

Typing `!dir` runs it in the Selected Agent's directory. The output lands in that Agent's History and is still there after a restart.

## Read first

[spec.md](../spec.md): *Shell commands and `/` lines*, the History and input line bullets under *Panels*, *History events*, *Threads*, and the Ctrl+C and `CreateNoWindow` bullets under *Stopping and failures*. Also read [ADR-0004](../../../docs/adr/0004-history-is-an-event-log.md).

## Build

- The input line as *Panels* describes. Esc clears its text; on an empty line, Esc stops the Selected Agent's Shell command. Ctrl+C stops it at any time.
- `ShellCommandRunner`, and Shell commands as the spec describes them. Their output reaches the UI thread through `IMainThread`, which this ticket adds.
- Deleting an Agent, or quitting, kills its running Shell command.
- `/` lines and their note.
- `HistoryFile`, which appends, loads, closes unfinished Turns at startup, and trims. Rename `SanchoHome.HistoryFile(Guid)` to `HistoryPath(Guid)` first, so the path method and the new class don't share a name.
- `HistoryView`, covering every event in the table, even though only Shell commands produce events so far.
- The History panel: the Selected Agent's History, scrolled with PgUp / PgDn and Ctrl+End, following new lines until you scroll up.
- Any other typed text is ignored until ticket 04.

## Done when

- [x] `HistoryFile` tests:
  - a round trip;
  - an unfinished Turn is closed as interrupted;
  - trimming keeps whole entries and ends under 750 KB.
- [x] `HistoryView` tests:
  - a Tool call pair becomes one line ending in `✓` or `✗`;
  - a running Tool call ends in `…`;
  - a `.` answer is hidden;
  - a failed Turn shows its error;
  - an interrupted Turn shows `(interrupted)`.
- [x] `ShellCommandRunner` tests:
  - output and exit code;
  - output is cut at 500 lines, and the cut is noted;
  - cancelling kills the process tree.
- [x] Manual:
  - `!dir` and `!git status` show their output;
  - `!exit 3` shows `exit 3`;
  - Esc stops `!ping -t localhost`, and so does Ctrl+C;
  - the output is still there after a restart;
  - `/compact` shows the note, and the note is gone after a restart.
- [x] Manual, added after the first manual checks:
  - close the terminal tab or window while `!ping -t localhost` runs, and `Get-Process ping` then shows nothing;
  - start Sancho again, and History shows that ping with `(interrupted)`.

## Comments

**2026-12-16, built (not committed yet).** The three automated boxes are ticked; the manual box needs someone at the keyboard. What later tickets should know, ticket 04 above all:

- History lives in `Sancho/History/`. `HistoryEvent.cs` has one record per row of the spec's *History events* table, plus `Notice`, which History shows but never saves (it has no `[JsonDerivedType]`, so `HistoryFile` can't write it). `HistoryFile` appends one JSON line per event and loads them, skipping a line it can't read. At startup it closes an unfinished Turn by appending `TurnEnded(Interrupted)`. Above 1 MB it trims the file to under 750 KB, keeping whole Turns. `HistoryView` turns events into `HistoryLine`s (text plus a Normal, Dim or Error style), which the History panel draws.
- `HistoryView` already renders every event in the table, Turns and Tool calls included, so ticket 04 only has to record events. A Tool call is one dim line, `⚙ <tool>  <summary>`, ending in `✓`, `✗` or `…`, matched to its finish by id. An answer that is only `.` is hidden. A failed Turn shows its error in red, or `Turn failed` without one; an interrupted Turn shows `(interrupted)`; a completed Turn adds nothing. A blank line separates blocks: a Turn, a Shell command, a notice, `New conversation`. `Message` and `MessageLabel` live in `Sancho.History` for now.
- Each `Agent` owns its History: `LoadHistory()` (called by `AgentList.Load` for every Agent, Unavailable ones too), `SendTypedLine(line)`, `Stop()`, `Close()`, `HistoryLines()`, and a `Changed` event. `AgentList.Changed` relays it, so the Agent list and the History panel redraw on every change. Ticket 04 records Turn events with the private `Record(HistoryEvent)`, which adds the event, appends it to the file, and on an IO error shows `Could not save History: …` in red. Notices go through `ShowNotice`. `SendTypedLine` returns false for a typed line that is neither `!` nor `/` (`// Typed Messages come with ticket 04.`): ticket 04 queues typed Messages there. `Stop()` (Esc on an empty line, the first Ctrl+C) has `// Ticket 04 stops the Turn here too.` `Close()` (deleting the Agent, quitting) kills the running Shell command and waits up to 3 seconds for it.
- Everything in `Agent` runs on the UI thread. Work from other threads comes back through `IMainThread.Post`. `ApplicationMainThread` calls `app.Invoke`; tests use `InlineMainThread`, which runs the work at once on the calling thread. A Shell command runs inside `Task.Run`, not as an `await` on the UI thread: `app.Run` installs a `SynchronizationContext`, and `Close` blocks the UI thread at quit while it waits for the task (*build-notes.md*). Ticket 04's Provider processes need the same. At quit, `Program.cs` calls `agents.CloseAll()` after `app.Run` returns, then `agents.Save()`.
- `ShellCommandRunner` runs `pwsh` if it's on PATH, otherwise `powershell.exe` (5.1 on this machine), with `-NoProfile -NonInteractive -Command`. UTF-8 output is set on a line of its own, `CreateNoWindow = true`, and standard input is closed. stdout and stderr are read together and cleaned up: escape sequences removed, tabs turned into four spaces, a line redrawn with `\r` keeping its last state, trailing spaces trimmed. It keeps 500 lines or 64 KB and counts the rest. Stopping kills the whole process tree from the cancel `catch`, not from a cancellation callback, which can be dropped (*build-notes.md*). The Shell command is done when PowerShell exits: a program it started that keeps the output open, such as Notepad or one started with `Start-Process -NoNewWindow`, is read for 1 more second, then left running.
- A Shell command is saved when it ends. If Sancho is killed outright while one runs, for example with Task Manager's End process, nothing is saved for it, and the Shell command keeps running.
- Closing the terminal quits like a double Ctrl+C. The user asked for this after the first manual checks and wanted nothing Windows-specific, so it uses .NET's `PosixSignalRegistration`, which reports a closed console as SIGHUP on Windows too. `Program.cs` registers SIGHUP and SIGTERM. The handler asks the main loop to `QuitAtOnce` (now `internal` on `MainWindow`), then waits up to 4 seconds while the main thread stops the Shell commands, saves `agents.json` and logs `Sancho stopped`. Windows ends the process about 5 seconds after its console closes, so ticket 04's Provider processes are covered only if quitting kills them within that time. The main thread releases the waiting handler before the registrations are disposed, because on Windows disposing one waits for its running handler (*build-notes.md*).
- Checked by closing a pseudoconsole, which is what Windows Terminal does when a tab closes. Before the change, Sancho ended 20 ms after the close, saved nothing, and its `ping` kept running. After it, Sancho ended 0.2 seconds after the close and logged `Quitting after SIGHUP` and `Sancho stopped`. The `ping` was gone, and after a restart History showed it with `(interrupted)`.
- The History panel (`HistoryPanel`) draws its rows itself, wrapped at spaces with long words cut, and follows new lines until PgUp. PgDn back to the bottom, or Ctrl+End, follows again. Selecting another Agent shows its newest lines. An Unavailable Agent shows only its reason, in red, as ticket 02 asked.
- The input line: Enter hands the line to the Selected Agent and clears it if taken. Esc clears it, or on an empty line stops the Selected Agent's Shell command. The first Ctrl+C stops it whatever the line holds, then shows the quit hint. A paste keeps all its lines, joined with spaces (`IApplication.Paste` and `InsertText(..., useOldCursorPos: false)`, *build-notes.md*).
- Choices where the spec is silent, which the user may want changed:
  - A stopped Shell command is saved with no exit code and shows `(interrupted)`; a non-zero exit shows `exit N`.
  - A Shell command typed while another runs waits, shown dim as `! <command>  (waiting)`. Esc and Ctrl+C stop only the running one, so the waiting ones run next.
  - The live output is capped like the saved output.
  - A Shell command that can't start shows a red notice that isn't saved.
  - A typed line that is neither `!` nor `/` stays in the input line, ignored until ticket 04.
- Tests: `HistoryFileTests`, `HistoryViewTests`, `ShellCommandRunnerTests` (real PowerShell), `AgentTests` (real PowerShell with `InlineMainThread`; they wait on `Agent.Changed`, subscribed before acting, never by polling), `HistoryPanelTests` (drawing without a main loop), and `MainWindowTests` that run the real loop with `ApplicationMainThread` and stop at 600 iterations, about 30 seconds. Every test that starts a process stops it in a `finally`, and `ping -n 30` stands in for the manual check's `ping -t`. 135 tests pass.
- Checked in a real terminal with a scratch copy (its own lock name, a temp home, the Ctrl+C hint stretched to 30 seconds, and two Shell commands queued at start, since the terminal tool can't type): `ping`'s output streamed into History and the second command showed as waiting. One Ctrl+C stopped `ping` with `(interrupted)` and let the waiting command run, and a second Ctrl+C quit. No `ping` was left, and after a restart both commands and their output were back. Typing, Esc, PgUp and the colours weren't checked there.

**2026-12-16, manual checks.** The user ran the manual checks with the installed build, and all of them passed. Afterwards the user asked for closing the terminal to stop running Shell commands too. That was added with a manual box of its own. The user checked it in Windows Terminal, and it passed too, so every box is ticked.
