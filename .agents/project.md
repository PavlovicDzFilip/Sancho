# Sancho Project Instructions

## Logging Rules
- **Never use `Console.Write` or `Console.WriteLine` for output.** Always use `ILogger<T>` via dependency injection.
- The project logs through Serilog with a raw console output template (`{Message:lj}{NewLine}{Exception}`) that outputs just the message with no prefix — ANSI escape codes in messages are preserved for colour. `ILogger<T>` remains the app-facing API.
- Log levels:
  - `Information` — normal output (transcription text, Claude responses, tool status, startup/shutdown)
  - `Warning` — timeouts, unexpected process exits, claude stderr
  - `Error` — connection failures, process crashes
  - `Debug` — diagnostics filtered out at the Information minimum; there is no verbosity switch
- The only exceptions to the no-Console rule are `Console.ReadKey` for user input, the interactive microphone selector in `MicrophoneAudioSourceFactory.cs`, and `AnsiConsole` output from the CLI surface (`--help`, `--version`, `config get/set`, usage errors) which runs before the DI container exists.

## Naming Rules
- **Name for the behaviour, not the implementation or trigger.** A pause feature triggered by F2 produces `Pause`, `PauseRequested`, `TogglePause` — never `F2`, `F2Pressed` or `KeyF2`. A meeting capture is `MeetingCapture`, not `WASAPISource`.
- Implementation details (key bindings, protocols, transports, storage) belong in constants and adapters; a type, member or variable name should say what it means in the product.
- The user's vocabulary wins: if the feature is "pause", the code says pause; `F2` appears only where the key is bound.
- Tests follow the same rule: `PauseHoldsUtterances`, not `F2Tests`.
- Exception: names that are genuinely technical domain concepts (`NAudio`, `WASAPI`, `sherpa`, `ffmpeg`) keep their names.

## Cross-Platform Requirement
- Everything added from now on must be cross-platform (Windows, macOS, Linux): code, scripts, tooling, installers.
- **NAudio is the one remaining Windows-only exception** — it is the capture backend on Windows only (bundled package, no external install). macOS/Linux capture is `FfmpegAudioSource` (ffmpeg subprocess); ffmpeg is a runtime dependency there and `install.sh` installs it when missing. Windows needs no ffmpeg.
- Shell tooling must come in Windows + Unix pairs (`scripts\install.ps1` + `scripts\install.sh`) or run on a cross-platform runtime; never Windows-only tooling.
- Publishing targets all RIDs: `win-x64`, `linux-x64`, `linux-arm64`, `osx-arm64`, `osx-x64`. Release asset naming: `sancho.exe` (Windows), `sancho-<os>-<arch>` (others).

