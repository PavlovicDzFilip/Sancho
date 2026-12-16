using System.Text.Json;

namespace Sancho.Storage;

internal sealed class AgentStore(SanchoHome home)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public IReadOnlyList<AgentRecord> Load()
    {
        if (!File.Exists(home.AgentsFile))
        {
            return [];
        }

        var json = File.ReadAllText(home.AgentsFile);
        return JsonSerializer.Deserialize<List<AgentRecord>>(json, Options) ?? [];
    }

    public void Save(IReadOnlyList<AgentRecord> agents)
    {
        Directory.CreateDirectory(home.Root);

        // Written beside the file and then moved over it, so a crash mid-write can't leave a half-written agents.json.
        var temporary = home.AgentsFile + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(agents, Options));
        File.Move(temporary, home.AgentsFile, overwrite: true);
    }
}
