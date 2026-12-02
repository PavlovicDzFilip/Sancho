# Spoken agent replies — text-to-speech (idea only)

Status: **captured, not planned, not started.** No work until the user asks.

Idea as described by the user (2026-11-29):

- Read the agent's replies aloud through the headphones (text-to-speech), so the
  user can step away from the screen and still follow the conversation while
  wearing headphones.

Open questions:

- Engine: OS-native (Windows SAPI, macOS `say`, Linux `espeak-ng` / `spd-say`) or a
  bundled cross-platform TTS. The project is offline-only, so no cloud TTS.
- What is spoken: assistant text only; tool output, errors and hints stay visual.
- Interaction with mute (F4/F2) and pause: should spoken replies stop when muted?
- Meeting mode: speak both labelled streams, or only the active one?
- Queueing and barge-in: what happens when a new reply starts mid-speech?
- The transcript stays the source of truth; speech is an additional output channel.

Cross-platform: must work on Windows, macOS and Linux.
