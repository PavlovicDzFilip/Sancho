# Sancho

Sancho is a Windows console app for talking to coding agents by voice or keyboard. It transcribes speech locally, sends it to Agents that run on installed coding-agent CLIs, and shows what they say and do.

## Language

### Agents

**Agent**:
A named assistant that works in one directory on one Provider, with its own permissions, mute state, Conversation, Queue and History.
_Avoid_: Session, instance, backend

**Selected Agent**:
The one Agent whose History is on screen; typed Messages and Shortcuts apply to it.
_Avoid_: Current agent, active agent, current session

**Unavailable Agent**:
An Agent that cannot run because its directory is gone or its Provider is no longer installed.
_Avoid_: Broken agent, invalid agent

**Provider**:
An installed coding-agent CLI that an Agent runs on: Claude Code, Codex or Cursor Agent.
_Avoid_: Tool, backend, AI provider, CLI tool

**Conversation**:
The Provider's own thread behind an Agent, resumed across restarts so the Agent remembers earlier Turns.
_Avoid_: Session, chat, thread

**Tool call**:
One action an Agent takes during a Turn, such as reading or editing a file or running a command.
_Avoid_: Tool use, action, step

### Talking to Agents

**Message**:
One Utterance or one typed line sent to an Agent.
_Avoid_: Command, prompt, input

**Shell command**:
A typed line starting with `!`, run in the Selected Agent's directory instead of being sent to it.
_Avoid_: Command, bang command, local command

**Shortcut**:
A key combination that controls Sancho, such as F2 or Ctrl+N.
_Avoid_: Command, hotkey, key binding

**Turn**:
One exchange with an Agent: everything in its Queue goes out together, then the Agent works and answers.
_Avoid_: Request, round

**Queue**:
The Messages waiting for an Agent's next Turn.
_Avoid_: Buffer, pending messages, backlog

**History**:
The record of an Agent's Messages, answers, Tool calls and Shell commands.
_Avoid_: Chat, log, transcript

**Instructions**:
The text of `~/.sancho/.sancho.md`, sent at the start of every new Conversation.
_Avoid_: System prompt, rules

### Audio

**Me**:
The microphone input: your own voice.
_Avoid_: Mic input, user audio

**Others**:
The system-audio input: the other participants in a meeting, as the PC plays them.
_Avoid_: Loopback, system audio, speakers

**Utterance**:
One stretch of transcribed speech from Me or from Others.
_Avoid_: Sentence, segment, phrase, transcript

**Muted**:
Said of an input, Me or Others, that a particular Agent does not hear. Each Agent mutes Me and Others separately.
_Avoid_: Disabled, paused

**Meeting mode**:
The state of an Agent whose Others input is not Muted.
_Avoid_: Meeting flag, listening mode
