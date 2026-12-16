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
