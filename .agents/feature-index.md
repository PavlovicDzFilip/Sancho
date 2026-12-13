# Feature index

A short catalog of what Sancho does and why. One entry per feature: **what it does
now** and **why it is there**. Two or three lines each — the detail belongs in the
spec and the code, not here.

The `product` agent reads this before writing a new spec and adds the new entry after.
If a request contradicts an existing entry, surface the conflict instead of diverging.

## Features

### multi-agent — shipped
**What it does now:** One process hosts independent agent workspaces with shared capture/recognition and per-agent sessions, queues, mutes, input, and UI state. New Agent lets backend agents share working directories while keeping separate sessions and runtime state. `--agent` remains the default.
**Why it is there:** Running one process per project duplicated capture/model memory and forced manual terminal switching; agents should be available on demand without editing a roster and restarting.

### agent-navigation — shipped
**What it does now:** Tab is inert; Shift+Tab selects the next agent in roster order with wraparound. Ctrl+N opens the New Agent picker; Ctrl+Delete removes the selected agent and its persisted roster entry. Panel focus navigation is removed.
**Why it is there:** Panel focus was modal and obscured the selected agent; direct agent cycling and removal make roster management available from the keyboard while Ctrl+N retains agent creation.

### empty-roster-new-agent-dialog — shipped
**What it does now:** When the display is interactive, keyboard input is available, and the roster is empty at startup or after deleting its final agent, the New Agent dialog opens automatically; plain output and redirected-input behavior are preserved.
**Why it is there:** An empty roster has no agent to work with, so the next creation step should be presented immediately.

### same-directory-agents — shipped
**What it does now:** Backend-backed workspaces can use the same working directory while retaining distinct names, backend sessions, and runtime state.
**Why it is there:** Multiple agents can work in the same project directory without sharing session history or runtime state.

### agent-launch-settings — shipped
**What it does now:** New Agent provides a backend options textbox per workspace. Multi-agent launches use only saved per-agent options; legacy global `-- ...` remains single-agent only and is stored on the original workspace when a run transitions to a roster.
**Why it is there:** Agents that share a process need independent launch permissions and backend flags that persist with their roster entry.

### codex-resume-error-routing — shipped
**What it does now:** Codex resume selection avoids sub-agent threads using only session data that identifies resumable root sessions; failures remain in agent history without duplicate terminal output.
**Why it is there:** Resuming a sub-agent thread can fail with Codex's unloaded-sub-agent error, and direct console logging duplicates errors already shown in history.

### agent-panel-single-line — shipped
**What it does now:** Each Agents panel row shows the agent name and mic state, plus the Others state for agents subscribed to Others audio. Selection is marked decoratively; row numbers and agent activity labels are omitted.
**Why it is there:** The two-line roster consumed space and showed agent activity details beyond the identity and audio states the user wants at a glance.

### session-rename — shipped
**What it does now:** Ctrl+R renames the selected workspace's persisted roster label without changing its backend thread identity.
**Why it is there:** Users need to distinguish active sessions by names they choose rather than directory-derived defaults.

### new-agent-picker-visibility — shipped
**What it does now:** The New Agent directory picker lists and navigates directories, keeps its context and controls within the terminal, clearly marks the visible selection while scrolling, and Enter confirms the highlighted directory.
**Why it is there:** Clipped content, weak selection feedback, and Enter not selecting a directory made agent creation difficult to complete.

### whisper-hallucination-silence — shipped
**What it does now:** Silence, room tone and steady low-level noise produce no
transcript line or agent turn; real speech still passes.
**Why it is there:** Quiet-idle audio was emitting plausible phantom lines, which the
agent acted on as if spoken.

### typed-input — shipped
**What it does now:** A single-line input row in the workspace; printable characters,
Backspace, Enter to send and Esc to clear. A commit is handled exactly like one
completed spoken utterance in every mode (queued and batched for agents, labeled `Me:` in
meetings, or printed as plain `💬`). A leading `!` runs a local shell command
and a leading `/` is sent to the agent verbatim (see typed-commands). A stopped or
redirected run keeps the draft and sends nothing.
**Why it is there:** Sancho was speech-only, so a user who could not talk — in a
meeting, a shared room or on a call — had no way to send a message.

### short-word-recall — active
**What it does now:** Intended: single words ("Ok", "Right", "Yes", "No", "Stop",
"Thanks") are delivered like longer speech, judged only by level contrast against the
noise floor. In progress.
**Why it is there:** The phantom-suppression gate was tuned for multi-syllable speech;
its duration and shape tests silently dropped real one-syllable utterances.

### local-stt — shipped
**What it does now:** Transcription runs fully on-device via sherpa-onnx offline whisper
with silero VAD; no network and no OpenAI backend. Model size is selectable
(tiny, base, small, medium).
**Why it is there:** Sancho is meant to be fully offline — audio and text never leave
the machine.

