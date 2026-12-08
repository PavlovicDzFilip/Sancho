# Fun Mode

Status: **proposed** (speculative, undecided)

## Problem
Sancho is a voice-driven agent loop: it captures speech, transcribes it, and
hands turns to an agent. That same loop could drive experiences other than
chat, but there is currently no way to present anything except the normal
transcript/agent conversation.

## Proposed direction
A "fun mode" that effectively starts a game, reusing the same underlying
Sancho loop — speech capture, transcription and the agent — but presenting a
game UI instead of the usual chat view. The two-pane workspace is the UI
foundation this would build on. It will be enabled by a command-line flag; the
flag name and its options are deferred.

This is an early, speculative idea and is explicitly undecided: the game
itself, the shape of the game UI, and how much of Sancho's normal chat, queue
and input behaviour it replaces are all open questions. It will be explored
later rather than designed now.

## Considerations
- Entry is a launch flag, not an in-run toggle (user guidance, 2026-12-02).
  The flag name and any options are deferred until the feature is addressed.
- Open question: what the game actually is, and what role speech and the agent
  play in it.
- Open question: how much of the normal chat/queue/input surface a game mode
  replaces, and whether the usual conversation remains available alongside it.
- Open question: how the game UI maps onto the two-pane workspace — same panes
  with different content, or a distinct presentation within the same
  foundation.
- Speculative and undecided; no behaviour is committed by this note.

