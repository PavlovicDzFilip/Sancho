# Supervisor / worker turns (idea only)

Status: **captured, not planned, not started.** No work until the user asks.

Idea as described by the user (2026-11-29):

- Keep talking (and get quick answers) while longer work is done in the background,
  then receive the results — without input waiting on the agent's current turn.

Current behaviour:

- One process, one selected agent CLI (`AgentService`), one conversation, one queue.
  The Orchestrator is plumbing, not a second AI. While a turn runs, speech and typed
  input queue; only Ctrl+C interrupts (F3). There is no "front agent" answering while
  a "worker" does the job.

Possible shapes (trade-offs, not a decision):

1. **Backend-native subagents** (e.g. Claude's Task): the conversation delegates long
   work and stays responsive; backend-specific, still turn-sequential at the top.
2. **Two sessions per instance** (F7): a lightweight conversation agent plus
   worker(s); the orchestrator routes and injects results back. Shared context is the
   hard part (same directory, `.sancho.md`, memory).
3. **Async turns + steering**: always accept input, queue or steer the running turn;
   one-shot backends can only kill-and-resume.

Core tension:

- An answer still needs the model. "Don't make me wait" is achievable as never
  blocking input (accept + queue/steer), not as zero-latency answers. Instant
  acknowledgement would be a tiny front layer, not a second brain.

Interactions:

- With utterance batching (4 s hold): a conversational lane may want to bypass the
  hold; the worker lane still batches.
- Depends on F7 for multiple sessions/instances.

Open questions: which shape; shared context/memory; who owns the transcript and how
results are injected; interrupt-vs-steer semantics per backend.
