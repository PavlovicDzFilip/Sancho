# Build notes

Facts verified while building Sancho v1, for whoever builds the next tickets. Each one was checked against a build or a run unless it says otherwise. The ticket 01 session wrote the first version on 2026-12-16.

## Build and test setup

- The machine's default SDK is .NET 11 (11.0.100). The projects target `net10.0` and build with it, so `global.json` has no `sdk` pin.
- `xunit.v3` 4.x runs on Microsoft Testing Platform v2. On a .NET 10 or later SDK, `dotnet test` fails with "Testing with VSTest target is no longer supported" unless `global.json` has `"test": { "runner": "Microsoft.Testing.Platform" }`, which the repo has. Test projects need `<OutputType>Exe</OutputType>`. xunit.v3 4.x adds no global `using Xunit`, so the test project has `<Using Include="Xunit" />`.
- Terminal.Gui 2.6.0 brings in System.Text.Json 11.0.0, which has two high-severity advisories. With warnings as errors, restore then fails with NU1903, so `Sancho.csproj` references System.Text.Json 11.0.1 directly. Drop that reference once a Terminal.Gui release depends on 11.0.1 or later.
- Terminal.Gui 2.6.0 depends on Microsoft.Extensions.* 11.0.0, so the app uses version 11.0.1 of DependencyInjection and Logging, which support `net10.0`. Serilog.Extensions.Logging 11.0.1 and Serilog.Sinks.File 8.0.0 go with them.
- NAudio 3.x (latest stable 3.3.0) and org.k2fsa.sherpa.onnx 2.x (latest 2.0.4) come with the tickets that use them. Check each one for NU19xx warnings when you add it.
- Microsoft.Extensions.TimeProvider.Testing 11.1.0 came with ticket 01's Ctrl+C. It restores with NuGet audit on and no NU19xx warnings, and adds no transitive packages on `net10.0`. `FakeTimeProvider` overrides `GetTimestamp`, so `GetElapsedTime` follows `Advance`.

## Terminal.Gui 2.6.0

- Use the instance API: `using IApplication app = Application.Create(); app.Init(); app.Run(window);`, with `app.RequestStop()` and `app.TopRunnableView`. The static `Application.Init`, `Run` and `Shutdown` belong to the legacy API.
- For exact member names, search the package's XML docs at `%USERPROFILE%\.nuget\packages\terminal.gui\2.6.0\lib\net10.0\Terminal.Gui.xml`. They document internal members too, so check that a member is public before relying on it.
- Key order: `app.Keyboard.KeyDown` (an `EventHandler<Key>`) fires before any view sees the key, and `key.Handled = true` stops it there. Then the focused view and its superviews get it, then application-level bindings.
  - Esc is Terminal.Gui's default quit key, and `TextField` has its own bindings for Ctrl+End, Ctrl+↑/↓, Ctrl+Delete and others.
  - That is why Shortcuts are handled in `app.Keyboard.KeyDown`, and only while `app.TopRunnableView` is the main window. Dialogs keep their own keys, including Esc to close.
  - `app.Keyboard.KeyDown` fires while a dialog is on top too. Ctrl+C is the one Shortcut that works there: `MainWindow.OnKeyDown` lets it past the `TopRunnableView` check.
- Ctrl+C arrives as an ordinary key, `Key.C.WithCtrl`, not as a console signal. A probe ran in a real terminal: the desktop app's terminal panel, which runs on ConPTY like Windows Terminal. It got both Ctrl+C presses in `app.Keyboard.KeyDown`, `Console.CancelKeyPress` never fired, and the process kept running. So Sancho has no `CancelKeyPress` handler.
- `RequestStop()` stops only the top session. A session beneath the top can't end until the sessions above it do, so `RequestStop(mainWindow)` with a dialog open does nothing until the dialog closes. To quit at once, request a stop for every running session in `app.SessionStack`, a nullable `ConcurrentStack<SessionToken>` enumerated top first. `MainWindow.QuitAtOnce` does this. A headless prototype showed both behaviours.
- The main loop iterates about 20 times a second even when idle (`Application.MaximumIterationsPerSecond` caps it at 25); a probe counted 603 iterations in 30 seconds. `MainWindow` relies on this to clear the Ctrl+C hint from `app.Iteration`.
- Not tried, from the XML docs: `IApplication.Invoke` throws once the app is disposed. A `TimeProvider` timer calling it from the thread pool could then crash Sancho on the way out, which is why the hint isn't cleared by a timer.
- `Key` equality ignores `Handled`. `Key.Delete` is the Delete key; `Key.DeleteChar` is something else.
- A view with `Width = Dim.Width(other)` keeps `other`'s old width after a resize when it is laid out before `other`. That happens when `other` depends on it, as with `other.Height = Dim.Fill(to: thisView)`. Give such a view its own `Dim.Percent(...)`.
- Multi-line text without wrapping needs both `TextFormatter.WordWrap = false` and `TextFormatter.MultiLine = true`. With `WordWrap = false` alone, the newlines are lost. The defaults are `WordWrap = true` and `MultiLine = false`. With `Height = Dim.Auto(DimAutoStyle.Text)`, the view is one row per line plus its border.
- Setting `Text` during layout, in `ViewportChanged` or `FrameChanged`, doesn't trigger another layout, so a `Dim.Auto` height stays stale. Compute sizes up front, or use a `Dim.Func` that reads the superview's `Viewport`.

## Testing Terminal.Gui code offscreen

`Application.Create(new VirtualTimeProvider())` (from `Terminal.Gui.Time`) gives virtual time, not a headless driver. `app.Init()` picks the platform default, which on Windows is the `ansi` driver. That driver reaches the terminal through `CONOUT$` and `CONIN$` even when stdout is redirected. So under `dotnet test` in a real terminal, a UI test switches that terminal to the alternate screen, draws on it and reads its keys.

`Sancho.Tests/HeadlessTerminal.cs` prevents that by setting `DisableRealDriverIO=1` in a `[ModuleInitializer]`, before any test runs. This is Terminal.Gui's documented switch for test harnesses. The terminal then keeps its normal screen, and `app.Driver.ToString()` still holds the drawn UI. Any new test project that starts Terminal.Gui needs the same initializer. CA2255 doesn't fire because the test project is an Exe.

