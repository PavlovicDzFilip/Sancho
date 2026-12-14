using System.Diagnostics;

namespace Sancho.Console.Agents;

public sealed record AgentLaunchOptions
{
    public string WorkingDirectory { get; init; } = Directory.GetCurrentDirectory();
    public string? Instructions { get; init; }
    public string? Executable { get; init; }

    public IReadOnlyList<string> PrefixArguments { get; init; } = Array.Empty<string>();
    public string? PermissionMode { get; init; }
    public IReadOnlyList<string> AdditionalAgentArguments { get; init; } = Array.Empty<string>();


    public void AppendAgentArguments(ProcessStartInfo info, IEnumerable<string>? permissionArguments = null)
    {
        if (permissionArguments is not null)
            foreach (var argument in permissionArguments)
                info.ArgumentList.Add(argument);
        foreach (var argument in AdditionalAgentArguments)
            info.ArgumentList.Add(argument);
    }


    public string ReadInstructions()
    {
        if (Instructions is not null)
            return Instructions.Trim();
        var path = Path.Combine(WorkingDirectory, ".sancho.md");
        return File.Exists(path) ? File.ReadAllText(path).Trim() : string.Empty;
    }


    public ProcessStartInfo CreateStartInfo(string defaultExecutable, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo
        {
            FileName = Executable ?? defaultExecutable,
            WorkingDirectory = Path.GetFullPath(WorkingDirectory),
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in PrefixArguments.Concat(arguments))
            info.ArgumentList.Add(argument);
        return info;
    }
}

internal static class AgentPermissionModes
{
    private static readonly AgentPermission[] DefaultOnly = [new("default", "Default")];

    private static readonly Dictionary<string, AgentPermission[]> Choices =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["claude"] =
            [
                .. DefaultOnly,
                new AgentPermission("accept-edits", "Accept edits"),
                new AgentPermission("plan", "Plan only"),
                new AgentPermission("bypass-permissions", "Bypass permission checks")
            ],
            ["codex"] =
            [
                .. DefaultOnly,
                new AgentPermission("read-only", "Read only"),
                new AgentPermission("workspace-write", "Workspace write"),
                new AgentPermission("full-access", "Full access (no sandbox or approvals)")
            ],
            ["cursor"] = DefaultOnly,
            ["hermes"] = [.. DefaultOnly, new AgentPermission("skip-approvals", "Skip approval prompts")],
            ["dummy"] = DefaultOnly
        };

    internal static IReadOnlyList<AgentPermission> ForBackend(string backend)
        => Choices.TryGetValue(backend, out var choices) ? choices : Array.Empty<AgentPermission>();

    internal static bool IsSupported(string? backend, string? mode)
        => mode is null or "default" || backend is not null
            && ForBackend(backend).Any(choice => string.Equals(choice.Value, mode, StringComparison.Ordinal));
}