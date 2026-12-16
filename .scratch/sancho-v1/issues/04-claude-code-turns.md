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

## Done when

- [ ] `Agent` tests with a fake Provider:
  - Enter on an idle Agent starts a Turn;
  - a Message typed during a Turn goes right after it;
  - the Instructions come only on the first Turn of a new Conversation;
  - a failed Turn isn't sent again, and the next Turn resumes;
  - a Conversation that can't be resumed is replaced by a new one, Instructions first;
  - History events are written in order.
- [ ] Claude Code adapter tests feed recorded stream-json lines, saved as test files from a real run, and check the Turn events, including a failed `result`.
- [ ] Manual, with a real Claude Code Agent:
  - "list the files here" shows Tool call lines ending in `✓`;
  - after a restart, "what did I just ask you?" gets a correct answer;
  - Esc stops a long task, and History shows `(interrupted)`; Ctrl+C does the same;
  - with Turns running in two Agents, Ctrl+C stops only the Selected Agent's.
