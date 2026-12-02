# Mute Others

Status: **proposed**

## Problem
Sancho already lets the user mute the microphone with F2. In meeting mode
there are two capture streams: **Me** (the microphone) and **Others** (the
system output, i.e. the other participants). There is currently no way to mute
just the Others stream — the only way to stop it is to end meeting capture
entirely, which also stops the Me stream.

A user may want to keep listening to their own voice while temporarily
excluding what the system is playing (for example, during a private aside, or
while a noisy app is outputting audio).

## Proposed behaviour
Add a second mute shortcut (the user called it **F3**) that toggles mute for
the **Others** stream only, available in `--meeting` mode.

- Pressing F3 toggles the Others stream between capturing and muted.
- The Me stream and its F2 mute toggle are unaffected; the two mute states are
  independent.
- The legend/status shows whether the Others stream is muted, just as it
  already reflects the microphone mute state.
- Outside meeting mode there is no Others stream, so F3 does nothing (or is not
  listed in the legend).

## Considerations
- Mute policy (user guidance, 2026-12-02): stopping capture of the system
  output is the preferred meaning of muted **if** capture can be restarted
  quickly when F3 is pressed again. If restarting is slow, keep capturing and
  suppress delivery of the Others transcriptions instead. Measure the restart
  latency before choosing; prefer stopping capture when resume is fast.
- The Me/Others labelling and the microphone mute shortcut already exist, so
  this is an extension of the existing meeting-mode controls rather than a new
  mode.
- The status/legend must make the muted state unambiguous, so the user doesn't
  mistake a muted Others stream for one that has stopped receiving audio.
