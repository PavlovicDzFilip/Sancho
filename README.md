# Sancho

**Talk to your coding agent.** Sancho listens to your microphone, transcribes your speech entirely on-device, and hands your words to a coding agent as if you'd typed them — no typing, no cloud round-trip for speech.

Speech-to-text runs fully locally (sherpa-onnx whisper + silero VAD), so your voice never leaves the machine and there's no API key or subscription for transcription. The agent it talks to (Claude Code, Cursor, Hermes, or Codex — whichever you have installed) is the same CLI you'd type into — Sancho just replaces the keyboard.

## What can you use it for?

- **Hands-free agent sessions** — run `sancho` in a project and talk to your agent (Claude Code, Cursor, Hermes, or Codex) like a coworker: ask questions, request changes, talk through code while you keep your hands on the keyboard or away from it.
- **Voice input** - Sancho transcribes while you speak and waits for four seconds of quiet before sending speech to an agent. Typed input has priority.
- **Meeting transcripts** - Enable Meeting when creating an agent on Windows or Linux. Sancho appends timestamped Me/Others lines to `sancho-meeting-YYYY-MM-DD.md` in the workspace directory. Transcripts are saved locally, independent of assistant output.
- **Private by design** — the transcription engine is fully offline and on-device. Audio is processed locally and discarded; nothing is uploaded for speech-to-text.

## How it works

```
mic → on-device whisper transcription → your agent CLI
```

- You speak; each utterance is transcribed when you pause (~1 s), not word-by-word.
- The transcript is sent to the agent CLI running in the current directory, exactly as if you'd typed it.
- The agent's system prompt comes from `.sancho.md` in that directory — created with a sensible default on first run, edit it to steer the agent for your project.
- Sessions resume automatically. Interactive runs always show the Agents and Help panels; use `+ New Agent` to start an agent, or configure `~/.sancho/agents.json` to restore a roster.

## How it was built