## Project Structure
- .NET 10 console app (`Sancho.Console.csproj`, exe name `sancho`)
- Entry point: `Program.cs` — CLI parsing (`Cli\CliSchema.cs` + `Cli\CliArgs.cs`, System.CommandLine) and the early-exit commands (`--help`, `--version`, `config`) run before any services are built; the run path resolves config, then builds a plain `ServiceCollection` (no Generic Host, no ConfigurationBinder).
- Config: `Config\SanchoPaths.cs` + `Config\ConfigStore.cs` — user config in `~/.sancho/config.json`, read via source-generated System.Text.Json (`SanchoConfigJsonContext`).
- Audio capture: `IAudioSource` → `MicrophoneAudioSource` (NAudio, Windows) / `FfmpegAudioSource` (ffmpeg subprocess: avfoundation on macOS, pulse with ALSA fallback on Linux) / `LoopbackAudioSource` (WASAPI loopback, Windows — `--meeting` mode); on Linux `--meeting` captures the output monitor through `FfmpegAudioSource` (pulse)
- Transcription: `LocalTranscriptionService` (the only backend — on-device sherpa-onnx offline whisper .en int8 + silero VAD, size selectable via `--model`/`model` config key (tiny/base/small/medium, default small); utterances arrive as `Completed` events at utterance end, no live deltas; model files downloaded to `~/.sancho/models/<size>/` at startup (right after the size is resolved), before capture or transcription begin; `WhisperModels` holds the size→repo mapping, `LocalSttModels` handles provisioning). The OpenAI and record backends were removed — sancho is fully offline (ADR-0004). Engine choice: `docs/feature/local-stt/ADR-0003-offline-whisper-vad.md` (supersedes ADR-0002).
- Agent integration: `Services\Agents\` — `AgentService` abstraction over the selected CLI, all backends emit the shared `AgentEvent` stream; `ClaudeCodeAgentService` drives any Claude-Code-protocol CLI (subprocess via `<agent> --print --input-format stream-json --output-format stream-json`); `CursorAgentService` runs one-shot `cursor-agent -p --output-format stream-json` per turn, chaining `--resume <session_id>`; `HermesAgentService` runs one-shot `hermes -z` per turn, discovering the session id for `--pass-session-id`; `CodexAgentService` runs one-shot `codex exec --json` per turn, chaining `codex exec resume <session_id>`; the `agent` config key (or `--agent` flag) selects the backend (claude, cursor, hermes, codex). The agent factory in Program.cs verifies the executable exists before the orchestrator starts; session pickers read each agent's own store (`SessionJson` handles the claude/cursor/codex line formats; hermes parsing is best-effort against its CLI output).
- Pipeline: mic → Channel<byte[]> → `LocalTranscriptionService` → Channel<string> → Claude CLI

## Configuration
- File: `~/.sancho/config.json` (`SANCHO_CONFIG_DIR` env var overrides the directory). Keys: `agent` (default `claude`), `model` (default `small`; `tiny`/`base`/`medium` also supported).
- Precedence: defaults < config file < flags. Only `sancho config set` persists.
- System prompt: `.sancho.md` in the current directory (the directory sancho is run from). If the file is missing, sancho creates it with a default prompt and prints a note that it can be edited.

## CLI Surface
- `sancho` — start listening in the current directory
- `sancho --notes` — dictation mode: transcriptions append to `sancho-notes-YYYY-MM-DD.md` in the current directory; Claude is never involved (no CLI check, no session, no `.sancho.md`)
- `sancho --meeting` — meeting mode: transcribes the mic and the system output (other participants) as two whisper streams sharing one recognizer; output lines are labeled `Me:`/`Others:`; supported on Windows (WASAPI loopback) and Linux (Pulse/PipeWire output monitor); macOS is not supported yet
- `sancho --agent <name>` — one-off agent override (default `claude`; `cursor`, `hermes` and `codex` supported); persisted via `sancho config set agent <name>`
- `sancho --model <size>` — one-off whisper size override (default `small`; `tiny`, `base` and `medium` supported); persisted via `sancho config set model <size>`
- `sancho --continue` / `-c` — session picker, resumes a prior Claude session
- `sancho config get [key]` / `sancho config set <key> <value>` — view/persist config
- `sancho --help`, `sancho --version`
- Arg parsing uses System.CommandLine: the command schema is defined explicitly in `Cli\CliSchema.cs` (shared with generated help) and parsed into `Cli\CliArgs.cs`. Keep the schema explicit — no reflection-based binding or hidden options. Usage errors exit 2.

## Publishing
- `scripts\publish.ps1` (Windows) and `scripts\publish.sh` (macOS/Linux) publish framework-dependent single-file builds for all RIDs: `win-x64`, `linux-x64`, `linux-arm64`, `osx-arm64`, `osx-x64` (`artifacts/` is gitignored).
- Output: `artifacts\publish\<rid>\` per RID, plus release-ready assets staged in `artifacts\release\` named per convention (`sancho.exe`, `sancho-<os>-<arch>`) — these are what `scripts\install.ps1` / `scripts\install.sh` download.
- Framework-dependent single-file (`PublishSingleFile=true`, `--self-contained false`): one executable per platform, requires the .NET runtime — both installers install the SDK when missing.
- Native libraries (sherpa-onnx + onnxruntime, per-RID `org.k2fsa.sherpa.onnx.runtime.*` packages) are bundled inside the executable via `IncludeNativeLibrariesForSelfExtract=true` — they extract to a temp dir at first use, so a lone `sancho` runs from any directory. Never ship the loose native files next to the executable; keep the bundle flag in both publish scripts.
- Runtime dependencies handled by the installers: .NET 10 SDK on all platforms, plus ffmpeg on macOS/Linux (mic capture; apt/dnf/pacman/zypper/apk/brew).
- No AOT, no native toolchain required. `InvariantGlobalization=true` stays (safe: the app is English-only).

## Build Convention (Dogfooding)
`sancho.exe` is locked while running. To verify compilation without stopping:
```
dotnet build -o bin/staging
```
`bin/` is gitignored so staging builds won't be tracked. Restart Sancho from
staging when ready to test the new build.

## Shared Agent Workflow
- Canonical project guidance, role instructions, portable skills, handoffs, feature index and retrospective live under `.agents/`.
- Claude and Codex entry points and role adapters are discovery metadata only; update the canonical `.agents/` file when shared instructions change.
- Create new task records under `.agents/handoff/<YYYY-MM-DD>-<slug>/`. Maintain `.agents/feature-index.md` and `.agents/retrospective.md`.
