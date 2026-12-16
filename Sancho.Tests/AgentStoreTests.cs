using System.Text.Json;
using Sancho.Storage;

namespace Sancho.Tests;

public class AgentStoreTests
{
    [Fact]
    public void Save_ThenLoad_ReturnsTheSameRecordsInOrder()
    {
        using var temporary = new TemporaryDirectory();
        var store = new AgentStore(new SanchoHome(Path.Combine(temporary.Path, "home")));
        AgentRecord[] records =
        [
            new(Guid.NewGuid(), "Sancho", "claude", "C:/dev/Sancho", "default", MeMuted: false, OthersMuted: true, ConversationId: "conversation-1"),
            new(Guid.NewGuid(), "Notes", "cursor", "C:/dev/Notes", "force", MeMuted: true, OthersMuted: false, ConversationId: null),
        ];

        store.Save(records);

        Assert.Equal(records, store.Load());
    }

    [Fact]
    public void Save_Record_WritesTheSpecFieldNames()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var id = Guid.NewGuid();

        new AgentStore(home).Save(
        [
            new AgentRecord(id, "Sancho", "claude", "C:/dev/Sancho", "default", MeMuted: false, OthersMuted: true, ConversationId: null),
        ]);

        using var document = JsonDocument.Parse(File.ReadAllText(home.AgentsFile));
        var agent = Assert.Single(document.RootElement.EnumerateArray());
        Assert.Equal(
            new[] { "id", "name", "provider", "directory", "permission", "meMuted", "othersMuted", "conversationId" },
            agent.EnumerateObject().Select(property => property.Name));
        Assert.Equal(id.ToString(), agent.GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, agent.GetProperty("conversationId").ValueKind);
    }

    [Fact]
    public void Load_NoFile_ReturnsNoRecords()
    {
        using var temporary = new TemporaryDirectory();
        var store = new AgentStore(new SanchoHome(Path.Combine(temporary.Path, "home")));

        Assert.Empty(store.Load());
    }

    [Fact]
    public void Load_FileHoldsJsonNull_ReturnsNoRecords()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        Directory.CreateDirectory(home.Root);
        File.WriteAllText(home.AgentsFile, "null");

        Assert.Empty(new AgentStore(home).Load());
    }

    [Fact]
    public void Load_MalformedJson_ThrowsJsonException()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        Directory.CreateDirectory(home.Root);
        File.WriteAllText(home.AgentsFile, "[{ \"id\": ");

        Assert.Throws<JsonException>(() => new AgentStore(home).Load());
    }

    [Fact]
    public void Load_RecordMissingItsName_ThrowsJsonException()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        Directory.CreateDirectory(home.Root);
        File.WriteAllText(home.AgentsFile, """
            [{ "id": "3f2a4c1e-8b7d-4e6f-9a0b-1c2d3e4f5a6b", "provider": "claude", "directory": "C:/dev/Sancho", "permission": "default", "meMuted": false, "othersMuted": true, "conversationId": null }]
            """);

        var exception = Assert.Throws<JsonException>(() => new AgentStore(home).Load());
        Assert.Contains("name", exception.Message);
    }
}
