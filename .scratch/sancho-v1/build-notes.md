# Build notes

Facts verified while building Sancho v1, for whoever builds the next tickets. Each one was checked against a build or a run unless it says otherwise. The ticket 01 session wrote the first version on 2026-12-16.

## Build and test setup

- The machine's default SDK is .NET 11 (11.0.100). The projects target `net10.0` and build with it, so `global.json` has no `sdk` pin.
- `xunit.v3` 4.x runs on Microsoft Testing Platform v2. On a .NET 10 or later SDK, `dotnet test` fails with "Testing with VSTest target is no longer supported" unless `global.json` has `"test": { "runner": "Microsoft.Testing.Platform" }`, which the repo has. Test projects need `<OutputType>Exe</OutputType>`. xunit.v3 4.x adds no global `using Xunit`, so the test project has `<Using Include="Xunit" />`.
- Terminal.Gui 2.6.0 brings in System.Text.Json 11.0.0, which has two high-severity advisories. With warnings as errors, restore then fails with NU1903, so `Sancho.csproj` references System.Text.Json 11.0.1 directly. Drop that reference once a Terminal.Gui release depends on 11.0.1 or later.
- Terminal.Gui 2.6.0 depends on Microsoft.Extensions.* 11.0.0, so the app uses version 11.0.1 of DependencyInjection and Logging, which support `net10.0`. Serilog.Extensions.Logging 11.0.1 and Serilog.Sinks.File 8.0.0 go with them.
- The spec's other packages come with the tickets that use them: NAudio 3.x (latest stable 3.3.0), org.k2fsa.sherpa.onnx 2.x (latest 2.0.4) and Microsoft.Extensions.TimeProvider.Testing (latest 11.1.0). Check each one for NU19xx warnings when you add it.

## Terminal.Gui 2.6.0

- Use the instance API: `using IApplication app = Application.Create(); app.Init(); app.Run(window);`, with `app.RequestStop()` and `app.TopRunnableView`. The static `Application.Init`, `Run` and `Shutdown` belong to the legacy API.
- For exact member names, search the package's XML docs at `%USERPROFILE%\.nuget\packages\terminal.gui\2.6.0\lib\net10.0\Terminal.Gui.xml`. They document internal members too, so check that a member is public before relying on it.
- Key order: `app.Keyboard.KeyDown` (an `EventHandler<Key>`) fires before any view sees the key, and `key.Handled = true` stops it there. Then the focused view and its superviews get it, then application-level bindings.
  - Esc is Terminal.Gui's default quit key, and `TextField` has its own bindings for Ctrl+End, Ctrl+↑/↓, Ctrl+Delete and others.
  - That is why Shortcuts are handled in `app.Keyboard.KeyDown`, and only while `app.TopRunnableView` is the main window. Dialogs keep their own keys, including Esc to close.
- `Key` equality ignores `Handled`. `Key.Delete` is the Delete key; `Key.DeleteChar` is something else.
- A view with `Width = Dim.Width(other)` keeps `other`'s old width after a resize when it is laid out before `other`. That happens when `other` depends on it, as with `other.Height = Dim.Fill(to: thisView)`. Give such a view its own `Dim.Percent(...)`.
- Multi-line text without wrapping needs both `TextFormatter.WordWrap = false` and `TextFormatter.MultiLine = true`. With `WordWrap = false` alone, the newlines are lost. The defaults are `WordWrap = true` and `MultiLine = false`. With `Height = Dim.Auto(DimAutoStyle.Text)`, the view is one row per line plus its border.
- Setting `Text` during layout, in `ViewportChanged` or `FrameChanged`, doesn't trigger another layout, so a `Dim.Auto` height stays stale. Compute sizes up front, or use a `Dim.Func` that reads the superview's `Viewport`.

## Testing Terminal.Gui code offscreen

`Application.Create(new VirtualTimeProvider())` (from `Terminal.Gui.Time`) gives virtual time, not a headless driver. `app.Init()` picks the platform default, which on Windows is the `ansi` driver. That driver reaches the terminal through `CONOUT$` and `CONIN$` even when stdout is redirected. So under `dotnet test` in a real terminal, a UI test switches that terminal to the alternate screen, draws on it and reads its keys.

`Sancho.Tests/HeadlessTerminal.cs` prevents that by setting `DisableRealDriverIO=1` in a `[ModuleInitializer]`, before any test runs. This is Terminal.Gui's documented switch for test harnesses. The terminal then keeps its normal screen, and `app.Driver.ToString()` still holds the drawn UI. Any new test project that starts Terminal.Gui needs the same initializer. CA2255 doesn't fire because the test project is an Exe.

The variable was put to the user on 2026-12-16, under the rule in the spec's *Rules for every ticket*. A route without it exists but hasn't been tried:
- `DriverRegistry.Register`, `DriverDescriptor` and `AnsiComponentFactory` are public. A descriptor's factory could return `new AnsiComponentFactory(input, output, sizeMonitor)` with input and output that don't touch the console, and the tests would then call `app.Init(<driver name>)`.
- `ApplicationImpl`, which takes an `IComponentFactory` directly, is internal.

With the switch set, the app draws into memory only:

```csharp
using var app = Application.Create(new VirtualTimeProvider());
app.Init();
app.Driver!.SetScreenSize(120, 30);
using var window = new MainWindow(app);
var session = app.Begin(window);
app.LayoutAndDraw(true);              // frames: view.FrameToScreen()
app.Driver.SetScreenSize(200, 50);    // resize
app.LayoutAndDraw(true);
var screen = app.Driver.ToString();   // the screen as text
app.End(session!);
```

Keys can be injected while `app.Run(window)` runs on the test thread. Call `app.InjectKey(key)` (from `Terminal.Gui.Testing`) in an `app.Iteration` handler, and call `RequestStop()` after a set number of iterations, so a broken test fails instead of hanging. `Sancho.Tests/MainWindowTests.cs` does both.
