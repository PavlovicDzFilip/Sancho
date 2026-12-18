using Microsoft.Extensions.Logging;
using Sancho.Agents;
using Sancho.Storage;

namespace Sancho.Audio;

// Captures each input while an available Agent hears it, and keeps the status and level that the status line shows.
internal sealed class AudioInputs : IDisposable
{
    private static readonly Input[] Inputs = [Input.Me, Input.Others];

    // A device that stops delivering frames shows no level, so its meter doesn't freeze.
    private static readonly TimeSpan FrameFreshness = TimeSpan.FromMilliseconds(250);

    // Each frame the meter keeps this share of its last level, unless a louder frame arrives.
    private const float LevelKept = 0.8f;

    private readonly Dictionary<Input, IAudioCapture> _captures = [];
    private readonly Dictionary<Input, InputState> _states = [];
    private readonly SanchoHome _home;
    private readonly AgentList _agents;
    private readonly IMainThread _mainThread;
    private readonly TimeProvider _time;
    private readonly ILogger<AudioInputs> _logger;
    private bool _started;
    private bool _disposed;

    public AudioInputs(
        IEnumerable<IAudioCapture> captures, SanchoHome home, AgentList agents, IMainThread mainThread, TimeProvider time,
        ILogger<AudioInputs> logger)
    {
        _home = home;
        _agents = agents;
        _mainThread = mainThread;
        _time = time;
        _logger = logger;
        foreach (var capture in captures)
        {
            var input = capture.Input;
            _captures.Add(input, capture);
            _states.Add(input, new InputState(
                frame => OnFrameCaptured(input, frame),
                () => _mainThread.Post(() => OnLost(input)),
                () => _mainThread.Post(UpdateInputs)));
        }
    }

    public AppConfig Config { get; private set; } = AppConfig.Empty;

    public event Action<Input, AudioFrame>? FrameCaptured;

    // Raised when a running capture stops, for any reason, on the thread that stopped it.
    public event Action<Input>? CaptureStopped;

    public void Load() => Config = AppConfig.Load(_home);

    public string? DeviceId(Input input)
    {
        if (input == Input.Me)
        {
            return Config.Microphone;
        }

        try
        {
            return _captures[Input.Others].DefaultDeviceId();
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not find the default playback device");
            return null;
        }
    }

    public IReadOnlyList<AudioDevice> Devices(Input input)
    {
        try
        {
            return _captures[input].ListDevices();
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not list the devices of {Input}", input);
            return [];
        }
    }

    // True when the microphone has no device chosen, or its chosen device is no longer listed.
    public bool NeedsDevicePicker => IsMissing(Input.Me);

    public void ChooseMicrophone(string? microphone)
    {
        Config = Config with { Microphone = microphone };
        try
        {
            Config.Save(_home);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "Could not save {ConfigFile}", _home.ConfigFile);
        }

