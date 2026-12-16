# History is an append-only event log per Agent

Each Agent's History is stored as an append-only log of events, and the History panel is rebuilt by replaying it. We chose this over rewriting a History file because each event is saved the moment it happens, so a crash loses nothing already shown. Views such as one line per Tool call, or a Turn that never finished because Sancho crashed, are derived from the events. Only History works this way: agent settings stay a plain file that is rewritten when they change, since nothing needs their past values.

## Events

- A Turn started, with the Messages it sent.
- The Agent answered.
- A Tool call started; a Tool call finished.
- A Turn ended: completed, interrupted or failed.
- A Shell command ran, with its output and exit code.
- A Conversation started.

## Consequences

- When a log passes 1 MB, its oldest whole Turns are removed, so no Turn is kept in part.
- The Queue is not saved: a Message enters History only when its Turn starts.
- Short notices, such as a lost device or the note for a `/` line, are shown but not recorded.
