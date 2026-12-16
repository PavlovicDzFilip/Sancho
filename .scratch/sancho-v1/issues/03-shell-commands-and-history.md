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

- [ ] `HistoryFile` tests:
  - a round trip;
  - an unfinished Turn is closed as interrupted;
  - trimming keeps whole entries and ends under 750 KB.
- [ ] `HistoryView` tests:
  - a Tool call pair becomes one line ending in `✓` or `✗`;
  - a running Tool call ends in `…`;
  - a `.` answer is hidden;
  - a failed Turn shows its error;
  - an interrupted Turn shows `(interrupted)`.
- [ ] `ShellCommandRunner` tests:
  - output and exit code;
  - output is cut at 500 lines, and the cut is noted;
  - cancelling kills the process tree.
- [ ] Manual:
  - `!dir` and `!git status` show their output;
  - `!exit 3` shows `exit 3`;
  - Esc stops `!ping -t localhost`, and so does Ctrl+C;
  - the output is still there after a restart;
  - `/compact` shows the note, and the note is gone after a restart.
