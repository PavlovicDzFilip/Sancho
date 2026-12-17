# 04 · Claude Code Turns from typed Messages

Status: ready-for-agent
Blocked by: 03

You type to a Claude Code Agent and watch its answers and Tool calls arrive. After a restart it still remembers the Conversation.

## Read first

- [spec.md](../spec.md):
  - all of *Talking to Agents* except *Shell commands and `/` lines*;
  - *Discovery and launching* and *Claude Code*;
  - the Agent list, status line and Queue bullets under *Panels*;
  - *Threads*.
- [ADR-0001](../../../docs/adr/0001-providers-through-their-own-headless-modes.md).

## Build

- `IConversation`, `IProvider.Open` and the Claude Code adapter.
- The Queue and the Turn rule for typed Messages in `Agent`:
  - Enter sends at once when the Agent is idle; otherwise the next Turn goes as soon as the current one ends.
  - Keep the whole rule in one method, so ticket 09 can add the speech conditions there.
  - Ctrl+L clears the Queue.
- *What a Turn sends*. This includes writing the default Instructions to `~/.sancho/.sancho.md` when the file is missing.
- History events for Turns.
- Saving the Conversation ID in `agents.json`. For Claude Code, Sancho knows the ID before the Turn starts.
- Esc and Ctrl+C stop the Turn, and so does deleting the Agent. Ctrl+Q asks first when an Agent is working; a double Ctrl+C quits without asking.
- *Stopping and failures*, including a Conversation that can't be resumed.
- On screen:
  - the working and unseen-output markers in the Agent list;
  - `working m:ss` in the status line;
  - the Queue panel for typed Messages, including its `+N more` line.
- Colours, added after the first manual checks: in History and the Queue panel, Me's Messages are cyan, Others' magenta and answers orange; Tool calls stay dim.

## Done when

- [x] `Agent` tests with a fake Provider:
  - Enter on an idle Agent starts a Turn;
  - a Message typed during a Turn goes right after it;
  - the Instructions come only on the first Turn of a new Conversation;
  - a failed Turn isn't sent again, and the next Turn resumes;
  - a Conversation that can't be resumed is replaced by a new one, Instructions first;
  - History events are written in order.
- [x] Claude Code adapter tests feed recorded stream-json lines, saved as test files from a real run, and check the Turn events, including a failed `result`.
- [x] Manual, with a real Claude Code Agent:
  - "list the files here" shows Tool call lines ending in `✓`;
  - after a restart, "what did I just ask you?" gets a correct answer;
  - Esc stops a long task, and History shows `(interrupted)`; Ctrl+C does the same;
  - with Turns running in two Agents, Ctrl+C stops only the Selected Agent's.
- [x] Colour tests, added after the first manual checks:
  - `HistoryView` gives Me's Messages, typed or spoken, Others' Messages and answers each their own style, and Tool calls stay dim;
  - the History and Queue panels draw Me's lines cyan, Others' magenta, answers orange and Tool calls dark grey.
- [x] Manual, added after the first manual checks:
  - in History, `Me (typed):` lines are cyan, answers orange and Tool call lines dim;
  - a Message typed while a Turn runs is cyan in the Queue panel.

## Comments

**2026-12-16, built (not committed yet).** The two automated boxes are ticked; the manual box needs someone at the keyboard. What later tickets should know, tickets 05–07 above all:

