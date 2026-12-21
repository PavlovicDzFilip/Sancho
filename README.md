# Sancho

Sancho is a Windows terminal app for talking to coding agents by voice or keyboard. It transcribes your speech on your own computer, and in meetings what the other participants say too. It sends the text to Agents that run on the coding-agent CLIs you have installed (Claude Code, Codex or Cursor Agent), each working in a directory you choose, and shows what they say and do.

Capitalised words such as Agent, Turn and Queue are defined in [GLOSSARY.md](GLOSSARY.md).

## Requirements

- Windows.
- The [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
- At least one Provider, installed and logged in. Sancho looks for its command on PATH:
  - Claude Code: `claude`
  - Codex: `codex`
  - Cursor Agent: `cursor-agent` or `agent`
- A microphone. Use headphones in meetings: Sancho has no echo cancellation.

## Install

In PowerShell:

```powershell
git clone https://github.com/PavlovicDzFilip/Sancho.git
cd Sancho
.\scripts\install.ps1
```

The script publishes a `win-x64` build to `%LOCALAPPDATA%\Programs\Sancho` and adds that folder to your user PATH if it isn't there yet. If PowerShell won't run scripts, use `powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1` instead.

Then open a new terminal, so that it has the new PATH, go to the folder you want your first Agent to work in, and run:

```powershell
sancho
```

`sancho` takes no arguments. Only one Sancho runs at a time.

## First start

1. Sancho asks which microphone to use for Me. F4 changes it later, and Sancho asks again at startup if the saved microphone is missing.
2. With no Agents, Sancho opens the steps for creating one, which Ctrl+N opens at any time:
   - **Provider**: one of the installed Providers. The step is skipped when only one is installed.
   - **Directory**: the folder the Agent works in. It starts at the folder you ran `sancho` from; browse from there, or paste a full path.
   - **Permissions**: the Provider's own options, each explained in one line. Nothing can be approved during a Turn, so anything the chosen option doesn't allow is refused.

   The Agent is named after its folder, hears Me and has Others Muted. Its directory and permissions can't be changed later.

Meanwhile, Sancho downloads the speech model into `~/.sancho/speech-models` in the background, with progress in the status line. The default model, `medium.en`, is about 950 MB. You can type to an Agent while it downloads.

Speech is transcribed on your computer, in English only, by Whisper through sherpa-onnx. For a smaller model, quit Sancho, set `speechModel` in `~/.sancho/config.json` to `small.en` (about 380 MB) or `base.en` (about 160 MB), and start it again: it downloads the model at startup.

## Using Sancho

The left third of the screen holds the Agent list, with the help panel at its bottom. On the right are the Selected Agent's History, the status line, the Queue and the input line. In the Agent list, `⚙` marks an Agent that is working, `•` one with output you haven't seen, `⊘` one with Me Muted and `♫` one in Meeting mode. An Unavailable Agent's row is red, and its History area says why.

- Speak, or type a line and press Enter. An Utterance goes to every Agent that hears its input, not only the Selected Agent; a typed line goes to the Selected Agent.
- Messages wait in the Agent's Queue. When the Agent is idle, a Turn sends the whole Queue: at once if it holds a typed Message, otherwise once Me has been quiet for 4 seconds. Only Me holds a Turn back.
- F3 unmutes Others for the Selected Agent, which puts it in Meeting mode: it then also hears what the Windows default playback device plays, such as the other people in a call.
- The first Turn of every new Conversation starts with the Instructions, from `~/.sancho/.sancho.md`. By default they explain the `Me:`, `Others:` and `Me (typed):` labels, tell the Agent to act only on what Me asks, and to reply `.` when nothing is asked of it; History hides those replies. A change to the file reaches only Conversations started afterwards.
- A line starting with `!` is a Shell command. Sancho runs the rest of the line in PowerShell (`pwsh` if it's on PATH, otherwise `powershell.exe`) in the Selected Agent's directory, with no keyboard input. The output goes to History and is never sent to the Agent.
- A line starting with `/` isn't sent: slash commands aren't supported.
- When Sancho starts again, the Agents come back with their mutes, Conversations and History. The Queue isn't kept.

The help panel lists these keys:

| Key | Help panel | What it does |
|---|---|---|
| F2 | Mute/unmute Me | Mutes or unmutes Me for the Selected Agent |
| F3 | Mute/unmute Others | Mutes or unmutes Others for the Selected Agent, turning Meeting mode off or on |
| F4 | Microphone | Chooses the microphone |
| Ctrl+N | New agent | Creates an Agent |
| Ctrl+R | Rename agent | Renames the Selected Agent |
| Ctrl+Delete | Delete agent | Deletes the Selected Agent and its History, after asking |
| Ctrl+↑/↓ | Previous/next agent | Selects the previous or next Agent |
| PgUp/PgDn | Scroll history | Scrolls History a page at a time, as the mouse wheel does |
| Ctrl+End | Jump to newest | Jumps to the newest History line |
| Ctrl+L | Clear queue | Clears the Selected Agent's Queue |
| Enter | Send | Sends the typed line |
| Esc | Clear line / stop | Clears the input line; if it's already empty, stops the Selected Agent's Turn and Shell command |
| Ctrl+C | Stop (twice: quit) | Stops the Selected Agent's Turn and Shell command; a second press within 2 seconds quits at once |
| Ctrl+Q | Quit | Quits, asking first if an Agent is working |
| `!command` | Run a shell command | Runs `command` as a Shell command |

## Where Sancho keeps its data

Everything is in `~/.sancho` (`%USERPROFILE%\.sancho`):

| Path | Holds |
|---|---|
| `config.json` | `microphone` (a device ID) and `speechModel` |
| `agents.json` | the Agents, in list order, with their names, Providers, directories, permissions, mutes and Conversation IDs |
| `.sancho.md` | the Instructions, written with the default text when missing |
| `history/<agent id>.jsonl` | each Agent's History, one JSON event per line; past 1 MB, the oldest entries are dropped until it's under 750 KB |
| `logs/` | Sancho's log, `sancho.log`; at 5 MB it continues in `sancho_001.log` and so on, keeping the two newest files |
| `speech-models/` | the Whisper and Silero VAD models |

The Providers keep their own files for each Conversation. Sancho doesn't read them, and leaves them in place when you delete an Agent.

## Building and testing

From the repository root:

```powershell
dotnet build
dotnet test
```

The build treats warnings as errors. `global.json` sets the test runner to Microsoft.Testing.Platform, which the xUnit v3 tests need for `dotnet test` on .NET 10 and later. Tests run against a temporary Sancho home, except the two speech-recognition tests, which read the models in `~/.sancho/speech-models` and are skipped until Sancho has downloaded one.

## Project docs

- [GLOSSARY.md](GLOSSARY.md): the domain language, used in the code and the docs.
- [docs/adr/](docs/adr/): the decisions behind the design, such as driving each Provider through its own headless CLI mode.
- [.scratch/sancho-v1/](.scratch/sancho-v1/): the spec and the nine tickets Sancho v1 was built from, with the build notes.

## Licence

Sancho is licensed under the MIT + NO CLAUDE License (MITNC-1.0). See [LICENSE](LICENSE).