The user approved this variable on 2026-12-16 as an exception to the rule in the spec's *Rules for every ticket*. A route without it exists but hasn't been tried:
- `DriverRegistry.Register`, `DriverDescriptor` and `AnsiComponentFactory` are public. A descriptor's factory could return `new AnsiComponentFactory(input, output, sizeMonitor)` with input and output that don't touch the console, and the tests would then call `app.Init(<driver name>)`.
- `ApplicationImpl`, which takes an `IComponentFactory` directly, is internal.

With the switch set, the app draws into memory only:

```csharp
using var app = Application.Create(new VirtualTimeProvider());
app.Init();
app.Driver!.SetScreenSize(120, 30);
using var window = new MainWindow(app, new FakeTimeProvider());
var session = app.Begin(window);
app.LayoutAndDraw(true);              // frames: view.FrameToScreen()
app.Driver.SetScreenSize(200, 50);    // resize
app.LayoutAndDraw(true);
var screen = app.Driver.ToString();   // the screen as text
app.End(session!);
```

Keys can be injected while `app.Run(window)` runs on the test thread. Call `app.InjectKey(key)` (from `Terminal.Gui.Testing`) in an `app.Iteration` handler, and call `RequestStop()` after a set number of iterations, so a broken test fails instead of hanging. `Sancho.Tests/MainWindowTests.cs` does both.

The same handler can advance a `FakeTimeProvider` between key presses, and can open a dialog with `app.Run(dialog)`. That call runs a nested loop, which raises `Iteration` again inside the handler, and it returns when the dialog's session ends. The safety stop must then stop the dialog as well as the main window.

## Found while designing ticket 02

Checked with headless probes against Terminal.Gui 2.6.0 on 2026-12-16 (`DisableRealDriverIO=1`, `VirtualTimeProvider`), unless a line says otherwise.

- `IApplication.Invoke` runs the action at once when called on the main thread, and queues it with `AddTimeout(TimeSpan.Zero, ...)` otherwise. A window's `IsRunningChanged` is raised inside `Begin`, so a dialog run from there (directly or through `Invoke`) runs before the main loop. Stopping every session from inside that dialog then doesn't end the main window: it kept running until the probe's safety stop. Opening the dialog from `AddTimeout(TimeSpan.Zero, ...)`, from the first `Iteration`, or from an `Invoke` queued before `app.Run` works, and stopping every session ends both.
- Enter in a focused `TextField` or `ListView` inside a `Dialog` raises Accept and closes the dialog, with `Canceled` true. This happens even when the dialog's own `Accepting` handler sets `Handled`. Handling the `ListView`'s own `Accepting` does stop it. A mouse double-click on a row selects the row, then raises Accept the same way. An unhandled Esc closes a `Dialog`.
- A handler on `app.Keyboard.KeyDown` that checks `TopRunnableView` sees Enter, Esc and the arrow keys before a dialog's focused `TextField` does. Typed characters still reach the field.
- `TextField` doesn't bind plain ↑/↓, PgUp/PgDn or Esc, so they bubble to its superview. It binds Enter to Accept, Ctrl+↑/↓ to word left/right, and Ctrl+C to Copy.
- A `ListView` with `CanFocus = false` still draws its selected row with the `Active` role's attribute, `[Black,#CCCCCC,Bold]` in the default theme. Other rows use `Normal`, the terminal's default colours.
- `ListView.RowRender`: `e.Row` is the item index, even when the list is scrolled. `e.RowAttribute` starts null; when set, it colours the whole row width, including the selected row.
- A mouse click on a non-focusable `ListView` changes `SelectedItem` and raises `ValueChanged`, and focus stays where it was. `SetSource` resets `SelectedItem` to null and raises `ValueChanged`, and so does setting `SelectedItem` in code.
- `app.RaisePasteEvent(text)` puts the whole text into the focused `TextField` in one `ValueChanged`.
- A red label: `label.SetScheme(new Scheme(new Attribute(new Color(ColorName16.Red), Color.None)))`. The `GettingAttributeForRole` event works too. `Color` clashes with `System.Drawing.Color`, and `Attribute` with `System.Attribute`.
- Dialog tests without a main loop: `app.Begin(window)`, then `app.Begin(dialog)`, then `app.Keyboard.RaiseKeyDownEvent(key)`. This runs the `app.Keyboard.KeyDown` handlers and then the focused view, synchronously. `RequestStop()` then only sets `StopRequested`.
- Provider CLIs, checked with `--help` on this machine (not headless):
  - `claude --help` lists `--permission-prompts` and these `--permission-mode` choices: `acceptEdits`, `auto`, `bypassPermissions`, `manual`, `dontAsk`, `plan`.
  - `codex exec --help` lists `--sandbox` and `--dangerously-bypass-approvals-and-sandbox`.
  - `cursor-agent --help` lists `--force`, `--trust` and `--workspace`.
  - The installs are `claude.exe`, `codex.cmd`/`.ps1` (npm), and `cursor-agent`/`agent` as `.cmd`/`.ps1`.

## Found while building ticket 02

Checked headlessly against Terminal.Gui 2.6.0 on 2026-12-16, by a probe or by the ticket's tests.

- A `Label` has word wrap on by default. With `Width = Dim.Fill()` and no `Height`, its height grows to fit the wrapped text, and a view on the next row draws over the extra rows: a heading `Directory: <long path>` showed only `Directory:`. Word wrap breaks at spaces, and splits a word wider than the label across rows. For one row that cuts long text at the edge, set `label.TextFormatter.WordWrap = false`. For text that must show in full, give the label the rows, for example `Height = Dim.Fill()`.
- `IApplication.Paste` (`PasteEventArgs`: `Text`, `Handled`) is raised for a bracketed paste before the text reaches the focused view, and `app.RaisePasteEvent` raises it the same way. A paste nobody handles goes into the focused `TextField` in one `ValueChanged`. Per the XML docs, setting `Handled` keeps it out of the view, the driver turns bracketed paste on, and in a terminal that has it off a paste arrives as ordinary keys without the event.
- Typing fires a `TextField`'s `ValueChanged` on every key, so code that reacts to a complete value, such as a full path, belongs in `Paste` or on Enter, not in `ValueChanged`.
- `TextField.ValueChanged` is `EventHandler<ValueChangedEventArgs<string?>>`. A handler taking `ValueChangedEventArgs<string>` fails the build under warnings as errors (CS8622).
- A hidden `TextField` loses focus, so typed keys stop reaching it. Call `SetFocus()` when showing it again.
- In a test without a main loop, a dialog that called `RequestStop()` stays on the drawn screen until `app.End`.
- A drawn cell's colours: `app.Driver!.Contents![row, column].Attribute`. `IDriver.Contents` is `Cell[,]?`, and `Cell` is a struct, so `?.` on a cell doesn't compile.
- A mouse click in a main-loop test: from an `app.Iteration` handler, `app.InjectMouse(new Mouse { ScreenPosition = point, Flags = MouseFlags.LeftButtonPressed })`, then the same with `LeftButtonReleased`. On a non-focusable `ListView` row, that selects the row.

