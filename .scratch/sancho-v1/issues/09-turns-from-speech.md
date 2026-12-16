# 09 · Turns from speech

Status: ready-for-agent
Blocked by: 08

You talk to Agents hands-free. A Turn goes out once everyone the Agent hears has been quiet for 4 seconds, never while someone is still talking.

## Read first

[spec.md](../spec.md): *The Queue and when a Turn starts* and *What a Turn sends*.

## Build

- The speech conditions of the Turn rule, added to the method from ticket 04. They are driven by the speech-started and speech-ended signals and by `TimeProvider`.

## Done when

- [ ] `Agent` tests with `FakeTimeProvider`:
  - no Turn starts while a heard input is mid-Utterance;
  - a Turn starts 4 seconds after the last Utterance ended;
  - a Muted input doesn't hold back a Turn;
  - a typed Message goes without waiting;
  - a Turn that ends while you're talking waits until you've been quiet for 4 seconds;
  - a Queue holding only Others' Utterances starts a Turn too.
- [ ] Manual:
  - talking for a minute with short pauses sends one Turn, after you stop;
  - in Meeting mode with a video, Turns go out at the pauses and `.` replies stay hidden.
