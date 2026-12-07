using Sancho.Console;
using Xunit;

namespace Sancho.Tests;

public sealed class SessionRenameDialogTests
{
    [Fact]
    public void StartsWithCurrentNameAndEditsAtTheEnd()
    {
        var dialog = new SessionRenameDialog("current");

        Assert.Equal("current", dialog.Buffer);
        dialog.RemoveLastCharacter();
        dialog.Insert('!');

        Assert.Equal("curren!", dialog.Buffer);
    }

    [Fact]
    public void RejectsWhitespaceAndCaseInsensitiveDuplicatesThenAllowsRetry()
    {
        var dialog = new SessionRenameDialog("current");
        ClearBuffer(dialog);
        dialog.Insert(' ');

        Assert.False(dialog.TryValidate(["other"], out _));
        Assert.Contains("cannot be empty", dialog.Error);

        dialog.Insert('N');
        dialog.Insert('e');
        dialog.Insert('w');
        Assert.False(dialog.TryValidate(["new"], out _));
        Assert.Contains("already exists", dialog.Error);

        ClearBuffer(dialog);
        foreach (var character in " NewN ")
            dialog.Insert(character);
        Assert.True(dialog.TryValidate(["another"], out var accepted));
        Assert.Equal("NewN", accepted);
        Assert.Null(dialog.Error);
    }

    [Fact]
    public void TrimsAcceptedNameAndAllowsCurrentNameWhenCallerExcludesIt()
    {
        var dialog = new SessionRenameDialog("Current");
        Assert.True(dialog.TryValidate([], out var accepted));
        Assert.Equal("Current", accepted);

        ClearBuffer(dialog);
        foreach (var character in "  New Name  ")
            dialog.Insert(character);
        Assert.True(dialog.TryValidate(["Other"], out accepted));
        Assert.Equal("New Name", accepted);
    }

    private static void ClearBuffer(SessionRenameDialog dialog)
    {
        while (dialog.Buffer.Length > 0)
            dialog.RemoveLastCharacter();
    }
}