## Found while designing ticket 03

Checked with probes on 2026-12-16: Terminal.Gui 2.6.0 headless (`DisableRealDriverIO=1`, `VirtualTimeProvider`), and Windows PowerShell started the way `ShellCommandRunner` starts it.

### Terminal.Gui

- `app.Run` installs `Terminal.Gui.App.MainLoopSyncContext` as the main thread's `SynchronizationContext`, and removes it when `Run` returns. So an `await` on the UI thread continues on the main loop. If code on the UI thread blocks until a task ends, start that task with `Task.Run`: a continuation queued back to the blocked thread would never run. `Agent.Close` waits for a Shell command this way at quit.
- `app.Invoke(action)` from a thread-pool thread runs the action on the main thread during a later iteration, also under `VirtualTimeProvider`. Called after `Run` returned but before the app is disposed, it neither runs the action nor throws. `NotInitializedException`, which it throws once the app is disposed, is public.
- The headless main loop runs about 20 iterations per real second under `VirtualTimeProvider` too (41 in 2.1 seconds). A UI test that waits for a real process needs a safety stop of hundreds of iterations, not 100.
- A `TextField` keeps only the first line of a paste, and drops tabs and other control characters (`OnSanitizingPaste`). `PasteEventArgs.Text` is read-only. To keep every line, handle `IApplication.Paste`, set `Handled`, and call `field.InsertText(text, useOldCursorPos: false)`, which inserts at `InsertionPoint` and moves it past the text. With the default `useOldCursorPos: true`, the text went in reversed and at the wrong place.
- A view can draw its own rows: override `protected override bool OnDrawingContent(DrawContext? context)`, and for each row call `SetAttribute(attribute)`, `Move(0, row)` and `AddStr(text)`. `Move` takes viewport-relative coordinates, and `AddStr` clips at the viewport's edge. The viewport is cleared before each draw. A cell drawn with `ColorName16.DarkGray` reads back as `BrightBlack`.
- `TextFormatter.WordWrapText(text, width)` (static, `Terminal.Gui.Text`) returns a `List<string>`. It keeps leading spaces, breaks at spaces, cuts a word longer than the width, and counts wide characters (CJK) as two columns. An empty string gives no rows at all. `⚙`, `✓`, `✗` and `…` are one column each.

### PowerShell and processes

- `pwsh` isn't installed on this machine; `powershell.exe` is Windows PowerShell 5.1, so that is what Shell commands run in here.
- Through `ProcessStartInfo.ArgumentList`, `-Command` gets the command intact: `Write-Output "a  b"` printed `a  b`, with both spaces.
- Windows PowerShell writes redirected output in the console's code page. With `[Console]::OutputEncoding` set to UTF-8 first, `é ✓ ✗ … ⚙` came through intact, from PowerShell and from a native `cmd /c echo` alike.
- That setup goes on a line of its own. Otherwise every error message quotes it and points at `char:129`; on its own line, errors say `At line:2 char:1` and quote only the user's command. A top-level `Write-Error` still prints the whole script text, setup included, before its message.
- PowerShell pads table output, such as `dir`, to 120 columns with trailing spaces, and puts two blank lines before and after it. The error view wraps at 120 columns too.
- `-NonInteractive` makes `Read-Host` fail at once with an error instead of waiting. `exit 3` gives exit code 3, and a failed cmdlet such as `Get-Item does-not-exist` gives 1.
- Starting `powershell.exe -NoProfile` and running a short command takes 200–350 ms.
- `Process.Kill(entireProcessTree: true)` killed `ping` when it was PowerShell's direct child, and when PowerShell had started it with `Start-Process -NoNewWindow -PassThru`. Reading stopped about 300 ms after the cancel. A child started with `Start-Process -NoNewWindow` writes into the parent's redirected stdout.
- A GUI program the command starts directly, such as `wscript.exe //B` or `notepad`, inherits PowerShell's output handles. PowerShell doesn't wait for it and exited after 0.5 s, but the output pipe stayed open, and the reads didn't end, until the program exited 6 s later. One started with `Start-Process` (no `-NoNewWindow`) doesn't inherit them. So waiting for the end of the output means waiting for every such program.
- A read blocked on a redirected process stream can be cancelled: `StreamReader.ReadAsync(Memory<char>, CancellationToken)` then throws `OperationCanceledException`, and what was read before is kept. `WaitForExitAsync` doesn't wait for the output when the streams are read directly (no `BeginOutputReadLine`).

### System.Text.Json

- With `[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]` on an abstract record and `[JsonDerivedType]` for each derived record, the discriminator is written first, then the derived record's properties, then the base record's `timestamp`.
- Reading an unknown `type`, or a line cut short, throws `JsonException`, and so does a missing constructor parameter under `RespectRequiredConstructorParameters`. The JSON literal `null` deserializes to `null`.
- Serializing a derived type that has no `[JsonDerivedType]` throws `NotSupportedException`. Serializing through the derived type itself, `Serialize<ShellCommandRan>(...)`, leaves out `type`.

## Found while building ticket 03

