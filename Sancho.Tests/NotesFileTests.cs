using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

public class NotesFileTests
{
    [Fact]
    public void TypedTextIsExactlyOneLine()
    {
        var path = Path.Combine(Path.GetTempPath(), "sancho-notes-" + Guid.NewGuid() + ".md");
        try
        {
            using (var notes = new NotesFile(path))
                notes.Append("typed message");

            Assert.Equal(new[] { "typed message" }, File.ReadAllLines(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
