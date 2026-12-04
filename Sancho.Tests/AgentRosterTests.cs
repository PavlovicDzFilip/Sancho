using System.Text.Json;
using Sancho.Console.Config;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The roster file's opt-in boundary and validation rules: absent/empty means
/// one implicit agent, every other failure names the entry or the file, and a
/// directory missing on restore stays a runtime (errored-row) concern.
/// </summary>
public class AgentRosterTests
{
    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sancho-roster-" + Guid.NewGuid());
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string Write(string json)
        {
            var file = System.IO.Path.Combine(Path, "agents.json");
            File.WriteAllText(file, json);
            return file;
        }

        public string WriteEntries(params object[] entries)
            => Write(JsonSerializer.Serialize(new { agents = entries }));

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, true);
        }
    }

    private static object Entry(string directory, string? name = null, string? backend = null,
        string? mode = null, bool? others = null, string? model = null)
        => new
        {
            name,
            directory,
            backend,
            mode,
            others,
            model,
        };

    [Fact]
    public void AbsentFileMeansNoRoster()
    {
        using var temp = new TempDir();
        Assert.Null(AgentRoster.Load(temp.Path, System.IO.Path.Combine(temp.Path, "missing.json")));
    }

    [Fact]
    public void EmptyAgentsArrayMeansNoRoster()
    {
        using var temp = new TempDir();
        Assert.Null(AgentRoster.Load(temp.Path, temp.Write("""{"agents":[]}""")));
    }

    [Fact]
    public void PresentFileWithoutAgentsArrayNamesTheFile()
    {
        using var temp = new TempDir();
        var path = temp.Write("{}");

        var error = Assert.Throws<RosterException>(() => AgentRoster.Load(temp.Path, path));
        Assert.Contains(path, error.Message);
        Assert.Contains("agents", error.Message);
    }

    [Fact]
    public void EntryResolvesRelativeDirectoryAndDefaults()
    {
        using var temp = new TempDir();
        var path = temp.WriteEntries(Entry("project"));

        var result = AgentRoster.Load(temp.Path, path)!;

        var entry = Assert.Single(result.Entries);
        Assert.Equal("project", entry.Name);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(temp.Path, "project"))),
            entry.Directory);
        Assert.False(entry.Notes);
        Assert.Null(entry.Backend);
        Assert.False(entry.Others);
        Assert.Null(entry.Model);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void ExplicitNamesWinAndDefaultedCollisionGetsSuffix()
    {
        using var temp = new TempDir();
        var path = temp.WriteEntries(
            Entry(Path.Combine("a", "api")),
            Entry(Path.Combine("b", "api"), name: "api", backend: "dummy"));

        var entries = AgentRoster.Load(temp.Path, path)!.Entries;

        Assert.Equal("api#2", entries[0].Name);
        Assert.Equal("api", entries[1].Name);
    }

    [Fact]
    public void TwoDefaultLeavesGetSuffixInRosterOrder()
    {
        using var temp = new TempDir();
        var path = temp.WriteEntries(
            Entry(Path.Combine("a", "api")),
            Entry(Path.Combine("b", "api")));

        var entries = AgentRoster.Load(temp.Path, path)!.Entries;

        Assert.Equal(new[] { "api", "api#2" }, entries.Select(entry => entry.Name));
    }

    [Fact]
    public void DuplicateExplicitNamesAreAnError()
    {
        using var temp = new TempDir();
        var path = temp.WriteEntries(
            Entry("one", name: "same", backend: "dummy"),
            Entry("two", name: "same", backend: "dummy"));

        var error = Assert.Throws<RosterException>(() => AgentRoster.Load(temp.Path, path));
        Assert.Contains("same", error.Message);
    }

    [Fact]
    public void DuplicateResolvedDirectoryIsAnError()
    {
        using var temp = new TempDir();
        var path = temp.WriteEntries(
            Entry("same", name: "one", backend: "dummy"),
            Entry(Path.Combine(".", "same"), name: "two", backend: "dummy"));

        var error = Assert.Throws<RosterException>(() => AgentRoster.Load(temp.Path, path));
        Assert.Contains("Duplicate agent directory", error.Message);
    }

    [Theory]
    [InlineData("backend", "not-a-backend")]
    [InlineData("mode", "dictate")]
    [InlineData("model", "huge")]
    public void UnknownBackendModeOrModelNamesTheEntry(string field, string value)
    {
        using var temp = new TempDir();
        var entry = field switch
        {
            "backend" => Entry("one", name: "api", backend: value),
            "mode" => Entry("one", name: "api", mode: value),
            _ => Entry("one", name: "api", model: value),
        };
        var path = temp.WriteEntries(entry);

        var error = Assert.Throws<RosterException>(() => AgentRoster.Load(temp.Path, path));
        Assert.Contains("api", error.Message);
        Assert.Contains(value, error.Message);
    }

    [Fact]
    public void MissingDirectoryFieldNamesTheEntry()
    {
        using var temp = new TempDir();
        var path = temp.Write("""{"agents":[{"name":"api"}]}""");

        var error = Assert.Throws<RosterException>(() => AgentRoster.Load(temp.Path, path));
        Assert.Contains("api", error.Message);
        Assert.Contains("directory", error.Message);
    }

    [Fact]
    public void MalformedJsonNamesTheFileAndPosition()
    {
        using var temp = new TempDir();
        var path = temp.Write("{ not json");

        var error = Assert.Throws<RosterException>(() => AgentRoster.Load(temp.Path, path));
        Assert.Contains(path, error.Message);
        Assert.Contains("line", error.Message);
    }

    [Fact]
    public void NotesWithBackendWarnsOnceAndIgnoresIt()
    {
        using var temp = new TempDir();
        var path = temp.WriteEntries(Entry("notes", name: "notes", mode: "notes", backend: "claude"));

        var result = AgentRoster.Load(temp.Path, path)!;

        var warning = Assert.Single(result.Warnings);
        Assert.Contains("notes", warning);
        Assert.Contains("claude", warning);
        Assert.True(result.Entries[0].Notes);
    }

    [Fact]
    public void ModelMismatchWarnsOncePerDifferingEntry()
    {
        var entries = new[]
        {
            new AgentRosterEntry("one", "/one", "dummy", false, false, "small"),
            new AgentRosterEntry("two", "/two", "dummy", false, false, "medium"),
            new AgentRosterEntry("three", "/three", "dummy", false, false, null),
        };

        var warnings = AgentRoster.ModelWarnings(entries, "small");

        var warning = Assert.Single(warnings);
        Assert.Contains("two", warning);
        Assert.Contains("medium", warning);
    }

    [Fact]
    public void MissingDirectoryOnRestoreIsAccepted()
    {
        using var temp = new TempDir();
        var missing = Path.Combine(temp.Path, "will-not-exist-" + Guid.NewGuid());
        var path = temp.WriteEntries(Entry(missing, name: "api", backend: "dummy"));

        var result = AgentRoster.Load(temp.Path, path)!;

        Assert.False(Directory.Exists(missing));
        Assert.Single(result.Entries);
    }

    [Fact]
    public void OthersAndModelAreCarried()
    {
        using var temp = new TempDir();
        var path = temp.WriteEntries(Entry("one", name: "api", backend: "dummy", others: true, model: "base"));

        var entry = Assert.Single(AgentRoster.Load(temp.Path, path)!.Entries);

        Assert.True(entry.Others);
        Assert.Equal("base", entry.Model);
    }
}
