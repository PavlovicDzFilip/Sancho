# Input Disconnect

Status: **proposed**

## Problem
Sancho captures audio from an input device — the microphone everywhere, and in
`--meeting` mode the system output as well. If that input device disappears
mid-run (headset unplugged, Bluetooth drop, device switched or disabled), the
behaviour is undefined today: capture may stop, transcription may go silent, or
a restart may pick a different device. The user is left unsure what the right
outcome should be.

## Proposed direction
Deliberately undecided in the details, but the goal is clear: detect the loss,
make it visible in the UI, and recover deliberately rather than crashing or
silently recording nothing.

Candidate outcomes to weigh:

- re-open the same device automatically once it comes back;
- fall back to the current default device;
- ask the user to choose an input device again (re-prompt).

The user is not certain that re-prompting is the right choice mid-run, so the
preferred outcome remains open.

This overlaps the already-recorded `audio-device-recovery` idea in the other
open ideas PR (#8). Treat it as the same problem, with the added question of
whether a re-prompt is acceptable mid-run.

## Considerations
- Meeting mode has two inputs; a device loss may affect one or both, and the
  Me/Others streams may need to recover independently.
- Notes mode should behave sensibly too, not just the chat/meeting pipelines.
- The agent session and its session state should stay alive across a device
  change; losing the input should not end the conversation.
- Avoid prompt spam if the device flaps (reconnects repeatedly).
- Cross-platform capture backends differ (NAudio on Windows, ffmpeg elsewhere),
  so behaviour and recovery need to be consistent across them.
- Transcript continuity and what the user sees: a visible gap or notice is
  better than silent capture, but the display should make clear whether audio
  is being captured again.