- A callback registered with `cancellationToken.Register` can be dropped without running. `Cancel()` runs the callbacks one after another on its own thread, newest first. In `ShellCommandRunner`, a later `await ... .WaitAsync(cancellationToken)` resumed the method inline from its own callback; the method finished and disposed the older registration, so the kill registered there never ran, and `ping` was still alive 10 seconds later. The kill now happens in the method's `catch (OperationCanceledException)`.
- In a real terminal (the desktop app's terminal panel, ConPTY), a scratch copy's Shell command output streamed into History line by line through `app.Invoke`. One Ctrl+C stopped `ping` (`(interrupted)`, no `PING.EXE` left), the waiting Shell command then ran, and the second Ctrl+C quit. After a restart, both Shell commands and their output were back.
- Closing that terminal tab while a Shell command ran left no `ping`, PowerShell or Sancho running, and nothing in the History file. The desktop app ends the tab's whole process tree, so Sancho never ran `CloseAll`, and a Shell command is saved only when it ends. This says nothing about closing a Windows Terminal window, which wasn't tried.
- A process started with `CreateNoWindow = true` gets a console of its own, hidden: a PowerShell started that way had a `conhost.exe` child. So when the console Sancho runs in is closed, the close event reaches Sancho but not a Shell command's PowerShell or what it started. Sancho stops Shell commands only in `CloseAll`, after `app.Run` returns, so a Shell command may outlive a closed terminal window. Closing a real window wasn't tried.
- On Windows, .NET's `PosixSignalRegistration` reports the console closing as `PosixSignal.SIGHUP`. This was checked by closing a pseudoconsole, which is what Windows Terminal does when a tab closes. The handler ran 4 ms after the close, on a thread of its own. Windows ended the process between 4.6 and 5.1 seconds after the close, while the handler was still running, and `AppDomain.ProcessExit` wasn't raised. `PosixSignal.SIGTERM` can be registered on Windows too.
- Without a handler, Sancho ended 20 ms after its pseudoconsole closed, with exit code `0xC000013A`. It saved nothing to History, and its Shell command's PowerShell and `ping` kept running until `ping` finished on its own.
- A real-terminal check can run without opening a window. A scratch program (not in the repo) creates a pseudoconsole with `CreatePseudoConsole`, starts Sancho in it, drains the output, and calls `ClosePseudoConsole`. A program started in a pseudoconsole by a process whose output is redirected writes to that redirected output, not the pseudoconsole, unless `STARTF_USESTDHANDLES` is set with no handles.
- On Windows, `PosixSignalRegistration.Dispose()` waits while that registration's handler is running. In a probe, the SIGHUP handler waited for the main thread, and the main thread disposed the registration before releasing the handler. `Dispose()` hung until the handler gave up after 3 seconds, and the process ended as soon as the handler returned, before `Dispose()` did. The first version of Sancho's handler did the same: it saved everything, but never logged `Sancho stopped`, and it ended 4 seconds after the close. So `Program.cs` logs `Sancho stopped` and then releases a waiting handler, before the registrations are disposed.
- After the console closes, `IApplication.Invoke` from the SIGHUP handler still reaches the main loop. Terminal.Gui keeps running long enough for `app.Run` to return and for `CloseAll` and `Save` to finish: Sancho ended 0.2 seconds after its pseudoconsole closed.

## Found while building ticket 04

### Claude Code 2.1.349

- `claude --help` lists `--permission-mode` with the choices `acceptEdits`, `auto`, `bypassPermissions`, `manual`, `dontAsk` and `plan`, and `--permission-prompts <target>`. `--session-id` must be a valid UUID.
- `claude auth status` printed `"loggedIn": false` and `"authMethod": "none"` from the Claude desktop app's Code tab, but `"loggedIn": true`, `"authMethod": "oauth_token"` and `"apiProvider": "firstParty"` in the app's Terminal panel, which runs the user's own PowerShell, with the same `configDirectory`. The login comes from the user's terminal environment, which the Code tab's processes don't have. Run from the user's terminal, `claude auth status` is a reliable login check.
- A `claude -p` started from the Code tab failed with `Not logged in`; the scratch recorder, run from the Terminal panel, ran real Turns. So a real Claude Code check runs from the user's terminal. A child process inherits its parent's environment, which is how a Sancho started from that terminal passes the login on to `claude`; Sancho leaves the environment alone.
- With the user's own `SessionStart` hook, `system` lines with the subtypes `hook_started` and `hook_response` come before the first `system`/`init`.
- In stream-json input mode a `system`/`init` line comes at the start of every Turn, right after the `user` line is written, not only when the process starts. It is about 9 KB: besides `cwd`, `session_id`, `tools`, `model` and `permissionMode`, it lists the plugins, local paths and `capabilities` such as `interrupt_receipt_v1`, so the recordings in `Sancho.Tests/Recordings` keep only a few of its fields.
- Each content block comes in an `assistant` line of its own, with the same `message.id`. A model that thinks sends `thinking` blocks, and `system` lines with the subtype `thinking_tokens`, dozens per Turn.
- A refused Tool call gives a `system` line with the subtype `permission_denied` (`tool_name`, `tool_use_id`, `decision_reason`, and `message` as a string, not an object), then the `user` line whose `tool_result` has `"is_error":true` and the text `Permission for this tool use was denied. …`. With `--permission-mode manual`, `Write` and PowerShell's `Set-Content` were refused, and the model said so in its answer. PowerShell's `Get-ChildItem` ran without approval; the `user` line's `tool_result_meta` says the user's settings allowed it (`"decision":"accept","source":"config"`).
- An interrupt: the `control_request` got a `control_response` (`"subtype":"success"`, `"response":{"still_queued":[]}`) 16 ms later. Then came the answer written so far, as an `assistant` text line; a `user` line whose content is the text block `[Request interrupted by user]`; and, 21 ms after the interrupt, a `result` with `"is_error":true`, `"subtype":"error_during_execution"` and `"terminal_reason":"aborted_streaming"`. Its `errors` held a diagnostic and an unrelated error from the provider, so an interrupted Turn's error isn't worth showing. The process stayed up, and the next Turn in it worked.
- Closing stdin ended the process within 0.4 s, with exit code 0.
- A second process started with `--resume <id>` answered from the earlier Turns. It wrote only its own Turn (`system`/`init`, the answer, the `result`); nothing from before was replayed.
- `--resume` with an ID that doesn't exist writes `No conversation found with session ID: <id>` to stderr, and one line to stdout: a `result` with `"subtype":"error_during_execution"`, `"is_error":true`, `"num_turns":0`, `"errors":["No conversation found with session ID: <id>"]` and `"startup_failure_reason":"resume_target_not_found"`. It exits with code 1 once stdin closes.
- Without a login, a Turn gives an `assistant` line whose only block is the text `Not logged in · Please run /login`, with `"model":"<synthetic>"`, `"error":"authentication_failed"` and `"is_api_error_message":true`, and then a `result` with `"is_error":true` but `"subtype":"success"`, `"result":"Not logged in · Please run /login"` and `"terminal_reason":"api_error"`. So only `is_error` tells a failed Turn from a completed one. The process exits with code 1 once stdin closes. That failed first Turn still created the Conversation's file under `~/.claude/projects/`.
- The recordings come from those runs, cut to one Turn each, with hook lines dropped, the `init` line shortened, and the work folder, the provider's model name and thinking signatures replaced.
- Sancho's adapter (`ClaudeCodeConversation`), driven by a scratch tool against the real `claude` from the user's terminal: "list the files here" gave a Tool call and its `✓`, the answer, and a completed Turn. This time the Tool was `Bash` with `ls -la`; the earlier run used `PowerShell`, so the Tool name in a Tool call line is whatever Claude Code picks. A Turn stopped 3 seconds in, while the model was still thinking, ended `Interrupted` 21 ms after the stop, with no answer text. After `Dispose` killed that process, a new one started with `--resume` answered from the earlier Turns: killing the process loses nothing of the Conversation. No `claude` process was left running.

### Processes and channels

- `ChannelReader<T>.ReadAsync` with a token that is already cancelled throws `OperationCanceledException` even when items are waiting, and the items stay in the channel. So a stopped Turn writes its interrupt first and then reads on, even when the `result` is already waiting.
- With `UseShellExecute = false`, `Process.Start` starts a `.cmd` file (Windows runs it through `cmd.exe`), and its arguments arrive intact. A `.ps1` fails with a `Win32Exception` (not a valid application), which a Turn shows as `Could not start Claude Code: …`. `PathSearch` tries `.exe` before `.cmd` in each folder.
- A PowerShell script that reads stdin and writes stdout passes `é` through only with both `[Console]::InputEncoding` and `[Console]::OutputEncoding` set to UTF-8: with only the output one set, `é` comes back as `├⌐`; with only the input one, as `�`. With neither, it passes by accident in code page 437, because the bytes go through unchanged.

### Terminal.Gui

- `app.InjectKey(key)` handles the key before it returns. A key that opens a dialog runs the dialog's nested loop inside that call, and the loop raises `Iteration` again. So a test sets its next step before injecting such a key; set after, it overwrites the step the nested handler set.
- `⚙` (U+2699), `•` (U+2022) and `✓` (U+2713) take one column each (`GetColumns()`), and the Agent list draws them that way: the `•` lands two columns after the `⚙`.
- Colours, checked with a probe: `new Color(ColorName16.Cyan)` is RGB(0, 255, 255) and `ColorName16.Magenta` RGB(255, 0, 255), the pure shades; `BrightCyan` (97, 214, 214) and `BrightMagenta` (180, 0, 158) are softer. `new Color(StandardColor.Orange)` is RGB(255, 165, 0), and `StandardColor` has the other W3C colour names. Terminal.Gui draws true colour (24-bit) by default; with `Force16Colors`, a colour becomes its closest named one, and `GetClosestNamedColor16()` gives Yellow for orange.

### Tests

- xUnit's analyzers xUnit1051 (pass `TestContext.Current.CancellationToken` to a method that takes a token) and xUnit1031 (don't block on a task in a test; make the test `async`) fail the build, because warnings are errors.
- `Assert.Equivalent` compares collections without regard to order, so tests that check the order of events compare item by item.
- A C# raw string literal takes the line endings of its source file, which depend on the checkout (`core.autocrlf=true` here), so `Instructions.Default` is normalized with `ReplaceLineEndings("\n")`.