- The Turn seam: `IProvider.Open(directory, permission, conversationId)` starts nothing and returns an `IConversation` (`Sancho/Providers/IConversation.cs`) with `Id`, `CanResume`, `RunTurn(text, cancellationToken)` and `Dispose`. `RunTurn` streams `HistoryEvent`s and always ends with a `TurnEnded`; cancelling the token ends it `Interrupted`. The Agent keeps one `IConversation` across Turns, and disposes it when the Agent is deleted, at quit, and when `CanResume` is false after a Turn. Codex and Cursor Agent still throw `NotSupportedException` from `Open`, which the Agent shows as a failed Turn (`Sancho can't talk to Codex yet.`); tickets 05 and 06 replace those stubs.
- The Conversation ID: the Agent reads `IConversation.Id` after `Open`, before each Turn event and when the Turn finishes. A new value is recorded as `ConversationStarted` and saved to `agents.json` at once (`AgentList` saves on `Agent.ConversationIdChanged`). Sancho chooses Claude Code's ID at `Open`, so `New conversation` comes before the Turn's Messages. Codex and Cursor Agent learn theirs during the Turn, so their `New conversation` line will land inside the Turn's block, after the Messages; ticket 05 should check that it reads well.
- `Sancho/Providers/ProviderProcess.cs` is the process plumbing for every Provider: a hidden console of its own (`CreateNoWindow`, so a Ctrl+C in Sancho never reaches it), UTF-8 without a byte order mark on all three streams, stdout lines in a channel, stderr logged at Warning with its last line kept for errors, a write that never throws, and a `Dispose` that kills the process tree once.
- `ClaudeCodeConversation` is the Claude Code adapter. One `claude -p` per Agent, kept between Turns: `--session-id` for the first process of a new Conversation, `--resume` for every later one. A failed Turn kills the process, so the next Turn starts a fresh one that resumes. A stop writes the interrupt `control_request`, and kills the process if no `result` comes within 3 seconds; an interrupted Turn keeps the process. `ReadTurnAsync` and `Translate` take lines, so tests feed them recorded output: `Sancho.Tests/Recordings/*.jsonl` are real Claude Code output, cut to one Turn each, with paths, the model and provider names, and thinking signatures replaced. Codex's and Cursor Agent's tests can follow `ClaudeCodeConversationTests`.
- What a Turn sends: `Agent.TurnText` puts the Instructions first on a new Conversation's first Turn, with `\n` line endings even when `.sancho.md` has `\r\n`, then one Message per line with its label. `Instructions` (`Sancho/Storage/Instructions.cs`) writes the default file at startup when it's missing, and again before a Turn that needs it.
- Ticket 07: an Agent list row is `{Name} ({Provider})`, then ` ⚙` while the Agent works, then ` •` for unseen output when it isn't selected (`AgentListView.RowText`); add the Muted and Meeting mode markers after these. `MainWindow.ShowStatus()` builds the status line from parts joined by three spaces, `working m:ss` and then the Ctrl+C hint; Me and Others go there.
- Ticket 09: `Agent.StartTurnIfReady()` holds the whole Turn rule and runs whenever something changes, including right after a Turn ends; add the speech conditions there. `QueuePanel.Lines` is where `Me: speaking…` goes. The panel takes at most 5 rows, with a dim `+N more` first when the Queue holds more Messages than fit.
- The login: the user's `claude` gets its login from their terminal's environment, which a Sancho started there passes on (Sancho leaves the environment alone). The Claude desktop app's Code tab doesn't have it: there `claude auth status` says `"loggedIn": false`, and Turns fail with `Not logged in · Please run /login`. So real checks run from the user's own terminal, where `claude auth status` can be trusted.
- Choices where the spec is silent, which the user may want changed:
  - Esc or Ctrl+C ends the Turn, and typed Messages still in the Queue then go at once in a new Turn, because the Turn rule is checked right after a Turn ends. Ctrl+L drops them first.
  - The quit question says `1 agent is working. Quit? (y/n)` for one Agent and `<N> agents are working. Quit? (y/n)` for more.
  - A `claude` found as a `.cmd` (an npm install) starts through `cmd.exe`; that wasn't tried with a real npm install. A `.ps1` can't be started, and the Turn fails with `Could not start Claude Code: …`.
- Tests: `AgentTests` (the Turn rule, the Queue, the Instructions, failures and resuming, with `FakeProvider` and `FakeConversation`), `InstructionsTests`, `ClaudeCodeConversationTests` (the six recordings and made-up lines), `ProviderProcessTests` (PowerShell standing in for a Provider), `QueuePanelTests`, and `MainWindowTests` for the Queue panel, Ctrl+L, `working m:ss`, the markers, Esc and Ctrl+C during a Turn, and the quit question. 195 tests pass.
- Checked against the real `claude` 2.1.349 from the user's terminal, with a scratch program driving the adapter rather than the whole app: "list the files here" gave a Tool call ending in `✓` and an answer; a Turn stopped after 3 seconds ended `Interrupted` 21 ms later; a new process with `--resume` remembered the first question; no `claude` was left running.

**2026-12-16, manual checks.** The user ran the manual checks with the installed build and reported that it works, so every box is ticked. They then asked for each participant's Messages to show in a colour of its own; the spec has no colour rule for them yet.

**2026-12-17, colours.** At the user's request, each participant's lines have a colour of their own, and the spec's *Panels* section now says so: Me's Messages, typed or spoken, are cyan, Others' magenta, and answers orange; Tool calls stay dim. `HistoryLineStyle` gained `Me`, `Others` and `Agent`. `HistoryView.MessageLine` gives a Message its line, and the Queue panel uses it too. `Sancho/UI/HistoryColors.cs` maps each style to its colour for both panels. Orange is a 24-bit colour, RGB(255, 165, 0); in 16-colour mode Terminal.Gui shows it as yellow. Ticket 07 can take Me's and Others' colours from `HistoryColors` for the status line, and ticket 09's `Me: speaking…` and `Others: speaking…` lines should use the `Me` and `Others` styles. The colour tests box is ticked, and 198 tests pass; the new manual box waits for the user.

**2026-12-17, colour check.** The user checked the colours in the installed build and said they look right, so every box is ticked.

**2026-12-17, decision.** The user kept the choice above: after Esc or Ctrl+C, Messages still in the Queue go at once in a new Turn, and pressing Ctrl+L before stopping drops them. The spec's *Stopping and failures* now says so; with speech (ticket 09), queued Messages go as soon as the Turn rule allows, at once if one of them is typed. It also gives the quit question's singular form as built, `1 agent is working. Quit? (y/n)`.
