# 08 · Speech into the Queue

Status: ready-for-agent
Blocked by: 07

What you and the other participants say appears as labelled Utterances, in spoken order, in the Queue of every Agent that hears it.

## Read first

[spec.md](../spec.md): *Utterances*, *Transcription and models*, *Where Messages go*, the Queue and status line bullets under *Panels*, and the `Speech/` row under *Modules*.

## Build

- `SpeechModels`: model paths, renaming `models` to `speech-models`, and downloads with progress.
- `Transcriber`:
  - Silero VAD for each input;
  - cuts at about a second of silence and at cross-talk;
  - the non-speech filter;
  - Whisper decoding in windows of at most 28 s;
  - one transcription per input;
  - speech-started and speech-ended signals.
- Routing in `AgentList`:
  - each Utterance goes to every Agent that heard its input for the whole Utterance;
  - the Queue is ordered by start time;
  - the Queue panel shows the `speaking…` line.
- Speech doesn't start Turns yet; that comes in ticket 09.

## Done when

- [ ] `Transcriber` tests with the fake recognizer:
  - splitting at a pause;
  - the "Yes" example from *Utterances* gives three Utterances in order;
  - too-short audio, too-quiet audio and noise-marker text are dropped.
- [ ] Routing tests:
  - an Agent that Muted the input during an Utterance doesn't get it, while other Agents do;
  - the Queue stays in start-time order when transcription finishes out of order.
- [ ] One test decodes a short committed WAV of known words with the real model; Windows' speech synthesizer can make the WAV. The test reads the model from `~/.sancho/speech-models` without writing there, and is skipped when the model isn't present.
- [ ] Manual:
  - speaking fills the Queue with `Me:` lines;
  - in Meeting mode, a video with speech adds `Others:` lines in between;
  - pressing F2 while you're speaking keeps that Utterance out.