## Found while building ticket 05

### Codex 0.177.4

- Installed with npm. `%APPDATA%\npm\` holds three shims, `codex.cmd`, `codex.ps1` and `codex` (a shell script), and the package in `node_modules\@openai\codex\`, whose entry point is `bin\codex.js`. The `.cmd` shim runs a `node.exe` from its own folder if there is one, else `node` from PATH (here `C:\Program Files\nodejs\node.exe`). `codex.js` starts the package's native `codex.exe` with the same stdin, stdout and stderr, so a program that starts node on `codex.js` talks to the native program.
- `codex login status` printed `Logged in using ChatGPT` from the Claude desktop app's Code tab. Unlike `claude`, Codex runs work from there.
- The runs below came from a scratch program that started node on `codex.js` with a hidden console (`CreateNoWindow`) and UTF-8 pipes, wrote the Message to stdin and closed it. They ran in a scratch folder that isn't a git repository, and no trust question came.
- A first Turn, `exec --json --skip-git-repo-check --sandbox read-only -` with "list the files here": `thread.started` (with `thread_id`) 0.8 s after the start, then `turn.started`, an `agent_message` with the `phase` `commentary`, a `command_execution` started and then completed, a second `agent_message` with the `phase` `final_answer`, and `turn.completed` with `usage` at 10.2 s. Codex exited with code 0 a second later.
- Every Turn that ran, all with `--sandbox read-only`, wrote 4 lines to stderr when it started. The first begins `WARNING: This thread is configured to ask a human for approval.` and says that `codex exec` rejects approval requests at once; three lines of advice follow. So unless something comes later, a Turn's last stderr line is that advice.
- An `agent_message` came only as `item.completed`, with `text` and `phase`. A `command_execution` came as `item.started` (`status` `in_progress`, `exit_code` null) and then `item.completed` (`status` `completed`, `exit_code` 0, and `aggregated_output`). Its `command` is the whole shell invocation, `"C:\WINDOWS\System32\WindowsPowerShell\v1.0\powershell.exe" -Command 'Get-ChildItem -Force | Select-Object Mode, Name'`, so Sancho shows the command inside it.
- Codex numbers items from `item_0` in every process, so the same item IDs come back every Turn. History matches a Tool call's end to its start by ID, so `CodexConversation` puts an ID of the Turn's own before Codex's.
- A later Turn, `exec --sandbox read-only resume <id> --json --skip-git-repo-check -`, also starts with `thread.started`, repeating the ID, and it remembered the earlier Turns. Codex's file for the Conversation, under `~/.codex/sessions/<year>/<month>/<day>/`, records each Turn's settings: all three Turns ran with the read-only sandbox and on-request approvals. So a `--sandbox` placed before `resume` applies to the resumed Turn.
- After `turn.completed`, Codex took 0.8 to 1 s to exit, so Sancho lets it exit by itself, for up to 5 seconds, before it kills it.
- A resumed Turn running `Start-Sleep -Seconds 25` was killed 15 s in with `Process.Kill(entireProcessTree: true)` on node. Before the kill, node had `codex.exe`, two `node_repl`, `codex-code-mode-host`, `powershell` and five `conhost` processes under it; a second after, none was running. The output stopped at the command's `item.started`, and the exit code was -1. The next resume remembered the Turns before the kill.
- Resuming an ID Codex doesn't know wrote nothing to stdout and one line to stderr, `Error: thread/resume: thread/resume failed: no rollout found for thread id <id> (code -32600)`, and exited with code 1 after 0.6 s.
- A first Turn with an unknown model (`-m sancho-no-such-model`) exited with code 1 after these lines:
  1. `thread.started`;
  2. an `item.completed` whose item has the type `error`: a warning that the model's metadata wasn't found;
  3. `turn.started`;
  4. a top-level `error` saying the model isn't supported with a ChatGPT account;
  5. `turn.failed`, whose `error.message` repeats it.
- In Codex's source (`codex-rs/exec/src/event_processor_with_jsonl_output.rs` and `exec_events.rs`):
  - Every error Codex reports becomes a top-level `error` line, retries included, and the Turn goes on, so `turn.completed` can still follow one.
  - `turn.failed` comes when the Turn ends in failure.
  - When a Turn ends, items that started and didn't finish get an `item.completed` that copies their status, which can still be `in_progress`. A Tool call can get an `item.started` and nothing more.
  - A declined patch is reported as `failed`. A `file_change` can arrive as `item.completed` without an `item.started`.
  - There are more item types than the spec names: `reasoning`, `todo_list`, `error`, and newer ones such as `collab_tool_call`. Sancho ignores them.

### Sancho's Codex adapter against the real codex

A scratch program drove `CodexProvider.Open(...).RunTurn(...)` with the read-only option, from the Code tab. It was built outside the repo from a copy of `Sancho/`, and named `Sancho.Tests` so that `InternalsVisibleTo` let it use Sancho's internal classes.

- `FindLaunch` picked `C:\Program Files\nodejs\node.exe`, with the npm install's `codex.js` as its first argument.
- "list the files here" gave:
  1. the commentary answer;
  2. the `Shell` Tool call `Get-ChildItem -Force | Select-Object Mode, Name`, finished as succeeded;
  3. the answer;
  4. `TurnEnded` `Completed`, at 10.2 s.

  `RunTurn` finished 1.1 s later, once Codex had exited by itself.
- A resumed Turn running `Start-Sleep -Seconds 30` was stopped 2 s after its Tool call started. The Tool call finished as failed and the Turn ended `Interrupted`, 89 ms after the stop.
- The next resume answered `You asked me to list the files in the current directory.`
- Resuming an unknown ID failed after 0.8 s with `Codex can't resume this conversation: Error: thread/resume: …`, and `CanResume` was false.
- After each run, no new `codex` or `node` process was left.