### spectre-workspace — shipped
**What it does now:** The interactive terminal is a Spectre.Console workspace: a
full-height left help/controls panel (1/4 width), a scrollable chat history, one pinned
status row, a queue panel growing to a cap, and a bordered input panel at the bottom.
Redirected output stays a plain line stream.
**Why it is there:** The hand-rolled single-column display has no persistent help, no
separated queue and no way to reread earlier chat once the full screen is taken over; the
user chose Spectre Panels and discarded the earlier two-pane implementation.

### chat-scroll-indicator — shipped
**What it does now:** When chat history extends beyond the visible pane, the pinned
status row shows a dim right-aligned cue: `▲ more above` when older lines are hidden
above, `▼ more below` when newer lines are hidden below (both when mid-history).
Absent when the chat is empty or fits. Updates on every scroll and repaint.
**Why it is there:** Users rereading history could not tell that earlier lines existed
above or how to return to the newest after scrolling up. Extends spectre-workspace;
implemented in `ScrollViewport` (hidden-row facts) and `WorkspaceView` (one-row cue).

### scroll-render-cache — shipped
**What it does now:** The workspace keeps chat and queue rows pre-folded to the pane
width; scrolling, mute and status-only repaints only window over them. Folding
recomputes on a width change and incrementally for appended lines. Scroll cost is
independent of chat history length (~4–5 ms flat from 100 to 2000 lines).
**Why it is there:** Every scroll repaint re-folded the whole 2000-line chat on the
keyboard thread (~548 ms at capacity), so scrolling stalled and worsened with session
length. Extends spectre-workspace; must preserve chat-scroll-indicator's row totals.

### agent-meeting-mode — shipped
**What it does now:** New Agent lets each workspace opt into Others audio and starts loopback capture on demand; `--meeting` is removed. Capture failures retain the desired setting for retry, leave the runtime unsubscribed, and do not stop mic or other agents.
**Why it is there:** A user may want only selected agents to receive and respond to meeting audio.

### notes-mode-removal — shipped
**What it does now:** Notes mode and `--notes` are removed. Legacy `notes: true` and `mode: "notes"` roster entries are dropped when the roster loads; existing note files are untouched.
**Why it is there:** Workspaces are configured per agent, with no separate process-wide Notes mode.

### meeting-others-mute — shipped
**What it does now:** When a workspace has Meeting enabled, F3 mutes its Others/system-output stream at the
capture boundary, independent of F2 on the microphone. Either or both streams can be
muted; status and hints show all four states; outside meeting mode F3 is a no-op.
**Why it is there:** The far side of a meeting could not be silenced without stopping
Sancho, so their audio stayed in the transcript and queue.

### tool-call-collapse — shipped
**What it does now:** A run of successive tool calls renders as one dim line —
`🔧 Tool Call <details>` with ` (+N)` for extra calls and ` ✗` if any failed — emitted
when the run closes. Per-call result lines are gone.
**Why it is there:** A busy agent flooded the chat with one line per call and result,
burying the assistant's actual reply.

### typed-commands — shipped
**What it does now:** In typed input, a trimmed draft beginning with `!` runs the
remainder in PowerShell (Windows) or `sh -c` (Unix) in the run directory; its sanitised,
capped output renders in chat only, never sent to the agent, with a dim
exit line on failure. A draft beginning with `/` is forwarded byte-for-byte to the agent
as its own unbatched message. Prefixes are typed-only, so ASR text can never run a
command.
**Why it is there:** Users needed to run a quick local command or invoke an agent
skill/command without leaving the chat, without speech accidentally executing a shell.

### agent-subagents — shipped
**What it does now:** The Agents panel shows verified Codex subagents under their parent as selectable child rows. Shift+Tab cycles the flattened hierarchy and typed input targets the selected child only; child rows are ephemeral and Ctrl+Delete dismisses one until restart.
**Why it is there:** Users need to see the child sessions created by an agent and, as previously requested, inspect and communicate with them directly.

## Conflicts

Cross-feature conflicts that needed a decision, so the next request does not relitigate
them:

- **Meeting mute** — C-4's "only the mic is muted; Others keeps transcribing" holds by
  default. F3 may mute Others too; F2 never affects Others. Decided 2026-12-04.
- **Typed commands** — C-9's typed+spoken detection, queued `!`, and mergeable `/` are
  superseded: detection is typed-only (ASR consent), `!` runs immediately, and `/` is
  never joined behind speech. C-8/C-19's verbatim forwarding still holds. Decided 2026-12-04.
### shared-agent-workflow — shipped
**What it does now:** Claude and Codex use one canonical set of project and role instructions, portable skills, shared handoffs, feature index and workflow notes under `.agents/`. Tool-specific files provide only native discovery metadata and pointers.
**Why it is there:** Maintaining separate role prompts and handoff paths makes cross-tool work drift and prevents either tool from seeing the same task history.


### hold-while-speaking - shipped
  **What it does now:** Finalized speech waits for a per-stream four-second quiet
  period and for queued capture and active decoding to clear; typed commits use
  their own prioritized send lane.
  **Why it is there:** A completed segment should not trigger an agent turn while
  the speaker is continuing or captured audio is still awaiting transcription.
