using System.Diagnostics;

namespace Sancho.Console.Agents;

/// <summary>Shared launch context. Adapters translate instructions and permissions into native CLI options.</summary>
public sealed record AgentLaunchOptions
{
    public string WorkingDirectory { get; init; } = Directory.GetCurrentDirectory();
    public string? Instructions { get; init; }
    public string? Executable { get; init; }
    /// <summary>Arguments inherited from the command line for every agent.</summary>
    public IReadOnlyList<string> PrefixArguments { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> AgentArguments { get; init; } = Array.Empty<string>();
    public string? PermissionMode { get; init; }
    public IReadOnlyList<string> AdditionalAgentArguments { get; init; } = Array.Empty<string>();

    /// <summary>Append global arguments, backend-native permission arguments, and per-agent arguments in order.</summary>
    public void AppendAgentArguments(ProcessStartInfo info, IEnumerable<string>? permissionArguments = null)
    {
        foreach (var argument in AgentArguments)
            info.ArgumentList.Add(argument);
        if (permissionArguments is not null)
            foreach (var argument in permissionArguments)
                info.ArgumentList.Add(argument);
        foreach (var argument in AdditionalAgentArguments)
            info.ArgumentList.Add(argument);
    }

    /// <summary>Resolve instructions once, in the target directory, without changing the process-wide directory.</summary>
    public string ReadInstructions()
    {
        if (Instructions is not null)
            return Instructions.Trim();
        var path = Path.Combine(WorkingDirectory, ".sancho.md");
        return File.Exists(path) ? File.ReadAllText(path).Trim() : string.Empty;
    }

    /// <summary>Build a shell-free launch, preserving every argument verbatim. Prefix arguments support a test host.</summary>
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

internal sealed record AgentPermissionChoice(string Value, string Label);

internal static class AgentPermissionModes
{
    private static readonly AgentPermissionChoice[] DefaultOnly = [new("default", "Default")];
    private static readonly IReadOnlyDictionary<string, AgentPermissionChoice[]> Choices =
        new Dictionary<string, AgentPermissionChoice[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["claude"] =
            [
                .. DefaultOnly,
                new("accept-edits", "Accept edits"),
                new("plan", "Plan only"),
                new("bypass-permissions", "Bypass permission checks"),
            ],
            ["codex"] =
            [
                .. DefaultOnly,
                new("read-only", "Read only"),
                new("workspace-write", "Workspace write"),
                new("full-access", "Full access (no sandbox or approvals)"),
            ],
            ["cursor"] = DefaultOnly,
            ["hermes"] = [.. DefaultOnly, new("skip-approvals", "Skip approval prompts")],
            ["dummy"] = DefaultOnly,
        };

    internal static IReadOnlyList<AgentPermissionChoice> ForBackend(string backend)
        => Choices.TryGetValue(backend, out var choices) ? choices : Array.Empty<AgentPermissionChoice>();

    internal static bool IsSupported(string? backend, string? mode)
        => mode is null or "default" || backend is not null
            && ForBackend(backend).Any(choice => string.Equals(choice.Value, mode, StringComparison.Ordinal));
}
