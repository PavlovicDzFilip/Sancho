# Meeting Transcript Ordering

Status: **proposed**

## Problem
In `--meeting` mode the **Me** (microphone) and **Others** (system output)
streams are transcribed independently, and each line is delivered when its
utterance *completes*, not when the speaker started talking. Delivery order is
therefore governed by how quickly each utterance finishes.

If the user speaks first but another participant's shorter or faster utterance
completes first, that participant's line is delivered into the conversation
before the user's — so the transcript order contradicts the real conversational
order. This makes meeting transcripts misleading, and can also hand the agent
the two sides of a conversation out of order.

## Proposed direction
Preserve conversational order between the two streams: a line that started
later should not appear before a line that started earlier, even if it finished
first. The transcript should read in the order the speech actually happened.

The goal is ordering by speech start across Me and Others; the existing Me and
Others labelling stays as it is.

## Considerations
- Open question: how much short buffering/delay is acceptable to hold a
  finished line back until earlier-started speech has been written, versus how
  much live feedback the user expects. A small delay may be fine; a long one is
  not.
- Open question: whether each transcript line should carry timestamps or
  ordering metadata, so order is visible and a reordered or delayed line is
  self-explanatory.
- The two streams complete utterance-by-utterance; ordering only needs to
  apply across streams, not within a single stream.
- Interacts with the meeting-mode status/legend, which may need to indicate
  that a line is being held pending an earlier utterance.