### Tests

- Windows PowerShell 5.1 refuses a lone `-` argument after `-File`: `powershell.exe -File t.ps1 exec --json -` fails with `Cannot process argument because the value of argument "name" is not valid` and exit code 1. Through `-Command '& ./t.ps1'`, the later arguments become part of the command and reach the script intact. So the stand-in Codex in `CodexConversationTests` runs that way, from its own folder, and records its arguments with `[Environment]::GetCommandLineArgs()`. `pwsh` isn't installed on this machine, so the stand-in tests ran on Windows PowerShell.

## Found while building ticket 06

### Cursor Agent 2026.10.01-e373342

- Cursor's Windows installer put it in `%LOCALAPPDATA%\cursor-agent\`, which is on the user's PATH: `cursor-agent.cmd`, `cursor-agent.ps1`, and identical `agent.cmd` and `agent.ps1`, plus `versions\<version>\` with a bundled `node.exe`, `index.js` and helper programs such as `rg.exe`. The `.cmd` shim runs the `.ps1` through `powershell.exe -File`. The `.ps1` runs `node.exe index.js` from its own folder if both are there, otherwise from the newest folder under `versions\`, picked by the date in its name (`YYYY.MM.DD-<commit>`, or `YYYY.MM.DD-HH-MM-SS-<commit>`). It also sets two environment variables, which Sancho doesn't: `CURSOR_INVOKED_AS`, which only changes the command name Cursor Agent's messages show (without it they say `agent`, as in `Please run 'agent login' first`), and `NODE_COMPILE_CACHE`, a startup cache.
- `versions\<version>\.running\` holds empty files named after process IDs, some weeks old; they look like markers the updater reads.
- `--help` lists, among others, `-p`/`--print`, `--output-format text|json|stream-json`, `--stream-partial-output`, `--resume [chatId]`, `-f`/`--force` (alias `--yolo`), `--trust`, `--workspace <path-or-name>`, `--mode plan|ask`, `--sandbox enabled|disabled`, and the commands `status`, `login` and `create-chat`.
- The login had lapsed. `cursor-agent status` printed `✓ Login successful!` and `Logged in (unable to fetch user details)`, from the Code tab and from the user's terminal alike. Yet every print-mode Turn, from both and through the shim or straight to node, failed within a second: nothing on stdout, `Error: Authentication required. Please run 'agent login' first, or set CURSOR_API_KEY environment variable.` on stderr, and exit code 1. So `status` isn't a reliable login check; a print-mode Turn is. Logging in again needs the user: `cursor-agent login` opens a browser.
- So no real Turn ran, and the facts below come from the installed version's own code: `7671.index.js` in the version folder (print mode) and `2633.index.js` (Cursor's tool-call summaries for its ACP server).
  - The stream-json lines: `system` with the subtype `init` (`apiKeySource`, `cwd`, `session_id`, `model`, and `permissionMode`, always `default`); a `user` line that echoes the prompt; then `thinking` (subtype `delta`), `assistant`, `tool_call` (subtypes `started` and `completed`), `retry`, `connection`, `interaction_query` and other `system` subtypes such as `task_notification`; and last a `result`. Every line carries `session_id`.
  - Without `--stream-partial-output`, answer text is buffered: an `assistant` line carries the text since the last Tool call, written when the next Tool call starts and again before the `result`.
  - A completed Turn's `result` has `"subtype":"success"`, `"is_error":false`, `duration_ms`, `duration_api_ms`, `result` (all the answer text, joined without separators), `session_id`, `request_id`, and `usage` when known.
  - An error writes no `result`. Print mode writes the error to stderr, as `Error: <message>`, and exits with code 1; a SIGINT writes `Operation cancelled`. So the spec's failed `result` (`is_error` true) doesn't occur in this version, though the old code and its tests handled one.
  - The `result` is written before Cursor Agent saves the Conversation to its store and exits. Killing it right after the `result` could lose the Turn, so Sancho lets it exit by itself first, for up to 5 seconds, as it does for Codex.
  - A `tool_call` line has `call_id`, `tool_call`, `model_call_id`, `session_id` and `timestamp_ms`. `tool_call` is the protobuf JSON of a one-of: one key such as `readToolCall`, whose value has `args` and, once completed, `result`. `result` is a one-of too: `success`, `error`, `failure` (a shell command's non-zero exit code) and others. With `--capture-env`, a completed shell Tool call also carries `env`, a snapshot of the environment; Sancho doesn't pass that flag.
  - The `args` fields Cursor's own summaries read: `command` (shell), `path` (read, edit, delete, ls), `pattern` and `path` (grep), `globPattern` or `pattern` (glob), `query` (semSearch), `searchTerm` (webSearch), `url` (webFetch, fetch), `providerIdentifier` and `toolName` (mcp), and `description` (task).
  - A `call_id` comes from the model's stream. Whether one can repeat in a later process couldn't be checked, so Sancho puts an ID of the Turn's own in front, as for Codex.
  - Print mode refuses a workspace Cursor Agent doesn't trust yet, with `⚠ Workspace Trust Required` and advice on stderr and exit code 1, unless `--trust` (which saves the trust) or `--force`/`--yolo` (which skips the check) is passed. So Sancho always passes `--trust`, as the spec says to if Cursor refuses the folder.
  - `--resume <id>` opens `<id>\store.db` in Cursor Agent's chats folder and creates the folder and the database when they are missing. So an ID Cursor Agent doesn't know gives an empty Conversation, not an error, and Sancho can't tell that a resume failed.
  - An empty prompt fails with `Error: No prompt provided for print mode`.

### Command-line length

- On Windows, `Process.Start` builds the command line from the executable, in quotes, and the `ArgumentList`, each argument quoted and escaped .NET's way. A scratch program counted those characters the same way. It started `hostname.exe` with a 32,766-character command line, and failed at 32,767 with `Win32Exception` 206, `The filename or extension is too long`. That held for plain text, for text with quotes and backslashes, and for multi-line text with `é ✓`. `ProviderLaunch.CommandLineLength` counts the same way.

### Tests

- `powershell.exe -File <script> <arguments>` passes every argument intact to the script's `[Environment]::GetCommandLineArgs()`. That includes `-p`, `--force`, and a multi-line text with quotes, `$env:PATH`, parentheses, backticks, trailing backslashes and `é ✓`, which PowerShell doesn't evaluate. A stdin the caller has closed reads as empty. So the stand-in Cursor Agent runs with `-File`; Codex's stand-in can't, because Windows PowerShell rejects its lone `-` argument.

## Found while building ticket 07

### NAudio 3.3.0

Checked on 2026-12-17 with scratch programs outside the repo, against the devices on this machine.

- NAudio 3.3.0 is the newest release on NuGet (3.0.0 to 3.3.0 exist). Its packages (`NAudio`, `NAudio.Core`, `NAudio.Wasapi`, `NAudio.WinMM`, `NAudio.Midi`) target plain `net9.0`, so Sancho keeps `net10.0`. `NAudio.Midi` also has a `net9.0-windows10.0.19041` build, which a `net10.0` project doesn't pick.
- `WasapiCapture` and `WasapiLoopbackCapture` are `[Obsolete]` in 3.3.0, which fails the build here (CS0618 under warnings as errors). Their replacement is `new WasapiRecorderBuilder().WithDevice(device)`, plus `.WithLoopbackCapture()` for a playback device, then `.Build()`, which returns a `WasapiRecorder`. Without `WithFormat`, it captures in the device's mix format.
- `WasapiRecorder.DataAvailable` is a `CaptureDataAvailableHandler(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)`; the span is valid only during the call. `RecordingStopped` is `EventHandler<StoppedEventArgs>`, and its `Exception` is the error.
- NAudio 3's WASAPI types carry `[SupportedOSPlatform("windows")]`, so on `net10.0` every call to them fails the build with CA1416. A class marked `[SupportedOSPlatform("windows")]` may use them. Code that isn't marked gets CA1416 when it uses such a class. After an early `if (!OperatingSystem.IsWindows()) return`, a probe got no warning for a direct `new`, a generic type argument (`AddSingleton<IAudioCapture, MicrophoneCapture>()`), or a local function. A lambda still warned, after that guard and even inside an `if (OperatingSystem.IsWindows())` block. Without the guard, the generic registration warns too, so `Program.cs` starts with that guard (`Sancho runs only on Windows.`). An assembly-wide `[SupportedOSPlatform("windows")]` made the test project fail to build.
- `MMDeviceEnumerator.CreateNotificationClient(useSynchronizationContext: false)` returns an `MMDeviceNotificationClient` with the events `DeviceStateChanged` (`DeviceId`, `NewState`), `DeviceAdded` and `DeviceRemoved` (`DeviceId`), `DefaultDeviceChanged` and `PropertyValueChanged`. With `false`, they come on a Windows audio thread. NAudio's docs say a handler must not block or call into the audio stack, for example by disposing a recorder. Disposing the client unregisters it.
- `NAudio.Dsp.WdlResampler` is Span-based in 3.x: `ResamplePrepare(int, int, out Span<float>)` and `ResampleOut(Span<float>, int, int, int)`. For a stream pushed in pieces, use feed mode, `SetFeedMode(true)`. In the default output-driven mode, handing it fewer input samples than it asked for makes WDL flush, padding with zeros.
- The process's main thread is MTA, and `Stopwatch.Frequency` is 10 MHz here.
- This machine's active devices, all with a `WaveFormatExtensible` IEEE float mix format:
  - recording: `Headset (soundcore Space Q45)` at 16 kHz mono (a Bluetooth headset), and `Microphone Array (AMD Audio Device)` at 48 kHz with 4 channels, the default;
  - playback: `Speakers (Realtek(R) Audio)`, and `Headphones (soundcore Space Q45)` (the default), both 48 kHz stereo.

  Over 20 more endpoints are listed as `NotPresent`, `Unplugged` or `Disabled`, some sharing a name. Device IDs look like `{0.0.1.00000000}.{guid}` for recording and `{0.0.0.00000000}.{guid}` for playback.
- A 2-second capture of the default microphone, from the Code tab: the first callback came 553 ms after the start. Callbacks alternated between 7,680 bytes (10 ms) and 0 bytes, so empty callbacks are normal. Audio arrived at real-time rate, but every sample was exactly zero. A Windows privacy setting or a muted microphone could explain that; it wasn't looked into.
- Loopback capture of the default playback device while nothing played got no callbacks at all in 2 seconds. While a quiet tone played, it got 10 ms callbacks (3,840 bytes), some empty ones, and 33 packets with the `Silent` flag. So loopback produces no audio while the device plays nothing, and Sancho fills that time with silence itself (`FrameConverter.FillSilence`).
- Sancho's own adapters, run for 2 seconds each by a scratch program on 2026-12-17 afternoon, when the Bluetooth headset was off, so only the AMD microphone array and the Realtek speakers were listed:
  - `MicrophoneCapture.Start` blocked for 560 ms, and `LoopbackCapture.Start` for 472 ms. Starting capture runs on the UI thread, so the screen pauses that long when an input starts.
  - The microphone gave a 512-sample frame every 32 ms (30.3 to 33.1 ms apart by timestamp), each raised 32 to 41 ms after its first sample, all on one thread. Every sample was zero again.
  - Loopback with nothing playing gave silent frames from `FillSilence` exactly 32.0 ms apart, raised 235 to 331 ms after their first sample: the 200 ms margin plus the 100 ms timer. The timer's frames come on thread-pool threads, so `FrameCaptured` arrives on more than one thread, one frame at a time.

## Found while showing the directory in History's title

Checked on 2026-12-17 by `HistoryPanelTests`, which draw the panel offscreen.

### Terminal.Gui

- A `FrameView`'s title is drawn between the border's corner and bar glyphs, `╭┤Title├──╮`, so it gets `Frame.Width - 4` columns and no padding. A title of exactly that width shows whole at panel widths 26 and 27. `HistoryPanel.TitleFor` uses that figure and measures with `GetColumns()`, so wide characters count as two.
- `Title` is hotkey text. A `_` is taken as the hotkey marker and isn't drawn, so the title string `History · C:\dev\my_project` drew as `History · C:\dev\myproject`. Setting `HotKeySpecifier = new Rune(0xffff)` in the constructor turns that off. Any view whose title shows user text needs it.
- `FrameChanged`, a public event, fires when a view's resolved size changes, including at the first layout. `HistoryPanel` recomputes its title there. Setting `Title` inside it redraws without another layout.

## Found while building ticket 08

Checked on 2026-12-17 with builds, a hex dump, and reads of the package's files.

### sherpa-onnx 2.0.4

- `org.k2fsa.sherpa.onnx` 2.0.4 restores from the local package cache and builds on `net10.0` with warnings as errors, with no NU19xx warnings.
- The package has no XML docs. Reflection over its `sherpa-onnx.dll` in Windows PowerShell 5.1 failed: `GetTypes()` threw `ReflectionTypeLoadException` and no type loaded. So member names were checked against the DLL's metadata strings with `grep -a`, and then by the compiler.

### Tests

- `Sancho.Tests/Recordings/known-words.wav` has an 18-byte `fmt ` chunk, so its `data` chunk starts at byte 46, not 44. The real-model test walks the RIFF chunks for that reason.
- The old `~/.sancho/models` folder holds `sherpa-onnx-whisper-<model>` folders with the four file names the code expects (`<model>-encoder.int8.onnx`, `<model>-decoder.int8.onnx`, `<model>-tokens.txt` and `silero_vad.onnx`). Once `MoveOldModels` renames it to `speech-models`, the real-model test finds a model.

### sherpa-onnx with the real models

Checked on 2026-12-17 with scratch programs outside the repo. They read the old `~/.sancho/models` in place and wrote nothing there.

- Reflection over the package works from .NET 10. The VAD API is `VoiceActivityDetector(VadModelConfig, float bufferSeconds)` with `AcceptWaveform(float[])`, `IsSpeechDetected()`, `IsEmpty()`, `Front()` (a `SpeechSegment` with `long Start` and `float[] Samples`), `Pop()`, `Reset()`, `Flush()` and `Clear()`. `VoiceActivityDetector`, `OfflineRecognizer` and `OfflineStream` are `IDisposable`.
- `IsSpeechDetected()` turns true only after `MinSpeechDuration` of speech, and stays true for `MinSilenceDuration` after speech stops. The VAD dates the start back to the newest sample − 2 windows − `MinSpeechDuration`. With the settings in `SherpaSpeechRecognizer`, the known-words WAV placed 0.5 s into silence gave starts at 0.582 s and 1.990 s and ends at 1.628 s and 3.388 s. The comma pause made two runs, which the Transcriber's one-second rule joins.
- sherpa allocates the VAD's whole buffer up front, `bufferSeconds × 16000` floats, so 660 s would take 42 MB per input.
- base.en loads in 0.5 s and decodes the 3.6 s WAV in 0.2 s. medium.en loads in 3.4 s and decodes it in 2.0 s. Both gave "Open the red door, then close the blue window." exactly.
- On 2 s of pure silence, Whisper returns "[" (base.en) or "You" (medium.en). On quiet noise it returns "(buzzing)" or "[BLANK_AUDIO]". The −40 dB check and the noise-text filter both matter.
- Over 30 s, sherpa writes "Only waves less than 30 seconds are supported..." and truncates the audio, and medium.en then exited with code 255. Decoding needs windows of at most 28 s.
- The native code writes its warnings to stderr, the console Terminal.Gui draws on. One example is "the decode stopped at the token limit" (6 tokens a second, 224 context tokens), seen on 29.5 s of fast repeated speech. Text written this way would mark the screen until a redraw.

## Found while building ticket 09

Checked on 2026-12-17 by the ticket's tests.

- `FakeTimeProvider` runs a `CreateTimer` callback synchronously inside `Advance`, on the thread that calls `Advance`. `Agent`'s quiet timer only calls `mainThread.Post(StartTurnIfReady)`, so with `InlineMainThread` in tests the re-check runs inline, and the fake timer drives `StartTurnIfReady` directly with no real waiting.
- `HeardThroughout` treats a toggle at `start` or `end` as during the Utterance. `FakeTimeProvider` starts at 0, so a test that mutes an input at the initial timestamp and routes an Utterance whose `StartedAt` is that same timestamp gets nothing; advance at least a tick after `ToggleMuted` before stamping the Utterance's start, as `AgentListTests` already did.
