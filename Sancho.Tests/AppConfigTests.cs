using System.Text.Json;
using Sancho.Storage;

namespace Sancho.Tests;

public class AppConfigTests
{
    [Fact]
    public void Load_MissingFile_GivesEmpty()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));

        Assert.Equal(AppConfig.Empty, AppConfig.Load(home));
    }

    [Fact]
    public void Save_ThenLoad_RoundTrips()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var config = new AppConfig("mic-1", "small.en");

        config.Save(home);

        Assert.Equal(config, AppConfig.Load(home));
    }

    [Fact]
    public void Load_OldFormat_ChoosesNoDevices()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        Directory.CreateDirectory(home.Root);
        File.WriteAllText(home.ConfigFile, """{"agent":"claude","model":null,"microphonePriority":["windows:..."]}""");

        var config = AppConfig.Load(home);

        Assert.Null(config.Microphone);
        Assert.Null(config.SpeechModel);
        Assert.Equal(AppConfig.Empty, config);
    }

    [Fact]
    public void Load_ConfigWithPlayback_IgnoresIt()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        Directory.CreateDirectory(home.Root);
        File.WriteAllText(home.ConfigFile, """{"microphone":"mic-1","playback":"speakers-1","speechModel":"small.en"}""");

        var config = AppConfig.Load(home);

        Assert.Equal(new AppConfig("mic-1", "small.en"), config);
    }

    [Fact]
    public void Load_NullJson_GivesEmpty()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        Directory.CreateDirectory(home.Root);
        File.WriteAllText(home.ConfigFile, "null");

        Assert.Equal(AppConfig.Empty, AppConfig.Load(home));
    }

    [Fact]
    public void Load_MalformedJson_ThrowsJsonException()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        Directory.CreateDirectory(home.Root);
        File.WriteAllText(home.ConfigFile, "{ \"microphone\": ");

        Assert.Throws<JsonException>(() => AppConfig.Load(home));
    }

    [Fact]
    public void Save_LeavesNoTemporaryFile()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));

        new AppConfig("mic-1", null).Save(home);

        Assert.True(File.Exists(home.ConfigFile));
        Assert.False(File.Exists(home.ConfigFile + ".tmp"));
    }
}
