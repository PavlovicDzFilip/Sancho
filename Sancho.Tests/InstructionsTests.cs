using Sancho.Storage;

namespace Sancho.Tests;

public class InstructionsTests
{
    [Fact]
    public void Read_NoFile_WritesTheDefaultAndReturnsIt()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));

        var read = new Instructions(home).Read();

        Assert.True(File.Exists(home.InstructionsFile));
        Assert.Equal(Instructions.Default + "\n", read);
        Assert.Equal(File.ReadAllText(home.InstructionsFile), read);
    }

    [Fact]
    public void Read_EditedFile_ReturnsTheEdit()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var instructions = new Instructions(home);
        instructions.Read();
        File.WriteAllText(home.InstructionsFile, "Answer in one word.");

        Assert.Equal("Answer in one word.", instructions.Read());
    }

    [Fact]
    public void WriteDefaultIfMissing_FileExists_LeavesItAlone()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        Directory.CreateDirectory(home.Root);
        File.WriteAllText(home.InstructionsFile, "Answer in one word.");

        new Instructions(home).WriteDefaultIfMissing();

        Assert.Equal("Answer in one word.", File.ReadAllText(home.InstructionsFile));
    }
}