        _logger.LogInformation("Chose microphone {Microphone}", microphone);
        UpdateInputs();
    }

    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _agents.Changed += OnAgentsChanged;
        foreach (var input in Inputs)
        {
            var state = _states[input];
            var capture = _captures[input];
            capture.FrameCaptured += state.FrameHandler;
            capture.Lost += state.LostHandler;
            capture.DevicesChanged += state.DevicesChangedHandler;
            state.Heard = _agents.IsHeard(input);
        }

        UpdateInputs();
    }

    public InputStatus Status(Input input) => _states[input].Status;

    public float Level(Input input)
    {
        var state = _states[input];
        if (state.Status != InputStatus.Capturing || _time.GetElapsedTime(Volatile.Read(ref state.LastFrameAt)) > FrameFreshness)
        {
            return 0;
        }

        return BitConverter.Int32BitsToSingle(Volatile.Read(ref state.LevelBits));
    }

    public void Dispose()
    {
        _disposed = true;
        _agents.Changed -= OnAgentsChanged;
        foreach (var input in Inputs)
        {
            var state = _states[input];
            var capture = _captures[input];
            capture.FrameCaptured -= state.FrameHandler;
            capture.Lost -= state.LostHandler;
            capture.DevicesChanged -= state.DevicesChangedHandler;
            StopCapture(input);
        }
    }

    // Runs on every change to an Agent, and an Agent changes for every History event, so this does nothing unless hearing changed.
    private void OnAgentsChanged()
    {
        foreach (var input in Inputs)
        {
            var state = _states[input];
            var heard = _agents.IsHeard(input);
            if (heard != state.Heard)
            {
                state.Heard = heard;
                Update(input);
            }
        }
    }

    // Posted from DevicesChanged, which can run after Dispose, so nothing may start once disposed.
    private void UpdateInputs()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var input in Inputs)
        {
            Update(input);
        }
    }

    // Brings the capture of one input in line with its device, and with whether an available Agent hears it.
    private void Update(Input input)
    {
        var state = _states[input];
        var deviceId = DeviceId(input);
        if (!state.Heard || deviceId is null)
        {
            StopCapture(input);
            SetStatus(state, state.Heard ? InputStatus.NoDevice : InputStatus.Off);
            return;
        }

        if (state.RunningDeviceId is not null && state.RunningDeviceId != deviceId)
        {
            StopCapture(input);
        }

        var isListed = Devices(input).Any(device => device.Id == deviceId);
        if (state.RunningDeviceId is not null)
        {
            if (isListed)
            {
                SetStatus(state, InputStatus.Capturing);
                return;
            }

            StopCapture(input);
            SetStatus(state, InputStatus.Lost);
            LogLost(input, deviceId);
            return;
        }

        if (!isListed)
        {
            SetStatus(state, InputStatus.Lost);
            return;
        }

        try
        {
            _captures[input].Start(deviceId);
            state.RunningDeviceId = deviceId;
            SetStatus(state, InputStatus.Capturing);
            _logger.LogInformation("{Input} is capturing from {DeviceId}", input, deviceId);
        }
        catch (Exception exception)
        {
            SetStatus(state, InputStatus.Lost);
            _logger.LogWarning(exception, "{Input} could not capture from {DeviceId}", input, deviceId);
        }
    }

    // Posted from Lost. A capture that isn't running ignores it. A Lost input isn't restarted here, because a device that fails at once
    // would loop: the next device change, mute change or device choice retries it.
    private void OnLost(Input input)
    {
        var state = _states[input];
        if (state.RunningDeviceId is not { } deviceId)
        {
            return;
        }

        state.RunningDeviceId = null;
        SetStatus(state, InputStatus.Lost);
        LogLost(input, deviceId);
        CaptureStopped?.Invoke(input);
    }

    // Runs on the capture's thread, so it writes only the level and the frame time, which the UI thread reads through Volatile.
    private void OnFrameCaptured(Input input, AudioFrame frame)
    {
        var state = _states[input];
        var previous = BitConverter.Int32BitsToSingle(Volatile.Read(ref state.LevelBits));
        Volatile.Write(ref state.LevelBits, BitConverter.SingleToInt32Bits(MathF.Max(frame.Level, previous * LevelKept)));

        // The time the frame arrived, not frame.Timestamp: the freshness check asks whether the device is still delivering.
        Volatile.Write(ref state.LastFrameAt, _time.GetTimestamp());
        FrameCaptured?.Invoke(input, frame);
    }

    private void StopCapture(Input input)
    {
        var state = _states[input];
        if (state.RunningDeviceId is null)
        {
            return;
        }

        _captures[input].Stop();
        state.RunningDeviceId = null;
        CaptureStopped?.Invoke(input);
    }

    private static void SetStatus(InputState state, InputStatus status)
    {
        if (state.Status == InputStatus.Capturing && status != InputStatus.Capturing)
        {
            Volatile.Write(ref state.LevelBits, 0);
        }

        state.Status = status;
    }

    private bool IsMissing(Input input)
    {
        var deviceId = DeviceId(input);
        if (input == Input.Others)
        {
            // Others always captures the Windows default playback device, which is always listed while it exists.
            return deviceId is null;
        }

        return deviceId is null || !Devices(input).Any(device => device.Id == deviceId);
    }

    private void LogLost(Input input, string deviceId)
    {
        var kind = input == Input.Me ? "microphone" : "playback device";
        _logger.LogWarning("The {Kind} {DeviceId} was lost", kind, deviceId);
    }

    // The state of one input. The capture thread writes LevelBits and LastFrameAt, so the UI thread reads them through Volatile.
    private sealed class InputState(Action<AudioFrame> frameHandler, Action lostHandler, Action devicesChangedHandler)
    {
        public Action<AudioFrame> FrameHandler { get; } = frameHandler;

        public Action LostHandler { get; } = lostHandler;

        public Action DevicesChangedHandler { get; } = devicesChangedHandler;

        public bool Heard { get; set; }

        public string? RunningDeviceId { get; set; }

        public InputStatus Status { get; set; } = InputStatus.Off;

        // The meter's level as float bits, and the arrival time of the last frame.
        public int LevelBits;

        public long LastFrameAt;
    }
}
