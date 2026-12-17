namespace Sancho.Storage;

internal sealed class SanchoHome(string root)
{
    public static SanchoHome ForCurrentUser() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sancho"));

    public string Root => root;

    public string ConfigFile => Path.Combine(root, "config.json");

    public string AgentsFile => Path.Combine(root, "agents.json");

    public string InstructionsFile => Path.Combine(root, ".sancho.md");

    public string HistoryPath(Guid agentId) => Path.Combine(root, "history", $"{agentId}.jsonl");

    public string LogFile => Path.Combine(root, "logs", "sancho.log");

    public string SpeechModelsDirectory => Path.Combine(root, "speech-models");

    public string OldModelsDirectory => Path.Combine(root, "models");
}