Sancho is a vibe-coded project, built with [Claude Code](https://claude.com/claude-code) — features were talked through rather than specced, and not much time went into designing exactly how it all fits together. There's a reasonable separation of concerns (audio capture, transcription, agent integration each live in their own place), but it wasn't whiteboarded first. The code quality is okay — not perfect, but good enough for what the tool does — and it's honest about being that. If a bit of it looks like it grew organically: it did.

## Why "Sancho"?

Named after [Sancho Panza](https://en.wikipedia.org/wiki/Sancho_Panza), Don Quixote's squire. Quixote was the dreamer, forever charging at windmills; Sancho was the practical one — grounded, plain-spoken, the companion who turned his master's grand schemes into words that worked in the real world. That's the job here. Your coding agent is the knight errant, and Sancho is the faithful squire carrying your voice to it: plainly, reliably, both feet on the ground.

## Install

**Windows** (PowerShell):

```powershell
irm https://raw.githubusercontent.com/PavlovicDzFilip/Sancho/master/scripts/install.ps1 | iex
```

**macOS / Linux**:

```bash
curl -fsSL https://raw.githubusercontent.com/PavlovicDzFilip/Sancho/master/scripts/install.sh | bash
```

Both installers:

- install the .NET 10 SDK only if a working `dotnet` 10 isn't already present,
- install ffmpeg on macOS/Linux if missing (needed for microphone capture; Windows uses the bundled NAudio package and needs nothing extra),
- download the latest build for your OS/architecture from GitHub releases,
- install it for all users (`C:\Program Files\Sancho` on Windows, `/usr/local/bin` on macOS/Linux),
- prompt for administrator/sudo rights.

Requirements: an installed and authenticated CLI for your selected backend (`claude`, `codex`, `cursor-agent` or `agent`, or `hermes`), plus ffmpeg on macOS/Linux. Linux microphone selection and meeting mode also use `pactl` (Ubuntu package `pulseaudio-utils`); the installer installs it. Unset backend selection is auto-detected on first run. Sancho checks CLI availability before starting the assistant.

### Codex backend

Install the official [Codex CLI](https://github.com/openai/codex) with Node.js/npm, then authenticate:

```bash
npm install -g @openai/codex
codex login
codex login status
sancho
```

Select Codex in New Agent, or set `"agent": "codex"` in `~/.sancho/config.json`.

Windows npm installations are supported: Sancho launches the official JavaScript entrypoint with Node directly rather than executing the command shim through a shell. Native Codex executables and executable Unix launchers are also supported. Node must remain installed and on your PATH for npm installations.

**Permissions:** Configure permissions and additional backend arguments in New Agent. Each workspace keeps its own settings.

## Usage

Run `sancho --help` for the supported startup options.

```bash
sancho               # talk to your agent in the current directory
sancho --select-microphone  # choose and remember a preferred input device
sancho --model base  # smaller/faster transcription model for this run
sancho --help
```

### Multiple agents

Create `~/.sancho/agents.json` (or `$SANCHO_CONFIG_DIR/agents.json`) to start multiple agents. For example,

```json
{
  "agents": [
    { "name": "api", "directory": "C:/work/api", "backend": "claude" },
    { "name": "web", "directory": "C:/work/web", "backend": "codex", "others": true }
  ]
}
```

Relative directories resolve from the launch directory. Shift+Tab cycles through agents and verified Codex child sessions. A child row is temporary and can be dismissed with Ctrl+Delete. New Agent saves the directory, backend, permission settings and Meeting choice for the next launch. Agents can share directories.

F2 toggles the selected microphone input. F3 toggles system audio for a meeting agent. If a device disconnects Sancho retries available devices in preference order. Use `--select-microphone` to change that order.

The interactive terminal is a workspace: a help/controls panel on the left lists the working keys and the flags in effect, a scrollable chat occupies most of the right side with the newest content at the bottom, and a queue panel beneath it shows pending `⏳` lines and the live `▶` partial. Scroll chat with the arrows or PgUp/PgDn; when queued lines outgrow the panel, scroll them with Shift+arrows or Shift+PgUp/PgDn. A pinned status line above the queue keeps the transcription state and live mic meter visible while you read back. A reserved input row at the bottom of the right column lets you type a message and press Enter to send it through the same path as a spoken utterance; Esc clears a draft, and a redirected-stdin run shows the row as unavailable. Redirected output is a plain one-line-per-event stream with no panes, cursor addressing or meter.

Typed lines can also start with a prefix. `!command` runs the rest of the line in the platform shell — PowerShell on Windows, `/bin/sh` on Unix — in the run's working directory, prints the command's merged output in chat, and never involves the agent. `!` commands run one at a time in the order you sent them, are capped at 500 lines / 64 KiB, and stay out of meeting transcripts; a non-zero exit adds one dim `↳ exit <code>` line. `/message` is sent to the agent exactly as typed, as its own message, so slash commands and skills resolve first. There is no escape syntax: a line whose first non-space character is `!` or `/` is always treated as a prefix. Only typed input is classified — speech is never treated as a command.

Agents: `claude`, `cursor`, `hermes`, `codex` — on a fresh install Sancho auto-detects whichever are on your PATH (picking one automatically, or asking if there are several) and saves your choice to the config. The first run of each model size downloads it, so give it a minute.

Choose a working directory per agent. Existing Notes files remain on disk, but Notes roster entries are no longer loaded.

> **Note:** Linux microphone selection and meeting capture require PulseAudio/PipeWire and `pactl`. macOS meeting capture is not supported yet.

## Ubuntu transcription test

For a local test without an AI backend, use a temporary configuration directory.

```bash
export SANCHO_CONFIG_DIR="$(mktemp -d)"
printf '%s\n' '{"agent":"dummy"}' > "$SANCHO_CONFIG_DIR/config.json"
dotnet run --project Sancho.Console -- --model tiny
```

The dummy assistant repeats the recognized text through the normal display. It needs no login or API key and does not execute commands. Use an interactive desktop terminal and select your microphone in the startup picker. Setup, expected results, and troubleshooting are in [the Ubuntu test guide](docs/ubuntu-transcription-test.md).

## Transcription

Sancho transcribes on-device with [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) (offline whisper .en int8 — `tiny`, `base`, `small` (default) or `medium`, segmented by silero VAD):

```bash
sancho
```

Utterances arrive when you stop speaking (~1 s after), not word-by-word. The first run downloads the selected model (tiny ~105 MB, base ~140 MB, small ~380 MB, medium ~945 MB) into `~/.sancho/models/`; each size keeps its own directory. See `docs/feature/local-stt/` for how the engine was chosen.

## Configuration

Example `~/.sancho/config.json`

```json
{ "model": "small", "agent": "claude" }
```

Config keys: `agent` (claude | cursor | hermes | codex | dummy; auto-detected from your PATH when unset), `model` (tiny | base | small | medium). Precedence: defaults < config file < flags.

The system prompt is read from `.sancho.md` in the workspace directory.

Speech waits until the agent is ready and the stream has finished decoding buffered audio. Typed messages can go through while speech is held.

Permission and sandbox policy is entirely caller-controlled. Sancho does not force YOLO mode, trust the workspace, or approve MCP servers automatically. If you choose unattended/bypass flags after `--`, use them only in a trusted workspace where you authorize those actions. Sancho does not implement interactive approval prompts; the native CLI may deny actions requiring approval. Authentication, available models, tools, and MCP configuration remain specific to each native CLI.

`.sancho.md` is appended to Claude's native system prompt, passed as Codex developer instructions, and prepended to each Cursor/Hermes turn. Native instruction precedence and context limits can differ. Session IDs belong to their backend: changing `--agent` starts or resumes that backend's own conversation, and does not transfer history between providers. Cursor's session picker combines native CLI chat metadata and local IDE transcripts. Native CLI conversations resume by ID, but their binary history is not displayed by Sancho; IDE JSONL transcripts can be displayed. Hermes session summaries and exports depend on its CLI output.

See [backend verification](docs/backend-verification.md) for tests and current live-check limits.

## Known issues

- **Clipped microphone input:** excessive capture gain or microphone boost can saturate audio before Sancho receives it. The warning measures sustained full-scale samples and does not identify a CPU or driver. Lower input gain/boost or select another microphone.

## Building & Releasing

Requires the .NET 10 SDK.

- `scripts/publish.ps1` (Windows/Linux) / `scripts/publish.sh` (macOS/Linux) build all platforms: `win-x64`, `linux-x64`, `linux-arm64`, `osx-arm64`, `osx-x64`.
- Output: `artifacts/publish/<platform>/`, with release-ready assets staged in `artifacts/release/`.
- To release: create a GitHub release and attach everything from `artifacts/release/` (`sancho.exe`, `sancho-linux-x64`, `sancho-osx-arm64`, …). The installers download from `releases/latest/download`.

---

*psst: `git log -S sk-proj --all` — every good project has a story under the floorboards.*
