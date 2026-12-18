using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Sancho.Agents;
using Sancho.Audio;
using Sancho.Shell;
using Sancho.Storage;

namespace Sancho.Tests;

public class AudioInputsTests
{
    private static readonly AppConfig SavedDevices = new(FakeAudioCapture.MicrophoneId, null);

    [Fact]
    public void Start_NewAgentHearsMe_RunsMeOnTheSavedMicrophoneAndNotOthers()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);

        using var audio = rig.Start(SavedDevices);

        Assert.Equal(FakeAudioCapture.MicrophoneId, rig.Me.RunningDeviceId);
        Assert.Null(rig.Others.RunningDeviceId);
        Assert.Equal(InputStatus.Capturing, audio.Status(Input.Me));
        Assert.Equal(InputStatus.Off, audio.Status(Input.Others));
    }

    [Fact]
    public void ToggleMuted_MeAndOthers_StartAndStopTheirCaptures()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        var agent = rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(SavedDevices);

        rig.Agents.ToggleMuted(agent, Input.Me);
        Assert.Null(rig.Me.RunningDeviceId);
        Assert.Equal(InputStatus.Off, audio.Status(Input.Me));

        rig.Agents.ToggleMuted(agent, Input.Me);
        Assert.Equal(FakeAudioCapture.MicrophoneId, rig.Me.RunningDeviceId);

        rig.Agents.ToggleMuted(agent, Input.Others);
        Assert.True(agent.InMeetingMode);
        Assert.Equal(FakeAudioCapture.PlaybackId, rig.Others.RunningDeviceId);
        Assert.Equal(InputStatus.Capturing, audio.Status(Input.Others));

        rig.Agents.ToggleMuted(agent, Input.Others);
        Assert.False(agent.InMeetingMode);
        Assert.Null(rig.Others.RunningDeviceId);
        Assert.Equal(InputStatus.Off, audio.Status(Input.Others));
    }

    [Fact]
    public void ToggleMuted_TwoAgentsHearingMe_MeRunsUntilBothMuteIt()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        var first = rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("one"), rig.Provider.PermissionOptions[0]);
        var second = rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("two"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(SavedDevices);

        rig.Agents.ToggleMuted(first, Input.Me);
        Assert.Equal(FakeAudioCapture.MicrophoneId, rig.Me.RunningDeviceId);

        rig.Agents.ToggleMuted(second, Input.Me);
        Assert.Null(rig.Me.RunningDeviceId);
        Assert.Equal(InputStatus.Off, audio.Status(Input.Me));
    }

    [Fact]
    public void Start_UnavailableAgentHearsMe_DoesNotRunMe()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        new AgentStore(rig.Home).Save(
        [
            new AgentRecord(Guid.NewGuid(), "Gone", "fake", Path.Combine(temporary.Path, "missing"), "default", MeMuted: false, OthersMuted: true, ConversationId: null),
        ]);
        rig.Agents.Load();

        using var audio = rig.Start(SavedDevices);

        Assert.True(Assert.Single(rig.Agents.Agents).IsUnavailable);
        Assert.Null(rig.Me.RunningDeviceId);
        Assert.Equal(InputStatus.Off, audio.Status(Input.Me));
    }

    [Fact]
    public void Delete_OnlyAgentHearingMe_StopsMe()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        var agent = rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(SavedDevices);
        Assert.Equal(FakeAudioCapture.MicrophoneId, rig.Me.RunningDeviceId);

        rig.Agents.Delete(agent);

        Assert.Null(rig.Me.RunningDeviceId);
        Assert.Equal(InputStatus.Off, audio.Status(Input.Me));
    }

    [Fact]
    public void Start_NoMicrophoneSaved_IsNoDeviceAndRunsNothing()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);

        using var audio = rig.Start(new AppConfig(null, null));

        Assert.Equal(InputStatus.NoDevice, audio.Status(Input.Me));
        Assert.Equal(0, rig.Me.StartCount);
        Assert.Null(rig.Me.RunningDeviceId);
    }

    [Fact]
    public void Start_NoAgentHearsMe_IsOffEvenWithoutAMicrophone()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        var agent = rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        rig.Agents.ToggleMuted(agent, Input.Me);

        using var audio = rig.Start(new AppConfig(null, null));

        Assert.Equal(InputStatus.Off, audio.Status(Input.Me));
        Assert.Equal(0, rig.Me.StartCount);
    }

    [Fact]
    public void Unplug_RunningMicrophone_IsLostUntilItIsPluggedInAgain()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(SavedDevices);

        rig.Me.Unplug(FakeAudioCapture.MicrophoneId);

        Assert.Equal(InputStatus.Lost, audio.Status(Input.Me));
        Assert.Null(rig.Me.RunningDeviceId);

        rig.Me.PlugIn(new AudioDevice(FakeAudioCapture.MicrophoneId, "Microphone"));

        Assert.Equal(InputStatus.Capturing, audio.Status(Input.Me));
        Assert.Equal(FakeAudioCapture.MicrophoneId, rig.Me.RunningDeviceId);
        Assert.Equal(2, rig.Me.StartCount);
    }

    [Fact]
    public void DevicesChanged_RunningMicrophoneGoneWithoutLost_StopsItAndIsLost()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(SavedDevices);
        Assert.Equal(FakeAudioCapture.MicrophoneId, rig.Me.RunningDeviceId);

        rig.Me.Devices.Clear();
        rig.Me.PlugIn(new AudioDevice("mic-2", "Other microphone"));

        Assert.Null(rig.Me.RunningDeviceId);
        Assert.Equal(InputStatus.Lost, audio.Status(Input.Me));
    }

    [Fact]
    public void Start_CaptureFailsToStart_IsLost()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        rig.Me.FailToStart = true;

        using var audio = rig.Start(SavedDevices);

        Assert.Equal(InputStatus.Lost, audio.Status(Input.Me));
        Assert.Null(rig.Me.RunningDeviceId);
    }

    [Fact]
    public void Level_EmittedFrame_IsItsLevelUntilASecondPasses()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(SavedDevices);

        rig.Me.Emit(rig.Frame(0.5f));

        Assert.Equal(0.5f, audio.Level(Input.Me));
        Assert.Equal(0f, audio.Level(Input.Others));

        rig.Time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(0f, audio.Level(Input.Me));
    }

    [Fact]
    public void Level_QuieterFrameAfterALoudOne_KeepsFourFifthsOfTheLoudLevel()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(SavedDevices);

        rig.Me.Emit(rig.Frame(0.5f));
        rig.Me.Emit(rig.Frame(0.1f));

        Assert.InRange(audio.Level(Input.Me), 0.399f, 0.401f);
    }

    [Fact]
    public void FrameCaptured_RelaysEachFrameWithItsInput()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(SavedDevices);
        var relayed = new List<(Input Input, AudioFrame Frame)>();
        audio.FrameCaptured += (input, frame) => relayed.Add((input, frame));
        var frame = rig.Frame(0.2f);

        rig.Me.Emit(frame);

        var (input, received) = Assert.Single(relayed);
        Assert.Equal(Input.Me, input);
        Assert.Same(frame, received);
    }

    [Fact]
    public void NeedsDevicePicker_NoConfigSaved_IsTrue()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);

        using var audio = rig.Load(null);

        Assert.True(audio.NeedsDevicePicker);
    }

    [Fact]
    public void NeedsDevicePicker_MicrophoneSavedAndListed_IsFalse()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);

        using var audio = rig.Load(SavedDevices);

        Assert.False(audio.NeedsDevicePicker);
    }

    [Fact]
    public void NeedsDevicePicker_SavedMicrophoneMissing_IsTrue()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);

        using var audio = rig.Load(new AppConfig("mic-gone", null));

        Assert.True(audio.NeedsDevicePicker);
    }

    [Fact]
    public void NeedsDevicePicker_OldFormatConfigJson_IsTrue()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        Directory.CreateDirectory(rig.Home.Root);
        File.WriteAllText(rig.Home.ConfigFile, """{"agent":"claude","model":null,"microphonePriority":["windows:..."]}""");

        using var audio = rig.Load(null);

        Assert.True(audio.NeedsDevicePicker);
    }

    [Fact]
    public void ChooseMicrophone_SavesItKeepsSpeechModelAndMovesARunningCapture()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(new AppConfig(FakeAudioCapture.MicrophoneId, "small.en"));
        rig.Me.PlugIn(new AudioDevice("mic-2", "Second microphone"));

        audio.ChooseMicrophone("mic-2");

        var saved = AppConfig.Load(rig.Home);
        Assert.Equal("mic-2", saved.Microphone);
        Assert.Equal("small.en", saved.SpeechModel);
        Assert.Equal("mic-2", rig.Me.RunningDeviceId);
        Assert.Equal(InputStatus.Capturing, audio.Status(Input.Me));
    }

    [Fact]
    public void Others_MeetingMode_UsesTheDefaultPlaybackDevice()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        var agent = rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(SavedDevices);

        rig.Agents.ToggleMuted(agent, Input.Others);

        Assert.True(agent.InMeetingMode);
        Assert.Equal(FakeAudioCapture.PlaybackId, rig.Others.RunningDeviceId);
        Assert.Equal(InputStatus.Capturing, audio.Status(Input.Others));
    }

    [Fact]
    public void Others_DefaultPlaybackDeviceChanges_CaptureFollowsIt()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        var agent = rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        rig.Others.PlugIn(new AudioDevice("speakers-2", "Headphones"));
        using var audio = rig.Start(SavedDevices);
        rig.Agents.ToggleMuted(agent, Input.Others);
        Assert.Equal(FakeAudioCapture.PlaybackId, rig.Others.RunningDeviceId);

        rig.Others.ChangeDefault("speakers-2");

        Assert.Equal("speakers-2", rig.Others.RunningDeviceId);
        Assert.Equal(InputStatus.Capturing, audio.Status(Input.Others));
        Assert.Equal(2, rig.Others.StartCount);
    }

    [Fact]
    public void Others_NoDefaultPlaybackDevice_IsNoDevice()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        var agent = rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        rig.Others.DefaultDevice = null;
        using var audio = rig.Start(SavedDevices);

        rig.Agents.ToggleMuted(agent, Input.Others);

        Assert.Equal(InputStatus.NoDevice, audio.Status(Input.Others));
        Assert.Equal(0, rig.Others.StartCount);
    }

    [Fact]
    public void Start_CalledTwice_StartsEachCaptureOnce()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(SavedDevices);

        audio.Start();

        Assert.Equal(1, rig.Me.StartCount);
    }

    [Fact]
    public void Dispose_StopsRunningCapturesAndStopsListeningToAgents()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        var agent = rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(SavedDevices);

        audio.Dispose();
        Assert.Null(rig.Me.RunningDeviceId);

        rig.Agents.ToggleMuted(agent, Input.Me);
        rig.Agents.ToggleMuted(agent, Input.Me);

        Assert.Null(rig.Me.RunningDeviceId);
        Assert.Equal(1, rig.Me.StartCount);
    }

    [Fact]
    public void ToggleMuted_StoppingAnInput_RaisesCaptureStoppedOnlyForThatInput()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        var agent = rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(SavedDevices);
        var stopped = new List<Input>();
        audio.CaptureStopped += stopped.Add;

        rig.Agents.ToggleMuted(agent, Input.Me);
        rig.Agents.ToggleMuted(agent, Input.Me);
        rig.Agents.ToggleMuted(agent, Input.Me);
        rig.Agents.ToggleMuted(agent, Input.Others);
        rig.Agents.ToggleMuted(agent, Input.Others);

        Assert.Equal(new[] { Input.Me, Input.Me, Input.Others }, stopped);
    }

    [Fact]
    public void Dispose_StopsRunningCaptures_RaisesCaptureStoppedForThemOnly()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        var audio = rig.Start(SavedDevices);
        var stopped = new List<Input>();
        audio.CaptureStopped += stopped.Add;

        audio.Dispose();

        Assert.Equal(new[] { Input.Me }, stopped);
    }

    [Fact]
    public void Unplug_RunningMicrophone_RaisesCaptureStopped()
    {
        using var temporary = new TemporaryDirectory();
        var rig = new Rig(temporary);
        rig.Agents.Create(rig.Provider, temporary.CreateSubdirectory("Sancho"), rig.Provider.PermissionOptions[0]);
        using var audio = rig.Start(SavedDevices);
        var stopped = new List<Input>();
        audio.CaptureStopped += stopped.Add;

        rig.Me.Unplug(FakeAudioCapture.MicrophoneId);

        Assert.Equal(new[] { Input.Me }, stopped);
    }

    // The clock, the Agents and the two fake captures that a test shares with the AudioInputs it creates.
    private sealed class Rig
    {
        public Rig(TemporaryDirectory temporary)
        {
            Home = new SanchoHome(Path.Combine(temporary.Path, "home"));
            Time = new FakeTimeProvider();
            Provider = new FakeProvider();
            Me = new FakeAudioCapture(Input.Me, new AudioDevice(FakeAudioCapture.MicrophoneId, "Microphone"));
            Others = new FakeAudioCapture(Input.Others, new AudioDevice(FakeAudioCapture.PlaybackId, "Speakers"));
            Agents = new AgentList(
                new AgentStore(Home), Home, [Provider], new ShellCommandRunner(NullLogger<ShellCommandRunner>.Instance),
                new InlineMainThread(), Time, NullLogger<AgentList>.Instance);
        }

        public SanchoHome Home { get; }

        public FakeTimeProvider Time { get; }

        public FakeProvider Provider { get; }

        public FakeAudioCapture Me { get; }

        public FakeAudioCapture Others { get; }

        public AgentList Agents { get; }

        // Saves config.json when a config is given, then returns an AudioInputs that has loaded it.
        public AudioInputs Load(AppConfig? config)
        {
            config?.Save(Home);
            var audio = new AudioInputs([Me, Others], Home, Agents, new InlineMainThread(), Time, NullLogger<AudioInputs>.Instance);
            audio.Load();
            return audio;
        }

        public AudioInputs Start(AppConfig config)
        {
            var audio = Load(config);
            audio.Start();
            return audio;
        }

        public AudioFrame Frame(float level) => new(Time.GetTimestamp(), new float[AudioFrame.Length], level);
    }
}
