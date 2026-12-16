# 02 · Agents

Status: ready-for-agent
Blocked by: 01

You can create, select, rename and delete Agents, and they come back after a restart. Nothing talks to them yet.

## Read first

[spec.md](../spec.md): all of *Agents*, the first paragraph of *Discovery and launching*, the permission tables under *Claude Code*, *Codex* and *Cursor Agent*, the `agents.json` row under *`~/.sancho`*, and *Modules*.

## Build

- `IProvider` with its name, its permission options (label, explanation, flag) and `IsInstalled()`, plus one adapter per Provider. Tickets 04 to 06 add running Turns.
- `AgentStore` for `agents.json`, and `AgentList` with create, select, rename, delete and save.
- The creation steps as a dialog. On first start, with no Agents, they open by themselves.
- Agent list rows showing name and Provider. Tickets 04 and 07 add the other markers.
- Ctrl+↑ / Ctrl+↓, Ctrl+R and Ctrl+Delete.
- Unavailable Agents at startup.

## Done when

- [x] Tests cover:
  - an `agents.json` round trip;
  - naming (`Sancho`, then `Sancho 2`);
  - Unavailable for a missing directory and for a missing Provider;
  - skipping the Provider step when only one Provider is installed;
  - deleting an Agent deletes its History file.
- [x] Manual: create two Agents in different folders, rename one, and delete the other after the question. After a restart, the remaining Agent comes back with its new name.
- [x] Manual: create an Agent in a temporary folder, delete the folder, and restart. The Agent's row is red, showing `Directory not found: <path>`.
- [x] Manual: a double Ctrl+C quits Sancho while the creation steps are open.

## Comments

**2026-12-16, built (not committed yet).** The automated box is ticked; the three manual boxes need someone at the keyboard. What later tickets should know:

- The `permission` saved in `agents.json` is the option's label in kebab case: Claude Code `default`, `accept-edits`, `plan-only`, `bypass-permissions`; Codex `read-only`, `workspace-write`, `full-access`; Cursor Agent `default`, `force`. `Agent.Permission.Arguments` holds the flags from the spec's tables, for tickets 04 to 06 to add when they start a Turn. The flags were checked against each CLI's `--help` only (*build-notes.md*), not by running a Turn.
- Sancho stops at startup with `Could not load <agents.json path>: <message>` and exit code 1 when `agents.json` is malformed, misses a field, or names a Provider or permission it doesn't know. It never overwrites a file it couldn't read.
- An Agent is Unavailable when its directory is missing (`Directory not found: <path>`), else when its Provider isn't installed (`<Provider> is not installed`). This is checked once, at startup. The reason shows in red in the History panel, as the spec says; ticket 03 builds the real History panel and needs to keep showing it.
- The creation steps start in Sancho's current directory, which Sancho never changes. They skip the Provider step when exactly one Provider is installed; with none, they say so and only Esc works. Hidden and system folders aren't listed. A full path opens when it is pasted, or typed and followed by Enter; typing alone only filters.
- A new Agent is named after its folder, with ` 2`, ` 3` and so on added while the name is taken, ignoring case. A rename refuses a blank name and a name another Agent has, ignoring case.
- On first start the creation steps open from `AddTimeout(TimeSpan.Zero, ...)` in `MainWindow.OpenStartupDialogs`, not from `IsRunningChanged`: a dialog run there can't be ended by a double Ctrl+C (*build-notes.md*). Ticket 07 opens the device picker first, in the same method.
- Dialogs handle their keys in `app.Keyboard.KeyDown` while they are on top, because a `Dialog` closes itself on Enter in a focused field (*build-notes.md*). Their `ListView`s can't take focus. `MainWindow` still handles Ctrl+C first, so a double Ctrl+C quits from any dialog.
- Deleting an Agent asks `Delete agent <name>? (y/n)`, then deletes its History file `history/<id>.jsonl` if there is one. Ticket 03 renames `SanchoHome.HistoryFile` to `HistoryPath`; `AgentList.Delete` uses it. The spec's "Yes stops the Agent's Turn and Shell command" comes with tickets 03 and 04.
- `meMuted`, `othersMuted` and `conversationId` are stored and loaded, but nothing changes them yet. `AgentList` saves after every change, and `Program.cs` saves once more when the main loop ends.
- Test helpers: `TemporaryDirectory` (a folder under `%TEMP%\Sancho.Tests`, deleted on dispose) and `FakeProvider` (a settable `Installed`, two permission options). Dialog tests run without a main loop: `app.Begin` the window and the dialog, then `app.Keyboard.RaiseKeyDownEvent`. Main-window tests run the real loop, as ticket 01's do.
- Beyond the box, the tests cover this ticket's Shortcuts through the main loop (Ctrl+N, Ctrl+R, Ctrl+Delete with y and with n, Ctrl+↑/↓, a click on a row), the creation steps opening by themselves, a double Ctrl+C quitting from them, the red row with its reason, and the dialogs' keys, filtering and paste.
- Checked in a real terminal with a scratch copy (its own lock name, a temp home, the Ctrl+C hint stretched to 30 seconds): the creation steps opened at first start with all three Providers listed, and a double Ctrl+C quit from them. An Agent with a missing folder showed `Directory not found:` and its path, wrapped onto the next rows where the panel was too narrow. A malformed `agents.json` and an unknown Provider each stopped Sancho with the message and exit code 1, and left the file as it was. The terminal tool can only send Ctrl+C, so other keys and the colours weren't checked there.

**2026-12-16, heading fix.** During the manual checks the user found that the Directory step's heading kept showing the folder the step opened in after they moved into another folder. Only the heading was stale: a test confirms that the Agent is created in the folder moved into. `NewAgentDialog.Open` now updates the heading too, and a new test reads the drawn heading after Enter on a subfolder. 74 tests pass.

**2026-12-16, manual checks.** After the heading fix, the user ran the three manual checks, and all of them passed. Every box is ticked. History stays empty until ticket 03, so History and Conversation IDs coming back after a restart are checked there.
