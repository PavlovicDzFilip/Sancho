using Sancho.Console;
using Sancho.Console.Cli;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The help sidebar lists only what this run can do: the working controls when
/// keys are available, and only the flags Sancho was actually started with.
/// </summary>
public class WorkspaceHelpTests
{
    [Fact]
    public void HelpListsInterruptQuitMuteAndBothScrollPairsWhenKeysAreAvailable()
    {
        var text = string.Join('\n', WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true));

        Assert.Contains("Ctrl+C", text);
        Assert.Contains("interrupt", text);
        Assert.Contains("quit", text);
        Assert.Contains("F2", text);
        Assert.Contains("mute", text);
        Assert.Contains("chat", text);
        Assert.Contains("queue", text);
        Assert.Contains("Shift", text);
        Assert.Contains("PgUp", text);
    }

    [Fact]
    public void MeetingHelpListsF3()
    {
        var text = string.Join('\n', WorkspaceHelp.Compose(
            CliArgs.Parse(["--meeting"]), keyboardAvailable: true));

        Assert.Contains("F2: mute mic", text);
        Assert.Contains("F3: mute Others", text);
    }

    [Fact]
    public void NonMeetingHelpOmitsF3()
    {
        var text = string.Join('\n', WorkspaceHelp.Compose(
            CliArgs.Parse([]), keyboardAvailable: true));

        Assert.DoesNotContain("F3", text);
        Assert.DoesNotContain("Others", text);
    }

    [Fact]
    public void RedirectedMeetingHelpOmitsF3()
    {
        // A redirected run lists no controls at all, so it lists no F3 line.
        var text = string.Join('\n', WorkspaceHelp.Compose(
            CliArgs.Parse(["--meeting"]), keyboardAvailable: false));

        Assert.DoesNotContain("F3", text);
    }

    [Fact]
    public void HelpListsTypedControlsWhenKeysAreAvailable()
    {
        var text = string.Join('\n', WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true));

        Assert.Contains("Type: message", text);
        Assert.Contains("Enter: send", text);
        Assert.Contains("Esc: clear", text);
    }

    [Fact]
    public void HelpOffersNoInteractiveControlsWhenStdinIsRedirected()
    {
        var help = WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: false);
        var text = string.Join('\n', help);

        Assert.NotEmpty(help);
        Assert.DoesNotContain("Ctrl+C", text);
        Assert.DoesNotContain("F2", text);
        Assert.DoesNotContain("Arrows", text);
    }

    [Fact]
    public void HelpOmitsTypedControlsWhenStdinIsRedirected()
    {
        var text = string.Join('\n', WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: false));

        Assert.DoesNotContain("Type: message", text);
        Assert.DoesNotContain("Enter: send", text);
        Assert.DoesNotContain("Esc: clear", text);
    }

    [Fact]
    public void HelpListsTheTypedPrefixesWhenKeysAreAvailable()
    {
        var text = string.Join('\n', WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true));

        Assert.Contains("!cmd: run locally", text);
        Assert.Contains("/cmd: agent command", text);
    }

    [Fact]
    public void HelpOmitsTheTypedPrefixesWhenStdinIsRedirected()
    {
        var text = string.Join('\n', WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: false));

        Assert.DoesNotContain("!cmd", text);
        Assert.DoesNotContain("/cmd", text);
    }

    [Fact]
    public void HelpListsOnlyPassedFlags()
    {
        var text = string.Join('\n', WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true));

        Assert.DoesNotContain("--agent", text);
        Assert.DoesNotContain("--model", text);
    }

    [Fact]
    public void HelpListsFlagsInEffect()
    {
        var args = new CliArgs(
            Continue: true, Agent: "claude", Model: "small", Command: null, CommandArgs: [],
            ShowHelp: false, ShowVersion: false, Log: false, Notes: true, Meeting: true)
        {
            DirectoryPath = "./project",
            AgentArguments = ["--dangerously-skip-permissions"],
        };

        var text = string.Join('\n', WorkspaceHelp.Compose(args, keyboardAvailable: true));

        Assert.Contains("--notes", text);
        Assert.Contains("--meeting", text);
        Assert.Contains("--continue", text);
        Assert.Contains("--agent claude", text);
        Assert.Contains("--model small", text);
        Assert.Contains("--dir ./project", text);
        Assert.Contains("-- ...", text);
    }
}
