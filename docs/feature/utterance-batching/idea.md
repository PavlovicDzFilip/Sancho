# Utterance batching — wait until the user is done speaking (idea only)

Status: **captured, next to implement (2026-11-29).** No work until the user asks.

Idea as described by the user:

- Today each completed utterance is sent to the agent immediately, so when the user
  keeps talking the agent "runs away" with the earlier part and answers before the
  thought is finished.
- Desired: while the user is still speaking — the transcription is running for the
  next utterance or the microphone still has input — do not send. Wait until the user
  has stopped, then send all of the accumulated utterances to the agent as one
  message, and expect one response.

Open questions:

- **"Done" signal:** a quiet gap after the last completed utterance (how long?), or an
  explicit gesture? The transcriber already marks utterance end; this needs a higher,
  conversational pause threshold.
- **Scope:** assistant mode only, or also `--meeting` / `--notes`? Notes has no agent
  turn; meeting has two streams.
- **Typed input:** do typed messages join the batch, or send immediately because they
  are deliberate?
- **Join format:** concatenate the utterances into one message (space/newline)? Keep
  the individual lines visible in the transcript?
- **Interaction with F3 interrupt and F4 mute:** does Ctrl+C cancel a pending batch;
  does muting flush it?
- **If a turn is already running:** the batch queues as the next turn (current queue
  behaviour), or interrupts?
- **Tuning:** fixed gap, configurable, or adaptive to speech rhythm.
