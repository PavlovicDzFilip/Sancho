using System.Text.Json;

namespace Sancho.Storage;

// The contents of config.json: the devices Me and Others capture from, and the speech model.
internal sealed record AppConfig(string? Microphone, string? Playback, string? SpeechModel)
{
    // Unlike AgentStore's options, this doesn't require every constructor parameter, so a config.json missing one loads it as null.
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static AppConfig Empty { get; } = new(null, null, null);

    public static AppConfig Load(SanchoHome home)
    {
        if (!File.Exists(home.ConfigFile))
        {
            return Empty;
        }

        var json = File.ReadAllText(home.ConfigFile);
        return JsonSerializer.Deserialize<AppConfig>(json, Options) ?? Empty;
    }

    public void Save(SanchoHome home)
    {
        Directory.CreateDirectory(home.Root);

        // Written beside the file and then moved over it, so a crash mid-write can't leave a half-written config.json.
        var temporary = home.ConfigFile + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Options));
        File.Move(temporary, home.ConfigFile, overwrite: true);
    }
}
